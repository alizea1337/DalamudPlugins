using System;
using System.Globalization;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// For the log only: from when the game would have taken the first action of a synthesis. The crafter gives it a fixed second after
/// the window opens; this shows whether that second is needed. Times count from the window's opening.
/// </summary>
internal sealed class FirstCraftAction
{
    /// <summary>Since when, without a break, there was no animation lock, and since when the action was usable as well.</summary>
    private TimeSpan? unlocked, possible;

    /// <param name="usable">The game says the action can be used.</param>
    public void Look(TimeSpan sinceOpened, float animationLock, bool usable)
    {
        unlocked = animationLock > 0 ? null : unlocked ?? sinceOpened;
        possible = animationLock > 0 || !usable ? null : possible ?? sinceOpened;
    }

    public string Sent(TimeSpan sinceOpened) => string.Create(CultureInfo.InvariantCulture,
        $"{(possible is { } p ? $"possible from {Seconds(p)} s after the window opened" : "not possible before")}{(unlocked is { } u ? $" (no animation lock from {Seconds(u)} s)" : "")}, sent at {Seconds(sinceOpened)} s");

    private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
}
