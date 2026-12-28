using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Production;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers.Fishing;
using Provenance.Core.Workers.Gathering;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>What production would do for a shortfall list: the plan, and every reason it can't be made (none: it can).</summary>
internal sealed record ProductionPreview(Plan Plan, IReadOnlyList<string> Problems)
{
    public bool CanProduce => Problems.Count == 0 && Plan.Lines.Count > 0;
}

/// <summary>
/// The wordings that name the activity a production pass works for (its status lines, its end and its refusals), built
/// afresh at each use so they follow the language setting.
/// </summary>
/// <param name="Checking">The status while the pass replans from the bags.</param>
/// <param name="TimedOut">The end when a step's bound runs out, given the step's status.</param>
/// <param name="Fishing">The status while fishing.</param>
/// <param name="BagsUnreadable">The end when the bags can't be read for the plan.</param>
/// <param name="FieldWorkLeft">The end when gathering and fishing leave items short.</param>
/// <param name="Crafting">The status while crafting.</param>
/// <param name="Released">Why the crafter is let go when the pass ends.</param>
/// <param name="Done">The status once everything is made.</param>
/// <param name="GetYourself">The refusal for an item the pass doesn't produce (a hunt, an exchange, aetherial reduction), given its name.</param>
internal sealed record PreparationTexts(string Checking, Func<string, string> TimedOut, string Fishing, string BagsUnreadable,
    string FieldWorkLeft, string Crafting, string Released, string Done, Func<string, string> GetYourself);

/// <summary>
/// One production pass for a shortfall list (after the Grand Company
/// preparation's pattern): buy materials from vendors (the shopper), gather them (the gatherer), catch fish (the core
/// fisher, stock first), go to the crafting place and craft (the core crafter, which never uses what another activity
/// holds, nor the copies the caller keeps back). A plan that needs a hunt, an exchange, a book or aetherial reduction
/// isn't produced: the preview names the item and why (<see cref="PreparationTexts.GetYourself"/>). Each step replans
/// from the bags; each kind of work runs at most twice a pass (<see cref="PassRounds{TKind}"/>); crafting ends the pass,
/// and the caller checks the bags before it goes on. A stop lets a craft or a catch end first. Framework thread.
/// </summary>
internal sealed class Preparation
{
    private enum Step { Idle, Plan, Shop, Gather, Fish, ReelIn, Travel, Craft, Finished }

    private readonly CoreContext core;
    private readonly Crafter crafter;
    private readonly Gatherer gatherer;
    private readonly Shopper shopper;
    private readonly Homecoming travel;
    private readonly VendorSpending spending = new();
    private Fisher? fisher;
    private GatheringDeparture? departure;
    private Step step;
    private DateTime deadline, nextSafety;
    private IReadOnlyList<ProductionItem> order = [];
    private Dictionary<uint, ProductionItem> rated = new();
    /// <summary>Copies of each item (by quality) the caller keeps back (e.g. items an activity will hand in): never crafted with.</summary>
    private Dictionary<(uint Item, bool Hq), int> keepBack = new();
    /// <summary>Bag counts of the order's items when the pass began: only what the pass gains counts against it.</summary>
    private Dictionary<(uint Item, bool Hq), int> before = new();
    private List<GatherTarget> fieldWork = [];
    private HashSet<uint> keep = [];
    private readonly HashSet<uint> protectedCollectables = [];
    private readonly PassRounds<Step> rounds = new();
    /// <summary>Gil the caller's run may still spend, counted up to now; null: no limit.</summary>
    private Func<long?> runGilLeft = () => null;
    private bool stopping, hqForNormal;

    private readonly string logName;
    private readonly string? reservationOwner;
    private readonly bool protectManualWork;
    private readonly Func<PreparationTexts> texts;

    /// <param name="logName">The debug log's name for the lines (the activity's).</param>
    /// <param name="texts">The activity's wordings, built at each use.</param>
    /// <param name="reservationOwner">An activity that reserves its own intermediate materials.</param>
    /// <param name="protectManualWork">Require owned gathering and fishing sessions and leave a node when stopping.</param>
    public Preparation(CoreContext core, string logName, Func<PreparationTexts> texts, string? reservationOwner = null,
        bool protectManualWork = false)
    {
        this.core = core;
        this.logName = logName;
        this.texts = texts;
        this.reservationOwner = reservationOwner;
        this.protectManualWork = protectManualWork;
        crafter = new Crafter(core, Log) { AvailableIngredient = SpareIngredient, ReservationOwner = reservationOwner };
        gatherer = new Gatherer(core, Log, automaticReduction: false)
        {
            ProtectManualNodes = protectManualWork,
            FallbackCollectability = id => rated.GetValueOrDefault(id)?.Collectability ?? 0,
        };
        shopper = new Shopper(core, Log, GilLeft, spending, (item, leaveOut) => MaterialStops.OtherVendor(core, item, leaveOut));
        travel = new Homecoming(core, Log);
    }

    public bool Active => step is not (Step.Idle or Step.Finished);
    public bool ReviewAfterPass { get; init; }
    public bool ExactBait { get; init; }
    public Action<uint, CollectableState>? ObserveCollectability { init => gatherer.ObserveCollectability = value; }
    public long CommittedGil => spending.Committed;
    public bool PurchasePending => spending.PendingItem != 0;
    public Shopper? ActiveShopper => step == Step.Shop ? shopper : fisher?.ActiveShopper;
    /// <summary>A second stop may end the work at once: not while an order at a vendor is open (<see cref="StopShoppingRule.EndsOnSecondStop"/>).</summary>
    public bool CanEndNow => ActiveShopper is not { } buying || StopShoppingRule.EndsOnSecondStop(buying.OnStop);

    /// <summary>A new run or session: every vendor gets its chance again.</summary>
    public void ForgetTurnedAway() => shopper.ForgetTurnedAway();

    public bool Finished => step == Step.Finished;
    public string? Failure { get; private set; }
    public bool NeedsReview { get; private set; }
    /// <summary>A synthesis is under way: cancelling now leaves its result for the player to check.</summary>
    public bool MidCraft => Active && step == Step.Craft && crafter.MidCraft;
    public string Status { get; private set; } = "";

    private void Log(string text, bool problem) => DebugLog.Write(logName, (problem ? "[!] " : "") + "production: " + text);

    /// <summary>Copies that count towards the work (<see cref="ProductionCount.Counted"/>).</summary>
    private int Counted(uint id) => rated.TryGetValue(id, out var item) ? item.CountRated(GameState.Collectables(id), ReviewAfterPass)
        : ProductionCount.Counted(order, id, hqForNormal, GameState.BagCount(id, false), GameState.BagCount(id, true));
    /// <summary>The cap for the shopper and the fisher: what the whole run may still spend (the run counts every purchase as it lands).</summary>
    private long? GilLeft() => runGilLeft();

    // ------------------------------------------------------------------ plan (also the page's preview)

    /// <summary>The production plan for these short items from the bags now, with every reason it can't be produced; null while the game data loads.</summary>
    public static ProductionPreview? Preview(CoreContext core, IReadOnlyList<ProductionItem> shortItems, PreparationTexts texts,
        Func<uint, bool, int>? gained = null, string? reservationOwner = null, bool reviewAfterPass = false,
        IReadOnlyDictionary<uint, int>? alreadyUsed = null, Func<PlanLine, bool>? suppliedSeparately = null, bool exactBait = false)
    {
        if (core.Plans.Catalog is not { } catalog
            || Stock.InBagsLessReserved(core.Config, reservationOwner == null ? null : new(), reservationOwner) is not { } bags) return null;
        if (alreadyUsed != null)
            foreach (var (id, count) in alreadyUsed)
                if (bags.TryGetValue(id, out var owned)) bags[id] = Math.Max(0, owned - count);
        // Planner caps gains at the stock it sees. Ordinary bag stock excludes all collectables.
        foreach (var item in shortItems)
            if (item.Collectability > 0) bags[item.ItemId] = item.CountRated(GameState.Collectables(item.ItemId), reviewAfterPass);
        var plan = Build(core, catalog, shortItems, bags, gained, exactBait);
        var problems = new List<string>();
        foreach (var line in plan.Lines)
            if (suppliedSeparately?.Invoke(line) != true && Unavailable(core, catalog, line, texts) is { } why) problems.Add(why);
        return new ProductionPreview(plan, problems.Distinct().ToList());
    }

    private static Plan Build(CoreContext core, GameCatalog catalog, IReadOnlyList<ProductionItem> shortItems, IReadOnlyDictionary<uint, int> bags,
        Func<uint, bool, int>? gained, bool exactBait)
    {
        var o = new Order();
        foreach (var item in shortItems.GroupBy(s => s.ItemId))
            // High quality only where a slot asks for it; a normal slot's copies are made with the fastest rotation.
            o.Add(item.Key, item.Sum(s => s.Count), hq: item.Any(s => s.Hq));
        // The list's own items are made on top of what's owned (the shortfall already counts the free stock); a replan
        // counts only what this pass gained.
        var options = core.Plans.OptionsFor(catalog) with { CountOwnedTargets = false, TargetGained = gained, HqOwned = null };
        if (exactBait) options = options with { FallbackBait = 0 };
        return Planner.Build(o, catalog, bags, options);
    }

    /// <summary>Why a plan line can't be produced by a pass, or null.</summary>
    private static string? Unavailable(CoreContext core, GameCatalog catalog, PlanLine line, PreparationTexts texts)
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
                // A hunt, an exchange or aetherial reduction: left to the player.
                return texts.GetYourself(name);
        }
    }

    // ------------------------------------------------------------------ run

    /// <param name="shortItems">What is still short (the caller's own count, reservations already left out).</param>
    /// <param name="keptCopies">The copies of each item, by quality, the caller keeps back (a hand-in): production never uses them.</param>
    /// <param name="highQualityForNormal">High-quality copies count for an item asked in normal quality.</param>
    /// <param name="gilLeft">What the caller's run may still spend, read afresh each time: null for no limit.</param>
    public void Begin(IReadOnlyList<ProductionItem> shortItems, IReadOnlyDictionary<(uint Item, bool Hq), int> keptCopies, bool highQualityForNormal,
        Func<long?> gilLeft)
    {
        // The limit is for the caller's whole run, through its own count (earlier passes and sessions included).
        runGilLeft = gilLeft;
        spending.Reset();
        Cancel();
        order = shortItems;
        rated = shortItems.Where(s => s.Collectability > 0).ToDictionary(s => s.ItemId);
        hqForNormal = highQualityForNormal;
        keepBack = new(keptCopies);
        before = shortItems.Select(s => s.ItemId).Distinct()
            .SelectMany(id => new[] { ((id, false), GameState.BagCount(id, false)), ((id, true), GameState.BagCount(id, true)) })
            .ToDictionary(x => x.Item1, x => x.Item2);
        foreach (var id in rated.Keys) before[(id, false)] = Counted(id);
        rounds.Clear();
        Failure = null;
        NeedsReview = false;
        stopping = false;
        Set(Step.Plan, texts().Checking, TimeSpan.FromMinutes(1));
    }

    /// <summary>What this pass gained of a list item since it began (<see cref="ProductionCount.Gained"/>).</summary>
    private int Gained(uint id, bool hqOnly)
    {
        if (rated.ContainsKey(id)) return Math.Max(0, Counted(id) - before[(id, false)]);
        int Now(bool hq) => GameState.BagCount(id, hq) - before.GetValueOrDefault((id, hq));
        return ProductionCount.Gained(hqOnly, hqForNormal, Now(false), Now(true));
    }

    public void Tick()
    {
        if (!Active) return;
        // The bound holds while the game stays busy too: the pass ends with its reason, and a busy end asks for a look at
        // the bags. Releasing the workers sends no callback while busy (the shop's answer and close wait for a calm scene;
        // the fisher's quit is an action the game takes only when it allows it).
        if (DateTime.UtcNow >= deadline)
        {
            // A stop at a vendor has a limit of its own (RequestStop): running into it is still that stop.
            End(stopping && ActiveShopper != null ? stopReason ?? L("Stopped.") : texts().TimedOut(Status), Scene.Busy || step == Step.Craft && crafter.MidCraft);
            return;
        }
        // A stop with nothing to finish (planning, walking, travelling) ends now, even while the game stays busy: releasing
        // the workers sends no callback while busy. Only a craft, a catch, a purchase or a node waits for a calm scene.
        if (stopping && step is not (Step.Craft or Step.Fish or Step.ReelIn or Step.Shop or Step.Gather))
        {
            End(stopReason ?? L("Stopped."));
            return;
        }
        if (Scene.Busy)
        {
            if (step == Step.Gather) gatherer.ObserveNode();
            return;
        }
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
                if (shopper.ExactMenu && shopper.Failure != null) End(shopper.Failure);
                else if (shopper.Finished) AfterStep(shopper.Failure);
                break;
            case Step.Gather:
                gatherer.Tick();
                Status = gatherer.Status;
                if (gatherer.NeedsReview) { End(gatherer.Failure, true); return; }
                if (gatherer.OnNode || gatherer.UpkeepBusy) break;
                if (gatherer.Failure != null || !fieldWork.Any(t => GatherTargets.Left(t, Counted) > 0 && !gatherer.Unreachable.Contains(t.ItemId)))
                    AfterStep(gatherer.Failure);
                break;
            case Step.Fish:
                if (fisher!.ManualGear) { End(L("Finish your current fishing session before resuming."), true); return; }
                fisher.Tick();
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

    /// <summary>
    /// A craft or a catch under way ends first; walking, travelling or going to a vendor (a trip for bait too) stops at once. At
    /// the vendor nothing more is paid for, and its windows are left first (<see cref="StopShopping"/>).
    /// </summary>
    public void RequestStop(string? reason)
    {
        if (!Active || stopping) return;
        var buying = ActiveShopper;
        if (buying != null && (protectManualWork || buying.OnStop == StopShopping.EndNow)) { End(reason ?? L("Stopped.")); return; }
        stopping = true;
        stopReason = reason;
        if (step == Step.Craft) crafter.RequestYield();
        if (step == Step.Fish) fisher!.RequestPause();
        if (buying != null)
        {
            buying.RequestPause(beforeNextPurchase: true);
            // The step's own limit is far longer, and a game that stays busy keeps the shopper from ending by itself.
            deadline = DateTime.UtcNow + StopShoppingRule.Within;
        }
        if (protectManualWork && step == Step.Gather && !gatherer.UpkeepBusy)
            departure = gatherer.StopAtNode(DateTimeOffset.UtcNow);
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
            case Step.Gather when departure != null:
                var action = Gatherer.LeaveNode(departure, DateTimeOffset.UtcNow);
                if (action == LeaveGathering.NeedsReview) { End(GatheringDeparture.ManualClose, true); return; }
                if (action != LeaveGathering.Done) return;
                break;
            case Step.Gather when gatherer.NeedsReview:
                End(gatherer.Failure, true);
                return;
            case Step.Gather when gatherer.Failure == null && (gatherer.NodeUnderWay || gatherer.UpkeepBusy):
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
        var words = texts();
        if (Preview(core, order, words, Gained, reservationOwner, ReviewAfterPass, exactBait: ExactBait) is not { } production)
        {
            if (DateTime.UtcNow >= deadline - TimeSpan.FromSeconds(1)) End(words.BagsUnreadable, true);
            return;
        }
        if (!production.CanProduce && production.Problems.Count > 0) { End(string.Join(" ", production.Problems)); return; }
        var plan = production.Plan;
        keep = order.Select(o => o.ItemId).Concat(plan.Lines.Select(l => l.ItemId)).ToHashSet();

        if (plan.Lines.FirstOrDefault(l => l.Supply == Supply.Vendor && l.Remaining > 0 && shopper.WentToArmoury(l.ItemId)) is { } waiting)
        {
            End(Shopper.InArmoury(core.Plans.Catalog!.ItemName(waiting.ItemId)));
            return;
        }
        var purchases = MaterialStops.Purchases(core, plan, Log, shopper.TurnedAway);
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
            Set(Step.Fish, words.Fishing, TimeSpan.FromHours(2));
            fisher = new Fisher(core, Log, GilLeft, core.Angler, allowBaitSubstitution: !ExactBait,
                automaticReduction: false, spending: spending)
            {
                ProtectManualGear = protectManualWork,
            };
            // Keep lower-rated fish too. The activity must review the catch before another attempt.
            fisher.Begin(fieldWork, t => GatherTargets.Left(t, Counted), NeededCollectables, (_, _) => { }, collect: rated.ContainsKey);
            return;
        }
        if (targets.Count > 0) { End(words.FieldWorkLeft); return; }

        var consumables = core.Config.Consumables;
        var useConsumables = !keep.Contains(consumables.CraftFood.ItemId) && !keep.Contains(consumables.CraftMedicine.ItemId);
        var jobs = plan.CraftSteps.Select(l => new CraftJob(l.Recipe!, l.Crafts, l.Hq,
            Quality: rated.GetValueOrDefault(l.ItemId)?.CraftQuality, UseConsumables: useConsumables)).ToList();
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

    /// <summary>Each kind of work runs at most twice a pass: a third time ends the pass (the caller then checks the bags).</summary>
    private bool Round(Step kind) => rounds.Next(kind);

    private void StartCrafting()
    {
        if (!PlaceReach.SafeHere() && !core.Config.Places.List.Any(p => p.CraftHere && PlaceReach.IsAt(core, p)))
        {
            End(L("Could not reach a safe place to craft."));
            return;
        }
        Set(Step.Craft, texts().Crafting, TimeSpan.FromMinutes(10 + 5 * jobs.Sum(j => j.Crafts)));
        crafter.Begin(jobs);
    }

    private void AfterStep(string? problem)
    {
        ReleaseWorker();
        if (problem != null) Log(problem, true);
        Set(Step.Plan, texts().Checking, TimeSpan.FromMinutes(1));
    }

    private IReadOnlySet<uint> NeededCollectables()
    {
        protectedCollectables.Clear();
        protectedCollectables.UnionWith(keep);
        CollectableProtection.AddOrder(protectedCollectables, core.Config.Order, core.Plans.Plan, core.Plans.ScripTasks);
        return protectedCollectables;
    }

    /// <summary>
    /// What a recipe may take of an ingredient in this quality: the copies the caller keeps back stay; the crafter itself
    /// leaves out what any activity holds.
    /// </summary>
    private int SpareIngredient(uint id, bool hq)
        => ProductionCount.Spare(GameState.BagCount(id, hq), keepBack.GetValueOrDefault((id, hq)));

    private void ReleaseWorker()
    {
        switch (step)
        {
            case Step.Shop: shopper.Cancel(); break;
            case Step.Gather:
                if (departure == null) gatherer.Stop();
                departure = null;
                break;
            case Step.Fish:
            case Step.ReelIn:
                fisher?.Stop(now: protectManualWork);
                fisher?.Dispose();
                fisher = null;
                break;
            case Step.Travel: travel.Cancel(); break;
            case Step.Craft: crafter.Release(texts().Released); break;
        }
    }

    private void End(string? problem = null, bool review = false)
    {
        ReleaseWorker();
        Failure = string.IsNullOrWhiteSpace(problem) ? null : problem;
        NeedsReview = review;
        stopping = false;
        step = Step.Finished;
        Status = Failure ?? texts().Done;
        Log(Failure == null ? "pass done" : "pass ended: " + Failure, Failure != null);
    }

    private void Set(Step next, string status, TimeSpan limit)
    {
        step = next;
        deadline = DateTime.UtcNow + limit;
        Status = status;
    }
}
