using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using Provenance.Core.Workers.Fishing;
using Provenance.Core.Workers.Gathering;
using Provenance.Modules.Levequests.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Levequests.Run;

/// <summary>What production would do for a leve's shortfall: the plan, and why it can't be made (null: it can).</summary>
internal sealed record LeveProduction(Plan Plan, IReadOnlyList<string> Problems)
{
    public bool CanProduce => Problems.Count == 0 && Plan.Lines.Count > 0;
}

/// <summary>
/// One production pass for a leve's shortfall, after the Grand Company preparation's pattern but limited to what a delivery
/// leve needs: buy materials from vendors (the shopper), gather them (the gatherer), catch fish (the core fisher, stock
/// first), go to the crafting place and craft (the core crafter, which never uses what another activity holds, nor the
/// copies this leve hands in). A plan that needs a hunt, an exchange, a book or aetherial reduction isn't produced: the
/// page names the item and why. Each step replans from the bags; crafting ends the pass, and the run checks the bags with
/// the start gate before it goes on (<see cref="DeliveryPlan.AfterPass"/>). A stop lets a craft or a catch end first.
/// Framework thread.
/// </summary>
internal sealed class LevePreparation
{
    private enum Step { Idle, Plan, Shop, Gather, Fish, ReelIn, Travel, Craft, Finished }

    private readonly CoreContext core;
    private readonly Crafter crafter;
    private readonly Gatherer gatherer;
    private readonly Shopper shopper;
    private readonly Homecoming travel;
    private readonly VendorSpending spending = new();
    private Fisher? fisher;
    private Step step;
    private DateTime deadline, nextSafety;
    private IReadOnlyList<ShortItem> order = [];
    /// <summary>Copies of each leve item (by quality) the hand-in takes: never crafted with.</summary>
    private Dictionary<(uint Item, bool Hq), int> handIn = new();
    /// <summary>Bag counts of the order's items when the pass began: only what the pass gains counts against it.</summary>
    private Dictionary<(uint Item, bool Hq), int> before = new();
    private List<GatherTarget> fieldWork = [];
    private HashSet<uint> keep = [];
    private readonly HashSet<uint> protectedCollectables = [];
    private readonly Dictionary<Step, int> rounds = new();
    /// <summary>Gil the run may still spend (<see cref="LeveRunState.GilLeft"/>, counted up to now); null: no limit.</summary>
    private Func<long?> runGilLeft = () => null;
    private bool stopping, hqForNormal;

    public LevePreparation(CoreContext core)
    {
        this.core = core;
        crafter = new Crafter(core, Log) { AvailableIngredient = SpareIngredient };
        gatherer = new Gatherer(core, Log, automaticReduction: false);
        shopper = new Shopper(core, Log, GilLeft, spending);
        travel = new Homecoming(core, Log);
    }

    public bool Active => step is not (Step.Idle or Step.Finished);


    public bool Finished => step == Step.Finished;
    public string? Failure { get; private set; }
    public bool NeedsReview { get; private set; }
    public string Status { get; private set; } = "";

    private static void Log(string text, bool problem) => DebugLog.Write("levequests", (problem ? "[!] " : "") + "production: " + text);
    private static int InBags(uint id) => GameState.BagCount(id, false) + GameState.BagCount(id, true);

    /// <summary>
    /// Copies that count towards the work: for the leve's own items only the quality its slots take (high quality for a
    /// high-quality slot, normal unless the player lets high quality fill normal slots); any quality for everything else.
    /// </summary>
    private int Counted(uint id)
    {
        var wanted = order.Where(o => o.ItemId == id).ToList();
        if (wanted.Count == 0) return InBags(id);
        if (wanted.All(o => o.Hq)) return GameState.BagCount(id, true);
        return hqForNormal ? InBags(id) : GameState.BagCount(id, false) + (wanted.Any(o => o.Hq) ? GameState.BagCount(id, true) : 0);
    }
    /// <summary>The cap for the shopper and the fisher: what the whole run may still spend (the run counts every purchase as it lands).</summary>
    private long? GilLeft() => runGilLeft();

    // ------------------------------------------------------------------ plan (also the page's preview)

    /// <summary>The production plan for these short items from the bags now, with every reason it can't be produced; null while the game data loads.</summary>
    public static LeveProduction? Preview(CoreContext core, IReadOnlyList<ShortItem> shortItems, Func<uint, bool, int>? gained = null)
    {
        if (core.Plans.Catalog is not { } catalog || Stock.InBagsLessReserved(core.Config) is not { } bags) return null;
        var plan = Build(core, catalog, shortItems, bags, gained);
        var problems = new List<string>();
        foreach (var line in plan.Lines)
            if (Unavailable(core, catalog, line) is { } why) problems.Add(why);
        return new LeveProduction(plan, problems.Distinct().ToList());
    }

    private static Plan Build(CoreContext core, GameCatalog catalog, IReadOnlyList<ShortItem> shortItems, IReadOnlyDictionary<uint, int> bags,
        Func<uint, bool, int>? gained)
    {
        var o = new Order();
        foreach (var item in shortItems.GroupBy(s => s.ItemId))
            // High quality only where a slot asks for it; a normal slot's copies are made with the fastest rotation.
            o.Add(item.Key, item.Sum(s => s.Count), hq: item.Any(s => s.Hq));
        // The leve's own items are made on top of what's owned (the shortfall already counts the free stock); a replan
        // counts only what this pass gained.
        var options = core.Plans.OptionsFor(catalog) with { CountOwnedTargets = false, TargetGained = gained, HqOwned = null };
        return Planner.Build(o, catalog, bags, options);
    }

    /// <summary>Why a plan line can't be produced by a leve run, or null.</summary>
    private static string? Unavailable(CoreContext core, GameCatalog catalog, PlanLine line)
    {
        var name = catalog.ItemName(line.ItemId);
        if (line.Supply == Supply.Learn) return L($"{name}: learn its master recipe book first.");
        if (line.Remaining <= 0 && line.MissingBait == 0) return null;
        if (line.ManualReason != null && !line.WillBuy) return $"{name}: {line.ManualReason}.";
        switch (line.Supply)
        {
            case Supply.Craft when line.Recipe is { } r:
                if (Raphael.ExecutablePath() == null) return L($"{name} needs the crafting solver. Reinstall Provenance to restore it.");
                if (GameState.CurrentJob != r.Job.ClassJobId() && GameState.BestGearset(r.Job.ClassJobId()) < 0)
                    return L($"{name} needs a saved {r.Job.Abbreviation()} gearset.");
                return null;
            case Supply.Fish:
                return core.Plans.FishProblem(line.ItemId) is { } fish ? $"{name}: {fish}." : null;
            case Supply.Gather or Supply.GatherTimed or Supply.Vendor:
                return null;
            default:
                // A hunt, an exchange or aetherial reduction: the leve run leaves those to the player.
                return L($"{name}: get it yourself first (a leve run only crafts, gathers, fishes and buys from vendors).");
        }
    }

    // ------------------------------------------------------------------ run

    /// <param name="shortItems">What the leve is still short of (<see cref="DeliveryPlan.Missing"/>).</param>
    /// <param name="handInCopies">The copies of each leve item, by quality, the hand-in takes: production never uses them.</param>
    /// <param name="gilLeft">What the run may still spend, read afresh each time (<see cref="LeveRunState.GilLeft"/>): null for no limit.</param>
    public void Begin(IReadOnlyList<ShortItem> shortItems, IReadOnlyDictionary<(uint Item, bool Hq), int> handInCopies, bool highQualityForNormal,
        Func<long?> gilLeft)
    {
        // The limit is for the whole run, through the run's own count (earlier passes, leves and sessions included).
        runGilLeft = gilLeft;
        spending.Reset();
        Cancel();
        order = shortItems;
        hqForNormal = highQualityForNormal;
        handIn = new(handInCopies);
        before = shortItems.Select(s => s.ItemId).Distinct()
            .SelectMany(id => new[] { ((id, false), GameState.BagCount(id, false)), ((id, true), GameState.BagCount(id, true)) })
            .ToDictionary(x => x.Item1, x => x.Item2);
        rounds.Clear();
        Failure = null;
        NeedsReview = false;
        stopping = false;
        Set(Step.Plan, L("Checking what the leve still needs"), TimeSpan.FromMinutes(1));
    }

    /// <summary>What this pass gained of an order item since it began (all, or only high quality).</summary>
    private int Gained(uint id, bool hqOnly)
    {
        int Now(bool hq) => GameState.BagCount(id, hq) - before.GetValueOrDefault((id, hq));
        // A normal slot's copies: high quality gained counts only with the player's setting on.
        return Math.Max(0, hqOnly ? Now(true) : hqForNormal ? Now(true) + Now(false) : Now(false));
    }

    public void Tick()
    {
        if (!Active) return;
        // The bound holds while the game stays busy too: the pass ends with its reason, and a busy end asks for a look at
        // the bags. Releasing the workers sends no callback while busy (the shop's answer and close wait for a calm scene;
        // the fisher's quit is an action the game takes only when it allows it).
        if (DateTime.UtcNow >= deadline)
        {
            End(L($"Timed out while making the leve's items ({Status})."), Scene.Busy || step == Step.Craft && crafter.MidCraft);
            return;
        }
        if (Scene.Busy) return;
        if (stopping) { TickStop(); return; }
        if (step is not (Step.Plan or Step.ReelIn) && DateTime.UtcNow >= nextSafety)
        {
            nextSafety = DateTime.UtcNow.AddSeconds(2);
            if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots) { RequestStop(L("The bags reached the free-slot limit in Security.")); return; }
        }
        switch (step)
        {
            case Step.Plan: PlanWork(); break;
            case Step.Shop:
                shopper.Tick();
                Status = shopper.Status;
                if (shopper.Finished) AfterStep(shopper.Failure);
                break;
            case Step.Gather:
                gatherer.Tick();
                Status = gatherer.Status;
                if (gatherer.OnNode || gatherer.UpkeepBusy) break;
                if (gatherer.Failure != null || !fieldWork.Any(t => GatherTargets.Left(t, Counted) > 0 && !gatherer.Unreachable.Contains(t.ItemId)))
                    AfterStep(gatherer.Failure);
                break;
            case Step.Fish:
                fisher!.Tick();
                Status = fisher.Status;
                if (fisher.UpkeepBusy) break;
                if (fisher.Failure != null || fisher.RestockBait != 0 || !fieldWork.Any(t => GatherTargets.Left(t, Counted) > 0 && !fisher.Unreachable.Contains(t.ItemId)))
                {
                    pending = fisher.Failure ?? (fisher.RestockBait != 0 ? L("the bait ran out.") : null);
                    fisher.Stop();
                    Set(Step.ReelIn, L("Putting the fishing rod away"), TimeSpan.FromMinutes(2));
                }
                break;
            case Step.ReelIn:
                fisher!.Tick();
                if (!fisher.Busy) AfterStep(pending);
                break;
            case Step.Travel:
                travel.Tick();
                Status = travel.Status;
                if (!travel.Finished) break;
                if (travel.Failure != null || travel.Dropped) End(travel.Failure ?? L("The saved crafting place changed during the trip."));
                else StartCrafting();
                break;
            case Step.Craft:
                crafter.Tick();
                Status = crafter.Status;
                if (crafter.Finished)
                    End(crafter.Failure ?? crafter.History.FirstOrDefault(h => h.Skipped != null).Skipped, crafter.ResultNeedsReview);
                break;
        }
    }

    private string? pending, stopReason;

    /// <summary>A craft or a catch under way ends first; walking, travelling or buying stops at once.</summary>
    public void RequestStop(string? reason)
    {
        if (!Active || stopping) return;
        stopping = true;
        stopReason = reason;
        if (step == Step.Craft) crafter.RequestYield();
        if (step == Step.Fish) fisher!.RequestPause();
        if (step == Step.Shop) shopper.RequestPause();
        Status = L("Finishing the current action before stopping");
    }

    private void TickStop()
    {
        switch (step)
        {
            case Step.Craft:
                crafter.Tick();
                if (crafter.ResultNeedsReview) { End(stopReason ?? crafter.Failure, true); return; }
                if (!crafter.IsPaused && !crafter.Finished) return;
                break;
            case Step.Fish:
            case Step.ReelIn:
                fisher!.Tick();
                if (fisher.Busy || step == Step.Fish && !fisher.IsPaused && fisher.Failure == null) return;
                break;
            case Step.Gather when gatherer.OnNode || gatherer.UpkeepBusy:
                gatherer.Tick();
                return;
            case Step.Shop:
                shopper.Tick();
                if (!shopper.IsPaused && !shopper.Finished) return;
                break;
        }
        End(stopReason ?? L("Stopped."));
    }

    /// <summary>Stops at once (unloading): nothing is waited for.</summary>
    public void Cancel()
    {
        ReleaseWorker();
        step = Step.Idle;
        stopping = false;
    }

    private void PlanWork()
    {
        if (Preview(core, order, Gained) is not { } production)
        {
            if (DateTime.UtcNow >= deadline - TimeSpan.FromSeconds(1)) End(L("Couldn't read the bags for the leve's items."), true);
            return;
        }
        if (!production.CanProduce && production.Problems.Count > 0) { End(string.Join(" ", production.Problems)); return; }
        var plan = production.Plan;
        keep = order.Select(o => o.ItemId).Concat(plan.Lines.Select(l => l.ItemId)).ToHashSet();

        var purchases = MaterialStops.Purchases(core, plan, Log);
        if (purchases.Count > 0 && Round(Step.Shop))
        {
            Set(Step.Shop, L("Buying materials"), TimeSpan.FromMinutes(45));
            shopper.Begin(purchases);
            return;
        }
        if (plan.Lines.FirstOrDefault(l => l.Supply == Supply.Vendor && l.Remaining > 0) is { } noVendor)
        {
            End(L($"{core.Plans.Catalog!.ItemName(noVendor.ItemId)}: no reachable vendor sells it within your price limit."));
            return;
        }
        var targets = GatherTargets.Build(plan, Counted);
        fieldWork = targets.Where(t => t.Supply != Supply.Fish).ToList();
        if (fieldWork.Count > 0 && Round(Step.Gather))
        {
            Set(Step.Gather, L("Gathering materials"), TimeSpan.FromHours(2));
            gatherer.Begin(fieldWork, t => GatherTargets.Left(t, Counted), NeededCollectables);
            return;
        }
        fieldWork = targets.Where(t => t.Supply == Supply.Fish).ToList();
        if (fieldWork.Count > 0 && Round(Step.Fish))
        {
            Set(Step.Fish, L("Fishing for the leve"), TimeSpan.FromHours(2));
            fisher = new Fisher(core, Log, GilLeft, core.Angler, automaticReduction: false, spending: spending);
            fisher.Begin(fieldWork, t => GatherTargets.Left(t, Counted), NeededCollectables, (_, _) => { });
            return;
        }
        if (targets.Count > 0) { End(L("Couldn't gather or catch everything the leve needs.")); return; }

        var consumables = core.Config.Consumables;
        var useConsumables = !keep.Contains(consumables.CraftFood.ItemId) && !keep.Contains(consumables.CraftMedicine.ItemId);
        var jobs = plan.CraftSteps.Select(l => new CraftJob(l.Recipe!, l.Crafts, l.Hq, UseConsumables: useConsumables)).ToList();
        if (jobs.Count == 0) { End(); return; }
        this.jobs = jobs;
        var (at, place) = PlaceChooser.ForCrafting(core, cosmic: false);
        if (place != null && travel.BeginSpot(place, p => at != CraftAt.Place || p.CraftHere))
        {
            Set(Step.Travel, L("Going to the crafting place"), TimeSpan.FromMinutes(15));
            return;
        }
        StartCrafting();
    }

    private List<CraftJob> jobs = [];

    /// <summary>Each kind of work runs at most twice a pass: a third time ends the pass (the run then checks the bags).</summary>
    private bool Round(Step kind)
    {
        var n = rounds.GetValueOrDefault(kind) + 1;
        rounds[kind] = n;
        return n <= 2;
    }

    private void StartCrafting()
    {
        if (!PlaceReach.SafeHere() && !core.Config.Places.List.Any(p => p.CraftHere && PlaceReach.IsAt(core, p)))
        {
            End(L("Could not reach a safe place to craft."));
            return;
        }
        Set(Step.Craft, L("Crafting the leve's items"), TimeSpan.FromMinutes(10 + 5 * jobs.Sum(j => j.Crafts)));
        crafter.Begin(jobs);
    }

    private void AfterStep(string? problem)
    {
        ReleaseWorker();
        if (problem != null) Log(problem, true);
        Set(Step.Plan, L("Checking what the leve still needs"), TimeSpan.FromMinutes(1));
    }

    private IReadOnlySet<uint> NeededCollectables()
    {
        protectedCollectables.Clear();
        protectedCollectables.UnionWith(keep);
        CollectableProtection.AddOrder(protectedCollectables, core.Config.Order, core.Plans.Plan, core.Plans.ScripTasks);
        return protectedCollectables;
    }

    /// <summary>
    /// What a recipe may take of an ingredient in this quality: a leve item keeps the copies the hand-in takes; the crafter
    /// itself leaves out what any activity holds.
    /// </summary>
    private int SpareIngredient(uint id, bool hq)
    {
        var have = GameState.BagCount(id, hq);
        return handIn.TryGetValue((id, hq), out var keepForHandIn) ? Math.Max(0, have - keepForHandIn) : have;
    }

    private void ReleaseWorker()
    {
        switch (step)
        {
            case Step.Shop: shopper.Cancel(); break;
            case Step.Gather: gatherer.Stop(); break;
            case Step.Fish:
            case Step.ReelIn:
                fisher?.Stop();
                fisher?.Dispose();
                fisher = null;
                break;
            case Step.Travel: travel.Cancel(); break;
            case Step.Craft: crafter.Release(L("the leve's production ended")); break;
        }
    }

    private void End(string? problem = null, bool review = false)
    {
        ReleaseWorker();
        Failure = string.IsNullOrWhiteSpace(problem) ? null : problem;
        NeedsReview = review;
        stopping = false;
        step = Step.Finished;
        Status = Failure ?? L("The leve's items are made");
        Log(Failure == null ? "pass done" : "pass ended: " + Failure, Failure != null);
    }

    private void Set(Step next, string status, TimeSpan limit)
    {
        step = next;
        deadline = DateTime.UtcNow + limit;
        Status = status;
    }
}
