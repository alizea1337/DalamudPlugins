namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The ledges missed on one trip as its activity asked for it, and the time spent on getting over them. Travel asks again for the same
/// goal as often as it needs to, each time a new <see cref="Trip"/>: all of them share this, so no new ask starts the count again.
/// </summary>
public sealed class TripMisses
{
    /// <summary>The take-offs its next ways leave out.</summary>
    public LeftOutLedges LeftOut { get; } = new();

    /// <summary>The trip ends with this many misses.</summary>
    internal const int Most = 3;

    /// <summary>The misses seen: off the ledge and down elsewhere, or not across. A take-off the game refused isn't one.</summary>
    public int Seen { get; private set; }

    /// <summary>
    /// The trip ends with this many take-offs that came to nothing unseen, too: whatever refuses them (a status, a mount that won't come off)
    /// would refuse the next ledge as well. Two ledges with a fresh try each.
    /// </summary>
    internal const int MostUnseen = 4;

    /// <summary>The take-offs that came to nothing without a miss being seen.</summary>
    public int Unseen { get; private set; }

    /// <summary>Working out new ways after misses, landing and waiting included, may take this long in all (seconds).</summary>
    internal const double LongestRecovery = 60;

    /// <summary>From each miss until its new way was there, all together (seconds).</summary>
    public double Recovered { get; private set; }

    /// <summary>A ledge went wrong, and its new way isn't there yet.</summary>
    internal bool Recovering { get; set; }

    internal bool TooMany => Seen >= Most || Unseen >= MostUnseen;
    internal bool TooLong => Recovering && Recovered >= LongestRecovery;

    internal void Miss(bool seen)
    {
        if (seen) Seen++;
        else Unseen++;
    }

    /// <summary>This much time has passed, in a frame the trip was free to go on in.</summary>
    internal void Passed(double seconds)
    {
        if (Recovering && seconds > 0) Recovered += seconds;
    }
}
