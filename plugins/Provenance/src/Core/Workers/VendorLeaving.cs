using System;
using System.Linq;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Workers;

/// <summary>
/// Closes what a cancelled <see cref="Shopper"/> left open at its vendor. A stop ends the run at once and nothing ticks the shopper
/// after that, but its talk, its menu and a menu that comes back after the shop closed would keep the character standing there.
/// Which windows are still that visit's is decided by <see cref="LeftVisit"/>; a Yes/No is never answered, and while one is open
/// nothing is closed under it.
/// </summary>
internal sealed class VendorLeaving(ActivityHost activities) : IFrameObserver
{
    private readonly LeftVisit visit = new();

    /// <param name="answerBy">A click on the vendor is still out: its talk may open until then. Null: none is.</param>
    public void Begin(ulong vendor, DateTime? answerBy) => visit.Begin(vendor, DateTime.UtcNow, answerBy);

    /// <summary>A shopper sets off again.</summary>
    public void End() => visit.End();

    public void Observe()
    {
        if (!visit.Active) return;
        if (!Services.ClientState.IsLoggedIn || GameState.AreaLoads.Loading) { visit.End(); return; }
        // An activity at work owns the windows, and the one stopped may take a few frames to end: neither is a reason to give up.
        var hold = Scene.Busy || activities.AnyWorking || Interact.IsOpen("SelectYesno");
        if (!visit.CloseNow(DateTime.UtcNow, FailureWindow.CurrentActor(), CounterVisit.AnyOpen(CounterVisit.Vendor), GameState.Occupied, hold)) return;
        DebugLog.Write("shop", $"closing what the shopper left open: {string.Join(", ", CounterVisit.Vendor.Where(Interact.IsOpen))}");
        CounterVisit.Close(CounterVisit.Vendor);
    }
}
