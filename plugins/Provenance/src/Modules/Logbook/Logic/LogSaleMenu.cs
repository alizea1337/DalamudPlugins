using System;

namespace Provenance.Modules.Logbook.Logic;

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
