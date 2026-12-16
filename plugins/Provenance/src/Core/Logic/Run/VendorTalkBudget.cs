using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Core.Logic.Run;

/// <summary>A vendor gets a bounded number of clicks, not a bounded number of guard polls.</summary>
internal sealed class VendorTalkBudget
{
    private const int MaxClicks = 6;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private DateTime deadline;
    private int clicks;
    private int lastWrongShop;
    private int lastMenuReturn;

    public void Start(DateTime now)
    {
        lastMenuReturn = -1;
        lastWrongShop = 0;
        Renew(now);
    }

    // A vendor can sell through several menus. Reopening the same directly accessed shop cannot advance the search.
    public bool TryAnotherShop(int menuAttempt, DateTime now)
    {
        if (menuAttempt <= lastWrongShop) return false;
        lastWrongShop = menuAttempt;
        Renew(now);
        return true;
    }

    public void ReturnedToMenu(int menuAttempt, DateTime now)
    {
        if (menuAttempt <= lastMenuReturn) return;
        lastMenuReturn = menuAttempt;
        Renew(now);
    }

    private void Renew(DateTime now)
    {
        deadline = now + Patience;
        clicks = 0;
    }

    public bool Expired(DateTime now) => now >= deadline;
    public bool ClicksUsed => clicks >= MaxClicks;

    public static int ExactEntry(IReadOnlyList<string> entries, IReadOnlyList<string> path, int step)
    {
        if (step < 0 || step >= path.Count) return -1;
        var match = -1;
        for (var i = 0; i < entries.Count; i++)
        {
            if (!MenuText.Same(entries[i], path[step])) continue;
            if (match >= 0) return -1;
            match = i;
        }
        return match;
    }

    /// <summary>Null is the interaction guard waiting, standing up, or walking to a better spot, not a sent click.</summary>
    public void Observe(bool? sent)
    {
        if (sent.HasValue) clicks++;
    }
}
