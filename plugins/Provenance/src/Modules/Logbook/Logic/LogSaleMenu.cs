using System;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>How the talk goes on after the shop was closed to be opened again: click its line on, pick the shop in the menu, or talk to the merchant afresh.</summary>
internal enum LogSaleReturn { Wait, Line, Menu, Merchant }

/// <summary>What to do about a shop lost during a visit.</summary>
internal enum LogSaleLoss { Reopen, EndVisit, Hold }

/// <summary>The gil shop a visit opened, by what the game says about it.</summary>
internal static class LogSaleShop
{
    /// <summary>
    /// The game's modes (FFXIVClientStructs): 1 the goods, 2 the buyback list. Assumed, not seen in game: the list can come up by itself
    /// after a sale (the report of 24 Dec 2026), and the shop still buys then. The debug log names the mode of a shop that was lost.
    /// </summary>
    public static bool TakesStacks(int mode, bool retainer) => mode is 1 or 2 && !retainer;

    /// <param name="held">The game still holds the character: the merchant's menu may be on its way.</param>
    public static LogSaleReturn Return(bool shop, bool talk, bool menu, bool held)
        => shop ? LogSaleReturn.Wait : talk ? LogSaleReturn.Line : menu ? LogSaleReturn.Menu : held ? LogSaleReturn.Wait : LogSaleReturn.Merchant;

    /// <summary>
    /// A shop lost during the visit is opened again: after a sale in it always, without one once, so a visit always ends. After that a
    /// visit that sold something is over (the bags have room again); only one that sold nothing is the player's to look at.
    /// </summary>
    public static LogSaleLoss Lost(int sold, int soldHere, int inVain, bool dialogue, bool anotherShop)
        => dialogue || anotherShop ? LogSaleLoss.Hold
            : soldHere > 0 || inVain == 0 ? LogSaleLoss.Reopen
            : sold > 0 ? LogSaleLoss.EndVisit : LogSaleLoss.Hold;
}

/// <summary>One stack's preparation. Payment can arrive before the previous menu and the buyback list settle.</summary>
internal sealed class LogSaleMenu
{
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(500);
    private DateTime? idleSince;

    // The native context menu has eight header values, followed by one value per entry.
    public static bool HasRows(uint rows, int values, int? rendered = null)
        => rows is > 0 and <= 32 && values >= 8 + rows && (rendered == null || rows == rendered);

    // The game can take the shop's window or its data away for a moment while it updates after a sale.
    private static readonly TimeSpan GoneAtMost = TimeSpan.FromSeconds(2);
    private DateTime? goneSince;

    /// <summary>The shop has been gone, or another one open, for too long to be an update. Nothing is clicked meanwhile.</summary>
    public bool ShopLost(DateTime now, bool there)
    {
        if (there) { goneSince = null; return false; }
        goneSince ??= now;
        return now - goneSince.Value >= GoneAtMost;
    }

    public void Interrupted() => idleSince = null;

    // Opening the inventory menu has no acknowledgement. A visible menu, even if not yet
    // clickable, rules out a second request. This is never used for the Sell click.
    private DateTime? retryAt;
    public void Requested(DateTime now) => retryAt = now.AddSeconds(2);
    public void Seen() => retryAt = null;
    public bool RetryMissing(DateTime now, bool idle, Func<bool> open)
    {
        if (retryAt is not { } at || !Ready(now, idle, dialogue: false) || now < at) return false;
        retryAt = null;
        if (open()) return true;
        // The bags might not be readable this frame. No request went out.
        retryAt = now.AddMilliseconds(250);
        return false;
    }

    public bool Ready(DateTime now, bool idle, bool dialogue)
    {
        if (!idle || dialogue) { Interrupted(); return false; }
        idleSince ??= now;
        return now - idleSince.Value >= Quiet;
    }
}
