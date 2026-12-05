using System;

namespace Provenance.Core.Logic.Run;

/// <summary>What the game side tells <see cref="StayActive"/> this frame.</summary>
/// <param name="Enabled">The Security setting "Stay active during runs".</param>
/// <param name="Working">Some activity acts on its own right now (<see cref="ActivityHost.AnyWorking"/>).</param>
/// <param name="MovedByUs">When Provenance's own movement last moved the character (a trip outside a run included).</param>
public readonly record struct StayActiveView(bool Enabled, bool LoggedIn, bool Loading, bool Working, DateTime? MovedByUs);

/// <summary>
/// When the game's inactivity timers are put back to zero. The game counts only the player's own keys, clicks and
/// buttons as activity, so a long craft or wait that Provenance drives would otherwise end in the Away status, the
/// inactivity log-out or a duty's inactivity warning. Only while Provenance itself works (an activity, or its own
/// movement just now), never for an idle player, never for one already away, at most once a second.
/// </summary>
public sealed class StayActive
{
    /// <summary>How long after Provenance's own movement last moved the character that still counts as working.</summary>
    public static readonly TimeSpan OwnMovementCounts = TimeSpan.FromSeconds(2);

    private long lastSecond = -1;

    /// <summary>
    /// True when the timers are to be reset now (at most once in each second). <paramref name="away"/> (whether the
    /// character is already away from keyboard, <see cref="Away"/>) is asked only once everything else says yes, so
    /// the game is read once a second at most, not every frame.
    /// </summary>
    public bool Due(DateTime now, StayActiveView view, Func<bool> away)
    {
        if (!view.Enabled || !view.LoggedIn || view.Loading) return false;
        var moving = view.MovedByUs is { } moved && moved <= now && now - moved <= OwnMovementCounts;
        if (!view.Working && !moving) return false;
        var second = now.Ticks / TimeSpan.TicksPerSecond;
        if (second == lastSecond) return false;
        lastSecond = second;
        return !away();
    }

    /// <summary>
    /// The character is away from keyboard: the online status says so (the player's own /afk or the game's), or the
    /// automatic countdown runs negative, which it does once the game has marked them away. With the automatic Away
    /// turned off (limit not above 0) the countdown says nothing.
    /// </summary>
    public static bool Away(bool afkStatus, float autoAfkLimit, float afkTimer) => afkStatus || (autoAfkLimit > 0 && afkTimer < 0);

    /// <summary>
    /// The three timers read as counts of seconds (finite, under about eleven days either way). After a game update
    /// moved them, they read as garbage; <c>/prov selfcheck</c> says so.
    /// </summary>
    public static bool TimersLookReal(float afkTimer, float inputTimer, float contentInputTimer)
        => Real(afkTimer) && Real(inputTimer) && Real(contentInputTimer);

    private static bool Real(float seconds) => float.IsFinite(seconds) && MathF.Abs(seconds) < 1_000_000;
}
