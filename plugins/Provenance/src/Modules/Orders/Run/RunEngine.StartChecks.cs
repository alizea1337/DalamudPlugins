using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Orders.Run;

// The order run: why a run can't start now.
internal sealed partial class RunEngine
{
    /// <summary>Why a run can't start now, or null when it can.</summary>
    public string? StartBlocker()
    {
        var plan = core.Plans.Plan;
        if (Active) return "A run is already going.";
        if (core.Activities.Blocker(this) is { } busy) return busy;
        if (OtherPlugins.StartBlocker() is { } inTheWay) return inTheWay;
        if (core.Plans.Catalog == null) return "Still reading game data.";
        if (core.Config.Order.IsEmpty) return "Add items to the order first.";
        if (!plan.CanStart) return "Get the missing items first; they are listed at the top of the plan.";
        if (!core.Plans.Ready) return "Your character can't do everything in this order yet; the plan lists what's in the way.";
        if (!core.Plans.ScripPlan.CanStart && core.Plans.ScripTasks.Count > 0) return "The collectables for scrips need items you have to get yourself; they are listed in the plan.";
        if (!Services.ClientState.IsLoggedIn) return "Log in first.";
        if (Services.Condition[ConditionFlag.Fishing]) return "Put the fishing rod away first (Quit).";
        if (Stock.FreeSlots() <= MinFreeSlots) return $"Your inventory has {MinFreeSlots} or fewer free slots.";
        var gather = GatherTargets.Build(plan, BagNq).Count > 0;
        var scripGather = core.Plans.ScripTasks.Count > 0 && GatherTargets.Build(core.Plans.ScripPlan, BagNq).Count > 0;
        var craft = plan.CraftSteps.Any(l => l.Crafts > 0);
        if (!gather && !craft && plan.Learn.Count == 0 && plan.Count(Supply.Vendor) == 0 && plan.Count(Supply.Drop) == 0) return "Nothing to gather, buy or craft for this order.";

        if ((gather || scripGather) && !Vnav.Available) return "vnavmesh isn't loaded.";
        if (FishBlocker() is { } fish) return fish;
        if ((plan.Count(Supply.Vendor) > 0 || plan.Learn.Any(l => l.WillBuy) || (core.Config.Stock.Retainers && RetainerWork().Count > 0)) && !Vnav.Available)
            return "vnavmesh isn't loaded; it walks to vendors, exchanges and summoning bells.";
        if (HuntBlocker() is { } hunt) return hunt;
        if (UnreachableVendorItem() is { } unreachable)
            return $"No vendor you can reach sells {core.Plans.Catalog!.ItemName(unreachable)} under your price cap; get it yourself, or attune to more aetherytes and aethernet shards.";
        if (craft && Raphael.ExecutablePath() == null) return "raphael-cli.exe wasn't found; reinstall Provenance.";
        return null;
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
        var plans = core.Plans;
        var fish = plans.Plan.Lines.Concat(plans.ScripTasks.Count > 0 ? plans.ScripPlan.Lines : Enumerable.Empty<PlanLine>())
            .Where(l => l.Supply == Supply.Fish && l.Remaining > 0).Select(l => l.ItemId).Distinct().ToList();
        if (fish.Count == 0) return null;
        var catalog = plans.Catalog!;
        var level = PlanService.JobLevel(FishAccess.Fisher);
        foreach (var id in fish)
        {
            if (catalog.Gather.Fish(id) is not { } info)
                return fishResult = $"Provenance doesn't know where {catalog.ItemName(id)} bites; get it yourself.";
            if (FishAccess.Blocker(catalog.Gather, info, level) is { } why)
                return fishResult = $"Can't fish {catalog.ItemName(id)} yet ({why}).";
        }
        if (GameState.BestGearset(FishAccess.Fisher) < 0)
            return fishResult = "No gearset saved for Fisher; save one so the run can change into it.";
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
        var plan = core.Plans.Plan;
        var drops = plan.Lines.Where(l => l.Supply == Supply.Drop && l.Remaining > 0).ToList();
        if (drops.Count == 0) return null;
        var catalog = core.Plans.Catalog!;
        var job = core.Config.Combat.ClassJob;
        if (job == 0) return huntResult = "This order has monster drops; pick a combat job in Settings.";
        if (Core.Workers.Combat.BasicCombo.For(job) == null) return huntResult = "Provenance has no combo for the combat job picked in Settings.";
        if (GameState.BestGearset(job) < 0) return huntResult = $"No gearset saved for {Core.Logic.Character.ClassJobs.Abbreviation(job)}, the combat job picked in Settings.";
        if (!Vnav.Available) return huntResult = "vnavmesh isn't loaded; it walks to the monsters.";
        var noMobs = drops.FirstOrDefault(l => catalog.Mobs.For(l.ItemId).Count == 0);
        if (noMobs != null) return huntResult = $"Provenance doesn't know where monsters that drop {catalog.ItemName(noMobs.ItemId)} spawn; get it yourself.";
        HuntOrders(out var noSpot);
        if (noSpot is { } item)
            return huntResult = $"The monsters that drop {catalog.ItemName(item)} are too strong for your {Core.Logic.Character.ClassJobs.Abbreviation(job)} or in zones you can't teleport to yet.";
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
            var ok = core.Plans.Catalog!.Vendors.For(line.ItemId).Where(o => cap == 0 || o.Price <= cap)
                .Any(o => areas.TryGetValue(o.TerritoryId, out var r) ? r : areas[o.TerritoryId] = Teleporter.CanReach(o.TerritoryId));
            if (!ok) { reachResult = line.ItemId; break; }
        }
        return reachResult;
    }
}
