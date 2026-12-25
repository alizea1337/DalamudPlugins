using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Relics.Data;
using Provenance.Modules.Relics.Game;
using Provenance.Modules.Relics.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Run;

internal sealed partial class RelicRun
{
    private RelicSettlement? settlement;
    public RelicPurchaseReview? ForgetReview { get; private set; }
    public static string CheckingPurchase => L("Checking the purchase. Close the shop and any open questions.");
    public bool SettlingPurchase => State?.ConfirmedOrder is { } order
        && (settlement is not { Finished: true } || !ReferenceEquals(settlement.Order, order));

    // Track Yes from the first observed frame, including after reload. Only the stopped run
    // can give the allowance back: its production worker has written its last checkpoint.
    public void ObservePurchase(long now)
    {
        if (State is not { ConfirmedOrder: { } order } state)
        {
            settlement = null;
            return;
        }
        if (!ReferenceEquals(settlement?.Order, order)) settlement = new(order, now);
        if (Active || settlement.Finished) return;
        var closed = !core.Activities.AnyActive && !QuestSteps.Loading && Services.Objects.LocalPlayer != null
            && !Scene.Busy && !GameState.Occupied && RelicWindows.Unexpected() == null;
        var ready = settlement.Ready(now, closed);
        if (!ready && !settlement.Expired(now)) return;
        settlement.Finished = true;
        if (ReadPurchase(out var stock) is not { } seen || !ReferenceEquals(seen.Order, order)) return;
        var result = order switch
        {
            VendorPurchase => state.SettleConfirmed(seen.Held, seen.Balance, ready),
            RelicPending when stock != null => state.SettleConfirmedBase(stock, seen.Balance, ready),
            _ => PurchaseOutcome.Pending,
        };
        if (result == PurchaseOutcome.Pending)
        {
            Status = state.Stopped = seen.Describe(ItemName(seen.Item));
        }
        else
        {
            ResolvePurchase(order);
            ForgetReview = null;
            if (result == PurchaseOutcome.NotBought)
                DebugLog.Write(Name, $"Purchase of {seen.Quantity} x {seen.Item} not bought: stock and balance unchanged after Yes.");
            Status = state.Stopped = result == PurchaseOutcome.NotBought
                ? L("The purchase didn’t go through. Nothing was spent.")
                : L("Purchase confirmed.");
        }
        if (result == PurchaseOutcome.Received && order is RelicPending { Decision: RelicDecision.BuySupply }
            && !ReserveItems(state)) Status = state.Stopped = L("The components couldn’t be reserved. Check your bags.");
        core.Config.Save();
    }

    private void ResolvePurchase(object order)
    {
        if (order is VendorPurchase vendor && RelicPurchaseReview.RecoveryFor(vendor, core.Recovery.Pending) is { } entry)
            core.Recovery.Resolve(Name, entry);
    }

    private string ItemName(uint item) => core.Plans.Catalog?.ItemName(item) ?? L($"Item {item}");

    private RelicPurchaseReview? ReadPurchase(out RelicStock? stock)
    {
        stock = null;
        if (Character == 0 || Who != Character) return null;
        var state = State;
        var review = RelicPurchaseReview.For(state, core.Recovery.Pending);
        if (review == null || QuestSteps.Loading || Services.Objects.LocalPlayer == null) return review;
        if (review.Order is not RelicPending)
            return review with
            {
                Held = Stock.BagsReady() ? GameState.ReceivedCount(review.Item) : null,
                Balance = Stock.CurrencyReady() ? GameState.BagCount(1) : null,
            };
        if (state == null || Selected is not { } data) return review;
        var snapshot = Read(data, [state.Job], out var current, state);
        stock = current;
        return review with
        {
            Held = current.Count(review.Item),
            Balance = snapshot?.Reading?.Currencies.TryGetValue(review.Currency, out var value) == true ? value : null,
        };
    }

    public void ReviewForForget()
    {
        if (!Active) ForgetReview = ReadPurchase(out _);
    }

    public void KeepRun() => ForgetReview = null;

    public void Forget(RelicPurchaseReview? reviewed = null)
    {
        if (Active || SettlingPurchase || Character == 0 || Who != Character) return;
        if (reviewed == null)
        {
            if (ForgetBlocker != null || State == null) return;
        }
        else
        {
            if (core.Activities.AnyActive || !ReferenceEquals(ForgetReview, reviewed)) return;
            ForgetReview = null;
            if (!reviewed.Matches(ReadPurchase(out _))
                || reviewed.Recovery is { } entry && !core.Recovery.Resolve(Name, entry))
            {
                Status = L("The purchase details changed. Review them again before you forget this run.");
                return;
            }
        }
        core.Config.RelicRuns.Remove(Character);
        core.Reservations.Release(Name);
        core.Config.Save();
        Status = null;
    }
}
