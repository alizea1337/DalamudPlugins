using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Scrips;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

/// <summary>
/// Why an order run can't start now. The pages ask every frame (for the Start button), and the run asks once more
/// as it starts; the first check that applies gives the message. The checks that go by the order and its plan alone
/// are <see cref="StartRules"/>; the ones here look at the game. The slow ones (teleport data) are looked at every
/// few seconds and remembered in between.
/// </summary>
internal sealed class StartChecks
{
    private readonly CoreContext core;
    private readonly PlanService plans;
    private readonly IActivity run;
    private readonly Func<Plan> activePlan;
    private readonly Func<int?> retainerStops;
    private readonly Func<uint?> dropWithoutSpot;

    /// <param name="run">The order run as the activity it is, to ask whether another activity is under way.</param>
    /// <param name="activePlan">The plan the run's stages work on (the run's <c>ActivePlan</c>).</param>
    /// <param name="retainerStops">How many retainers the run would take items from (the run's <c>RetainerWork</c>).</param>
    /// <param name="dropWithoutSpot">
    /// A monster drop without a spawn area the combat job can handle and the character can reach, or null (the run's
    /// <c>HuntOrders</c>).
    /// </param>
    public StartChecks(CoreContext core, PlanService plans, IActivity run, Func<Plan> activePlan, Func<int?> retainerStops, Func<uint?> dropWithoutSpot)
    {
        this.core = core;
        this.plans = plans;
        this.run = run;
        this.activePlan = activePlan;
        this.retainerStops = retainerStops;
        this.dropWithoutSpot = dropWithoutSpot;
    }

    private int MinFreeSlots => core.Config.Security.MinFreeSlots;
    private Plan ActivePlan => activePlan();

    public void Invalidate() => fishCheckedAt = huntCheckedAt = reachCheckedAt = workCheckedAt = default;

    /// <summary>Why a run can't start now, or null when it can.</summary>
    /// <param name="active">A run is under way.</param>
    public string? StartBlocker(bool active)
    {
        var plan = plans.Plan;
        if (active) return L("A run is already going.");
        if (!plans.StockReady) return L("Wait for your bags to finish loading.");
        if (core.Activities.Blocker(run, usesJournal: true) is { } busy) return busy;
        if (OtherPlugins.StartBlocker(Work) is { } inTheWay) return inTheWay;
        if (StartRules.OrderBlocker(plans.Catalog != null, plans.Order.IsEmpty, plan.CanStart, plans.Ready,
                plans.ScripPlan.Missing.Count == 0, plans.ScripTasks.Count, plans.Order.AllDone) is { } order) return order;
        if (!Services.ClientState.IsLoggedIn) return L("Log in first.");
        if (Services.Condition[ConditionFlag.Fishing]) return L("Put the fishing rod away first (Quit).");
        // Bags full of collectables the scrip round turns in are fine: the run turns them in first (see FullBags).
        if (FullBags.Blocker(Stock.FreeSlots(), MinFreeSlots, ScripRounds, plans.CollectablesHeld, GameState.CurrencyCount, PlanService.ScripCap,
                plans.Catalog!.ItemNamePlural) is { } bags) return bags;
        var gather = plan.Lines.Any(l => l.Remaining > 0 && GatherTargets.IsGatherSupply(l.Supply));
        var scripGather = plans.ScripTasks.Count > 0 && plans.ScripPlan.Lines.Any(l => l.Remaining > 0 && GatherTargets.IsGatherSupply(l.Supply));
        var craft = plan.CraftSteps.Any(l => l.Crafts > 0);
        if (StartRules.NothingToDo(plan, gather, craft) is { } nothing) return nothing;

        var travels = gather || scripGather || plan.Count(Supply.Vendor) > 0 || plan.Learn.Any(l => l.WillBuy);
        if (!travels && core.Config.Stock.Retainers)
        {
            if (retainerStops() is not { } stops) return L("Wait for your bags to finish loading.");
            travels = stops > 0;
        }
        if (travels && Navigator.CantMove is { } cantMove) return cantMove;
        if (FishBlocker() is { } fish) return fish;
        if (HuntBlocker() is { } hunt) return hunt;
        if (UnreachableVendorItem() is { } unreachable)
            return L($"No vendor you can reach sells {plans.Catalog!.ItemName(unreachable)} under your price cap; get it yourself, or attune to more aetherytes and aethernet shards.");
        if (craft && Raphael.ExecutablePath() == null) return L("raphael-cli.exe wasn't found; reinstall Provenance.");
        return null;
    }

    /// <summary>How the bags stand for a run starting now: room, full of collectables to turn in first, or full.</summary>
    public FullBagsStart BagsAtStart()
        => FullBags.AtStart(Stock.FreeSlots(), MinFreeSlots, ScripRounds, plans.CollectablesHeld, GameState.CurrencyCount, PlanService.ScripCap);

    private IReadOnlyList<ScripPool> ScripRounds => plans.ScripTasks.Count > 0 ? plans.ScripPools : Array.Empty<ScripPool>();

    private DateTime workCheckedAt;
    private RunWork work;

    /// <summary>
    /// Whether the order (or its collectables for scrips) is fished, or reduced from a fish the run may catch: AutoHook
    /// is paused for such a run (and must answer to start one). Looked at every few seconds, as the plan changes little.
    /// </summary>
    public RunWork Work
    {
        get
        {
            if (DateTime.UtcNow - workCheckedAt < TimeSpan.FromSeconds(3) || plans.Catalog is not { } catalog) return work;
            workCheckedAt = DateTime.UtcNow;
            var lines = plans.Plan.Lines.Concat(plans.ScripTasks.Count > 0 ? plans.ScripPlan.Lines : Enumerable.Empty<PlanLine>());
            return work = PlanWork.Of(lines.Where(l => l.Remaining > 0).Select(l => (l.ItemId, l.Supply)), catalog, core.Config.Fishing.FishForReduction);
        }
    }

    private DateTime fishCheckedAt;
    private string? fishResult;

    /// <summary>
    /// Why a fish in the order (or in the collectables for scrips) can't be caught by this character, naming
    /// the fish and the reason (level, reach, places to stand, actions, bait), or no Fisher gearset; null when
    /// every fish can be fished. Checked every few seconds: teleport data is slow.
    /// </summary>
    private string? FishBlocker()
    {
        if (DateTime.UtcNow - fishCheckedAt < TimeSpan.FromSeconds(3)) return fishResult;
        fishCheckedAt = DateTime.UtcNow;
        fishResult = null;
        var fish = plans.Plan.Lines.Concat(plans.ScripTasks.Count > 0 ? plans.ScripPlan.Lines : Enumerable.Empty<PlanLine>())
            .Where(l => l.Supply == Supply.Fish && l.Remaining > 0).Select(l => l.ItemId).Distinct().ToList();
        if (fish.Count == 0) return null;
        var catalog = plans.Catalog!;
        var level = PlanService.JobLevel(FishAccess.Fisher);
        foreach (var id in fish)
        {
            if (catalog.Gather.Fish(id) is not { } info)
                return fishResult = L($"Provenance doesn't know where {catalog.ItemName(id)} bites; get it yourself.");
            if (FishAccess.Blocker(catalog.Gather, info, level) is { } why)
                return fishResult = L($"Can't fish {catalog.ItemName(id)} yet ({why}).");
        }
        if (GameState.BestGearset(FishAccess.Fisher) < 0)
            return fishResult = L("No gearset saved for Fisher; save one so the run can change into it.");
        return null;
    }

    private DateTime huntCheckedAt;
    private string? huntResult;

    /// <summary>Why the monster drops can't be farmed (checked every few seconds), or null.</summary>
    private string? HuntBlocker()
    {
        if (DateTime.UtcNow - huntCheckedAt < TimeSpan.FromSeconds(3)) return huntResult;
        huntCheckedAt = DateTime.UtcNow;
        huntResult = null;
        var plan = plans.Plan;
        var drops = plan.Lines.Where(l => l.Supply == Supply.Drop && l.Remaining > 0).ToList();
        if (drops.Count == 0) return null;
        var catalog = plans.Catalog!;
        var job = core.Config.Combat.ClassJob;
        if (job == 0) return huntResult = L("This order has monster drops; pick a combat job in Settings.");
        if (Core.Workers.Combat.BasicCombo.For(job) == null) return huntResult = L("Provenance has no combo for the combat job picked in Settings.");
        if (GameState.BestGearset(job) < 0) return huntResult = L($"No gearset saved for {Core.Logic.Character.ClassJobs.Abbreviation(job)}, the combat job picked in Settings.");
        if (Navigator.CantMove is { } cantMove) return huntResult = cantMove;
        var noMobs = drops.FirstOrDefault(l => catalog.Mobs.For(l.ItemId).Count == 0);
        if (noMobs != null) return huntResult = L($"Provenance doesn't know where monsters that drop {catalog.ItemName(noMobs.ItemId)} spawn; get it yourself.");
        if (dropWithoutSpot() is { } item)
            return huntResult = L($"The monsters that drop {catalog.ItemName(item)} are too strong for your {Core.Logic.Character.ClassJobs.Abbreviation(job)} or in zones you can't teleport to yet.");
        return null;
    }

    private DateTime reachCheckedAt;
    private uint? reachResult;

    /// <summary>A vendor item none of whose vendors can be reached (checked every few seconds; teleport data is slow).</summary>
    private uint? UnreachableVendorItem()
    {
        if (DateTime.UtcNow - reachCheckedAt < TimeSpan.FromSeconds(3)) return reachResult;
        reachCheckedAt = DateTime.UtcNow;
        var cap = core.Config.Buying.VendorMaxPrice;
        var areas = new Dictionary<uint, bool>();
        reachResult = null;
        foreach (var line in ActivePlan.Lines.Where(l => l.Supply == Supply.Vendor && l.Remaining > 0))
        {
            var ok = plans.Catalog!.Vendors.For(line.ItemId).Where(o => cap == 0 || o.Price <= cap)
                .Any(o => areas.TryGetValue(o.TerritoryId, out var r) ? r : areas[o.TerritoryId] = Teleporter.CanReach(o.TerritoryId));
            if (!ok) { reachResult = line.ItemId; break; }
        }
        return reachResult;
    }
}
