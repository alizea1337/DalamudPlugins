using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Run;

/// <summary>What a stop has to see to before a shopper's trip may end.</summary>
public enum StopShopping
{
    /// <summary>On the way to a vendor, or with nothing under way: ends at once.</summary>
    EndNow,
    /// <summary>At the vendor with nothing ordered: its windows are left first.</summary>
    LeaveWindows,
    /// <summary>Ordered, and the shop's question has no Yes yet: declined, so nothing is paid, then the windows are left.</summary>
    DeclineOrder,
    /// <summary>The Yes is sent: the shop's receipt is waited for, so the purchase is counted, then the windows are left.</summary>
    AwaitReceipt,
}

/// <summary>What the last look at the bags says before an order's Yes.</summary>
public enum LastLook { GoOn, Hold, Decline }

/// <summary>One rule for the stops that leave a vendor first: a production pass's own, the fisher's on a bait trip, the Grand Company's.</summary>
internal static class StopShoppingRule
{
    /// <summary>Longer than a receipt and the leaving of the windows may take together: a game that stays busy can't hold a stop past it.</summary>
    public static readonly TimeSpan Within = TimeSpan.FromMinutes(1);

    /// <summary>What a stop leaves for the player when a purchase or a shop's windows didn't settle in time.</summary>
    public static string Unsettled => L("Could not finish at the shop. Check its window and your bags before continuing.");

    /// <summary>
    /// Stock can come into sight between choosing an amount and the shop's question, a saddlebag just opened for one: then the order
    /// is for too many. Asked before every click that commits (the can't-equip warning's box and Yes, and the purchase's own). An order
    /// whose Yes is sent is only waited for.
    /// </summary>
    /// <param name="sinceOrder">A hold ends early enough to decline before the order's own time limit.</param>
    public static LastLook BeforeYes(bool canDecline, bool readable, bool outdated, TimeSpan sinceOrder)
        => !canDecline ? LastLook.GoOn
            : !readable ? sinceOrder < TimeSpan.FromSeconds(ExchangeReceipt.TimeoutSeconds / 2.0) ? LastLook.Hold : LastLook.Decline
            : outdated ? LastLook.Decline : LastLook.GoOn;

    /// <param name="atVendor">The shopper has arrived; its visit, the leaving of the windows included, isn't over.</param>
    /// <param name="spending">The purchases' ledger, which other shoppers may share: only this one's order counts.</param>
    public static StopShopping For(bool atVendor, VendorSpending? spending, object shopper)
        => spending?.PendingFor(shopper) > 0 ? spending.CanDecline(shopper) ? StopShopping.DeclineOrder : StopShopping.AwaitReceipt
            : atVendor ? StopShopping.LeaveWindows : StopShopping.EndNow;

    /// <summary>
    /// A second stop doesn't wait for the windows to be left. An open order is still waited for (its own time limit ends it): it may
    /// be on its way without the ledger knowing, before its question opens or after the can't-equip warning's Yes.
    /// </summary>
    public static bool EndsOnSecondStop(StopShopping now) => now is StopShopping.EndNow or StopShopping.LeaveWindows;

    /// <summary>
    /// A pause asked for holds before the rest of this vendor's list: when it was asked to (<paramref name="beforeNextPurchase"/>), and
    /// when the character can't go on (it sits, as the game then lets it neither travel nor talk, or another plugin moves it) and the
    /// shopper would fail. An open order is settled first.
    /// </summary>
    public static bool PauseHoldsNow(bool beforeNextPurchase, bool cantGoOn, StopShopping now)
        => (beforeNextPurchase || cantGoOn) && now is StopShopping.EndNow or StopShopping.LeaveWindows;
}
