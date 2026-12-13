using System;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>
/// The time a rank quest's play has been working, without the pauses (a cutscene watched, a step the player did), and how
/// many times the player has started it this run. Past <see cref="Limit"/> the run stops and asks; past
/// <see cref="MaxPlays"/> it no longer offers the button.
/// </summary>
public sealed class RankPlayClock
{
    /// <summary>A whole rank quest at most: several zone trips, cutscenes and fights.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(45);
    /// <summary>Starts of one quest per run (the first and two more after a stop); the run never starts it again by itself.</summary>
    public const int MaxPlays = 3;

    private TimeSpan spent;
    private DateTime since;

    public RankPlayClock(DateTime now) => since = now;

    public bool Running => since != default;

    public void Pause(DateTime now)
    {
        if (!Running) return;
        spent += now - since;
        since = default;
    }

    public void Resume(DateTime now)
    {
        if (!Running) since = now;
    }

    public TimeSpan Spent(DateTime now) => spent + (Running ? now - since : TimeSpan.Zero);

    public bool Expired(DateTime now) => Spent(now) >= Limit;

    /// <summary>Another start of a quest started <paramref name="plays"/> times already is allowed.</summary>
    public static bool MayStart(int plays) => plays < MaxPlays;
}
