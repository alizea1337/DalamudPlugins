using System;

namespace Provenance.Core.Logic.Run;

/// <summary>A vendor gets a bounded number of clicks, not a bounded number of guard polls.</summary>
internal sealed class VendorTalkBudget
{
    private const int MaxClicks = 6;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private DateTime deadline;
    private int clicks;

    public void Start(DateTime now)
    {
        deadline = now + Patience;
        clicks = 0;
    }

    public bool Expired(DateTime now) => now >= deadline;
    public bool ClicksUsed => clicks >= MaxClicks;

    /// <summary>Null is the interaction guard waiting, standing up, or walking to a better spot, not a sent click.</summary>
    public void Observe(bool? sent)
    {
        if (sent.HasValue) clicks++;
    }
}
