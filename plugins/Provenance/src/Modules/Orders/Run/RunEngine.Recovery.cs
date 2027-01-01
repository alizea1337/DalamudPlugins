using System;
using System.Collections.Generic;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

internal sealed partial class RunEngine
{
    private ulong checkpointOwner;
    private DateTime nextReview;
    private bool recovered;
    public OrderCheckpoint? Checkpoint => !hosted && core.Recovery.Owner != 0
        ? core.Config.InterruptedOrders.GetValueOrDefault(core.Recovery.Owner) : null;
    public RecoveryPreview? Review { get; private set; }

    private string? SaveCheckpoint(OrderCheckpoint? previous)
    {
        checkpointOwner = 0;
        recovered = previous != null;
        if (!core.Config.Recovery.Enabled && previous == null) return null;
        var owner = core.Recovery.Owner;
        if (!Services.Framework.IsInFrameworkUpdateThread || owner == 0 || !Services.PlayerState.IsLoaded
            || owner != Services.PlayerState.ContentId || GameState.AreaLoads.Loading || !Stock.BagsReady() || stockAtRunStart is not { } start)
            return L("Wait for your character and bags to load.");
        if (!ReferenceEquals(previous, Checkpoint)) return L("Review the interrupted order on the Run page first.");
        if (previous == null)
        {
            var saved = OrderCheckpoint.Capture(plans.Order, start.All, start.Hq, start.Retainers,
                start.Saddlebag, GameState.CurrentJob, DateTime.UtcNow, core.Config.OrderQueue.Prepared, start.KnownRetainers, start.Gear);
            saved.PremiumSaddlebag = start.PremiumSaddlebag;
            saved.Timed = CurrentTimed(owner);
            saved.Exchanged = start.Exchanged;
            if (saved.SeenNewRetainers != null) saved.SeenNewRetainers = start.SeenNewRetainers;
            core.Config.InterruptedOrders[owner] = saved;
            core.Config.Save();
        }
        else if (previous.PinPremium(start.PremiumSaddlebag)) core.Config.Save();
        checkpointOwner = owner;
        Review = null;
        return null;
    }

    private Dictionary<uint, long> CurrentTimed(ulong owner) => plans.CountFinishedTargets
        ? new() : OrderCheckpoint.TimedFor(plans.Order, owner, id => plans.Plan[id]?.Supply == Supply.GatherTimed);

    private void EndCheckpoint(bool problem)
    {
        if (!problem && checkpointOwner != 0 && core.Config.InterruptedOrders.Remove(checkpointOwner))
            core.Config.Save();
        checkpointOwner = 0;
        Review = null;
        nextReview = default;
    }

    // Observe even when paused or the review window is closed. Once these pages have
    // loaded, moving an old stack into the main bags must not finish the order.
    private void ObserveSaddlebag()
    {
        if (hosted) return;
        var owner = Active ? startedBy : core.Recovery.Owner;
        if (owner == 0 || !Services.PlayerState.IsLoaded || owner != Services.PlayerState.ContentId) return;
        var start = Active ? stockAtRunStart : null;
        var saved = !Active || checkpointOwner == owner ? core.Config.InterruptedOrders.GetValueOrDefault(owner) : null;
        if (start == null && saved == null) return;
        var added = start != null ? Stock.AdditionalPages(start.Saddlebag, start.PremiumSaddlebag)
            : Stock.AdditionalPages(saved!.Saddlebag, saved.PremiumSaddlebag);
        if (added == null) return;
        if (start != null)
        {
            if (core.Config.Stock.Saddlebag && added.All.Count > 0) moreSaddlebagStock = true;
            stockAtRunStart = start.WithSaddlebag(added);
            plans.TrackSaddlebag(stockAtRunStart);
            if (plans.StockAtRunStart != null) plans.StockAtRunStart = stockAtRunStart;
        }
        if (saved == null) return;
        core.Config.InterruptedOrders[owner] = saved.WithSaddlebag(added);
        Review = null;
        nextReview = default;
        core.Config.Save();
    }

    private void ObserveReview()
    {
        if (hosted) return;
        var saved = Checkpoint;
        if (!ReferenceEquals(saved, Review?.Saved)) Review = null;
        if (saved == null || !core.Main.IsOpen || core.Activities.AnyActive || DateTime.UtcNow < nextReview) return;
        nextReview = DateTime.UtcNow.AddSeconds(1);
        Review = Compare(saved);
    }

    private RecoveryPreview? Compare(OrderCheckpoint saved)
    {
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId != core.Recovery.Owner
            || GameState.CurrentJob == 0 || GameState.AreaLoads.Loading || !Stock.BagsReady()
            || plans.StockEverywhere(saved.Saddlebag, saved.KnownRetainers, saved.PremiumSaddlebag) is not { } now) return null;
        var countedHigh = new Dictionary<uint, int>();
        if (Stock.Snapshot(core.Config, countedHigh) is not { } counted) return null;
        return new(saved, saved.Compare(now.All, now.Hq, now.Retainers, counted, countedHigh, now.ByRetainer, now.Gear), GameState.CurrentJob,
            core.Config.Security.MaxGilPerRun, PlanService.SettingsOf(core.Config) with { CountFinishedItems = plans.CountFinishedTargets },
            CurrentTimed(core.Recovery.Owner));
    }

    private bool CanEdit(OrderCheckpoint saved) => !core.Activities.AnyActive && Services.ClientState.IsLoggedIn
        && Services.PlayerState.IsLoaded && core.Recovery.Owner == Services.PlayerState.ContentId && ReferenceEquals(saved, Checkpoint);

    public void LoadOrder(OrderCheckpoint saved, OrderReplacement replacing)
    {
        if (!CanEdit(saved) || !replacing.Matches(plans.Order) || saved.Matches(plans.Order)) return;
        var previous = core.Config.Order;
        var queue = core.Config.OrderQueue;
        var previousBatch = queue.Prepared;
        if (saved.LoadOrder(queue) is not { } order) return;
        core.Config.Order = order;
        try { core.Changed(); }
        catch
        {
            core.Config.Order = previous;
            queue.Prepared = previousBatch;
            throw;
        }
        Review = null;
        nextReview = default;
        startChecks.Invalidate();
        plans.RebuildCountingScripsAgain();
    }

    public void TakeBackMakeAgain(OrderCheckpoint saved)
    {
        if (!CanEdit(saved) || !saved.MadeAgain(plans.Order)) return;
        saved.TakeBackMakeAgain(plans.Order);
        core.Changed();
        Review = null;
        nextReview = default;
        startChecks.Invalidate();
        plans.RebuildCountingScripsAgain();
    }

    public void Forget(OrderCheckpoint saved)
    {
        if (!CanEdit(saved)) return;
        core.Config.InterruptedOrders.Remove(core.Recovery.Owner);
        Review = null;
        core.Config.Save();
    }

    public void Recover(RecoveryPreview reviewed)
    {
        var saved = reviewed.Saved;
        if (core.Activities.AnyActive || !ReferenceEquals(saved, Checkpoint) || core.Recovery.Pending != null
            || !core.Config.Recovery.Enabled || !reviewed.Accepts(Compare(saved), plans.Order))
        {
            nextReview = default;
            Notify(L("Your order, job, bags or spending limit changed. Review the current figures first."), true);
            return;
        }

        // Rebuild the ordinary plan from the beginning of this exact order. No worker, queue cursor,
        // vendor confirmation or hand-in is restored. The player explicitly authorised a fresh budget.
        if (plans.StockEverywhere(saved.Saddlebag, saved.KnownRetainers, saved.PremiumSaddlebag) is not { } now)
        {
            Notify(L("Wait for your bags to finish loading."), true);
            return;
        }
        plans.StockAtRunStart = new RunStock(saved.All, saved.Hq, saved.Retainers, saved.Saddlebag)
            { PremiumSaddlebag = now.PremiumSaddlebag, Exchanged = saved.Exchanged, KnownRetainers = saved.KnownRetainers,
                SeenNewRetainers = saved.SeenNewRetainers ??= new(), Gear = saved.GearAtStart() }.OthersFrom(now);
        try
        {
            plans.RebuildCountingScripsAgain();
            startChecks.Invalidate();
            Shopper.ForgetTurnedAway();
            Books.ForgetTurnedAway();
            if (TryStart(recovery: saved) is { } why) Notify(L($"Can't start: {why}"), true);
        }
        finally
        {
            if (!Active)
            {
                plans.StockAtRunStart = null;
                plans.RebuildCountingScripsAgain();
                startChecks.Invalidate();
            }
        }
    }
}
