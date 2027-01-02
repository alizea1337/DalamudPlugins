using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Scrips;
using Provenance.Core.Workers;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: the stops before gathering (retainers, vendors, monster drops) and what each has to do.
internal sealed partial class RunEngine
{
    // These workers hold a list from the start of their visit. Recheck it against
    // the rebuilt plan if another pair of saddlebag pages loaded on the journey.
    private bool moreSaddlebagStock;

    private string? PurchaseBlocker(uint item, int left, uint _)
    {
        if (!plans.CanDispatch()) return L("Wait for your bags to finish loading.");
        return moreSaddlebagStock ? StartRules.RecheckPurchase(ActivePlan[item], left) : null;
    }

    private bool? StillNeeded(uint item)
    {
        if (!moreSaddlebagStock) return true;
        if (ActivePlan[item] is not { } line) return false;
        if (Stock.OnHand(core.Config, plans.NeedsCollectable) is not { } stock) return null;
        return StartRules.FromRetainers(line, stock.GetValueOrDefault(item), plans.InArmoury(item)) > 0;
    }

    // Pair each dispatch with the bags on this tick. Never send the worker shopping on an unreadable inventory.
    private bool StockReadyToDispatch()
    {
        if (plans.CanDispatch()) return true;
        Stop(L("Wait for your bags to finish loading."), true, now: true);
        return false;
    }

    /// <summary>Before the next stage starts, and so before anything of it is changed: a moment for the bags, then the stop with the reason.</summary>
    private bool WaitsForBags(ScripBagStep step)
    {
        if (step is not (ScripBagStep.Wait or ScripBagStep.Stop)) return false;
        Detail = L("Waiting for your bags to load");
        if (step == ScripBagStep.Stop) Stop(L("Wait for your bags to finish loading."), true, now: true);
        return true;
    }

    private bool LogMaterialsReady(bool afterRetainers = true)
    {
        if (!StockReadyToDispatch()) return false;
        if (bookStop || plans.LogStock == null) return true;
        if (!plans.RefreshLogMaterials(afterRetainers && !scripPhase))
        {
            Stop(L("Wait for your bags to finish loading."), true, now: true);
            return false;
        }
        if (scripPhase || plans.Plan.Missing.Count == 0 && plans.Ready) return true;
        var blocks = RecipeBlocks();
        FailedItems = blocks.Select(b => b.ItemId).Where(id => id != 0).ToArray();
        Stop(blocks[0].Reason, true, now: true);
        return false;
    }

    private (Plan Round, Dictionary<uint, int> BeforeVisit)? scripVisit;

    /// <summary>The bags before a Logbook batch's visit, for what was asked of the retainers: what came is counted against them.</summary>
    private Dictionary<uint, int>? visitBags;

    /// <summary>Ordered items this run had to leave out though nothing was skipped at the crafting: the order isn't finished then.</summary>
    private readonly HashSet<uint> notGot = [];

    private bool MakesMore(uint item) => plans.Order.Lines.Any(l => l.ItemId == item && l.Open && l.Mode == Core.Logic.Orders.OrderMode.MakeMore);

    /// <param name="again">Another round of the same visit: what a skipped retainer held alone is left out, the rest still goes on.</param>
    private void StartRetainers(bool again = false)
    {
        if (!StockReadyToDispatch()) return;
        // A dropped round has already had its chance to pay. Do not advance the queue past an unpaid purchase.
        if (!again && !hosted && !scripPhase && StartRules.MissingPurchase(plans.Plan) is { } missing)
        {
            Stop(missing, true, now: true);
            return;
        }
        TakeAmounts();
        scripVisit = null;
        visitBags = null;
        var work = core.Config.Stock.Retainers ? RetainerWork() : new();
        if (work == null) { Stop(L("Wait for your bags to finish loading."), true, now: true); return; }
        if (work.Count == 0) { StartLearning(); return; }
        if (scripPhase && plans.LogStock != null)
        {
            if (Stock.InBags() is not { } bags)
            {
                Stop(L("Wait for your bags to finish loading."), true, now: true);
                return;
            }
            var requested = work.SelectMany(r => r.Items).Select(i => i.Item).Distinct();
            scripVisit = (ActivePlan, requested.ToDictionary(id => id, id => bags.GetValueOrDefault(id)));
        }
        else if (plans.LogStock != null && Stock.InBags() is { } now)
            visitBags = work.SelectMany(r => r.Items).Select(i => i.Item).Distinct().ToDictionary(id => id, id => now.GetValueOrDefault(id));
        Stage = RunStage.Retainers;
        Headline = L("Taking items from retainers");
        Retainers.Begin(work);
        Add(work.Count == 1 ? L($"Taking items from {work.Count} retainer.") : L($"Taking items from {work.Count} retainers."), false);
    }

    /// <summary>What a skipped retainer held is asked of the others that hold it. It ends: each round needs a retainer skipped for the first time.</summary>
    private void AfterRetainers()
    {
        if (!Retainers.Skipped || plans.LogStock != null) { StartLearning(); return; }
        if (!hosted)
        {
            // Planned again without the skipped one. An ordered item only it held may have no other source.
            plans.RefreshForHunt();
            notGot.UnionWith(plans.Plan.Lines.Where(l => l.IsTarget && l.Remaining > 0 && l.Supply is Supply.Exchange or Supply.Learn or Supply.Manual
                && (l.Supply == Supply.Learn || plans.CountFinishedTargets || !MakesMore(l.ItemId))).Select(l => l.ItemId));
        }
        StartRetainers(again: true);
    }

    /// <summary>The same for a Logbook batch, before its entries are settled: true when another retainer is asked.</summary>
    private bool AskOtherRetainers(RecipeStock stock)
    {
        if (!Retainers.Skipped || Retainers.Failure != null || visitBags is not { } before || Stock.InBags() is not { } bags) return false;
        var left = RetainerCache.Totals(core.Config);
        if (!ActivePlan.Lines.Any(l => left.GetValueOrDefault(l.ItemId) > 0 && stock.WithdrawalMissing(l, bags))) return false;
        stock.ReceiveScripDelivery(bags, before, left);
        plans.Invalidate();
        plans.Tick();
        if (RetainerWork() is not { Count: > 0 }) return false;
        StartRetainers(again: true);
        return true;
    }

    /// <summary>The ordered items left out that are still short, by name.</summary>
    private string NotGotNames()
    {
        if (hosted || notGot.Count == 0) return "";
        plans.RefreshForHunt();
        return string.Join(", ", notGot.Where(StillShort).Select(id => core.Plans.Catalog!.ItemName(id)));
    }

    private bool StillShort(uint item) => plans.Plan[item] is { Remaining: > 0 };

    private void StartVendors()
    {
        if (!LogMaterialsReady()) return;
        if (ScripFishingDisabled) { PlanAgainForNewSettings(); return; }
        plans.Invalidate();
        TakeAmounts();
        var purchases = Purchases();
        if (purchases.Count == 0) { StartHunt(); return; }
        Stage = RunStage.Vendors;
        Headline = L("Buying from vendors");
        Shopper.Begin(purchases);
        var stops = purchases.Select(p => p.Offer.NpcId).Distinct().Count();
        var buying = purchases.Count;
        Add(buying == 1
            ? stops == 1 ? L($"Buying {buying} item from {stops} vendor.") : L($"Buying {buying} item from {stops} vendors.")
            : stops == 1 ? L($"Buying {buying} items from {stops} vendor.") : L($"Buying {buying} items from {stops} vendors."), false);
    }

    private List<HuntOrder> HuntOrders(out uint? noSpot) => MaterialStops.Hunts(core, ActivePlan, GameState.BagCount, out noSpot);

    /// <summary>Monster drops after the vendors, before gathering.</summary>
    private void StartHunt()
    {
        if (!LogMaterialsReady()) return;
        plans.RefreshForHunt();
        if (!StockReadyToDispatch()) return;
        TakeAmounts();
        var orders = HuntOrders(out _);
        if (orders.Count == 0) { StartGatherOrCraft(); return; }
        Stage = RunStage.Hunt;
        Headline = L("Farming monster drops");
        Hunt.Begin(orders, core.Config.Combat.ClassJob);
        var farming = string.Join(", ", orders.Select(o => $"{o.Goal.Amount}× {core.Plans.Catalog!.ItemName(o.ItemId)}"));
        var farmer = Core.Logic.Character.ClassJobs.Abbreviation(core.Config.Combat.ClassJob);
        Add(L($"Farming {farming} as {farmer}."), false);
    }

    /// <summary>
    /// What to take from which retainer: for every item the plan counts as owned, the part that isn't
    /// in the bags or saddlebag, taken from the retainers that hold it (as last seen).
    /// </summary>
    private List<(ulong Retainer, string Name, List<(uint Item, int Amount)> Items)>? RetainerWork()
    {
        var result = new Dictionary<ulong, (string Name, List<(uint, int)> Items)>();
        if (!Services.PlayerState.IsLoaded || RetainerCache.Counted(core.Config, Services.PlayerState.ContentId) is not { } retainers) return new();
        var logStock = plans.LogStock;
        var onHand = logStock == null ? Stock.OnHand(core.Config, plans.NeedsCollectable) : null;
        if (logStock == null && onHand == null) return null;
        foreach (var line in ActivePlan.Lines)
        {
            var need = logStock?.ToWithdraw(line) ?? StartRules.FromRetainers(line, onHand!.GetValueOrDefault(line.ItemId), plans.InArmoury(line.ItemId));
            foreach (var (id, stock) in retainers.Where(r => !RetainerCache.WouldNotOpen(r.Key)).OrderByDescending(r => r.Value.Items.GetValueOrDefault(line.ItemId)))
            {
                if (need <= 0) break;
                var have = stock.Items.GetValueOrDefault(line.ItemId);
                if (have <= 0) continue;
                var take = Math.Min(have, need);
                if (!result.TryGetValue(id, out var entry)) result[id] = entry = (stock.Name, new List<(uint, int)>());
                entry.Items.Add((line.ItemId, take));
                need -= take;
            }
        }
        return result.Select(kv => (kv.Key, kv.Value.Name, kv.Value.Items)).ToList();
    }

    /// <summary>Ordered gear in the Armoury Chest counts as had (<see cref="PlanService.InArmoury"/>); a material there isn't bought again.</summary>
    private List<Purchase> Purchases()
    {
        var purchases = MaterialStops.Purchases(core, ActivePlan, Add, Shopper.TurnedAway);
        foreach (var p in purchases.Where(WaitsInArmoury))
        {
            Add(Shopper.InArmoury(core.Plans.Catalog!.ItemName(p.ItemId)), true);
            if (ActivePlan[p.ItemId]?.IsTarget == true) notGot.Add(p.ItemId);
        }
        return purchases.Where(p => !WaitsInArmoury(p)).ToList();

        // A line that makes more is a new wish each time; one that restocks would find the piece missing from the bags at every start.
        bool WaitsInArmoury(Purchase p) => Shopper.WentToArmoury(p.ItemId)
            && !(ActivePlan[p.ItemId]?.IsTarget == true && MakesMore(p.ItemId));
    }
}
