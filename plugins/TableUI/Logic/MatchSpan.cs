namespace TableUI.Logic;

internal enum MatchPhase { Idle, Playing, Over }

internal enum MatchStep { None, Started, Over }

/// <summary>
/// One match from the table showing play to the table closing. A match is only counted once it was seen in play by this
/// plugin instance, so a reload on the results screen never counts it twice, and its result counts once however many
/// frames it stays on screen.
/// </summary>
internal sealed class MatchSpan
{
    private long overAt;
    public MatchPhase Phase { get; private set; }
    /// <summary>When the match was first seen in play (milliseconds tick); null outside a match.</summary>
    public long? Since { get; private set; }

    public MatchStep Seen(bool over, long now)
    {
        switch (Phase)
        {
            case MatchPhase.Idle when !over:
                Phase = MatchPhase.Playing;
                Since = now;
                return MatchStep.Started;
            case MatchPhase.Playing when over:
                Phase = MatchPhase.Over;
                overAt = now;
                return MatchStep.Over;
            default:
                return MatchStep.None;
        }
    }

    /// <summary>The table closed: the phase it was in, and the next table is a new match.</summary>
    public MatchPhase Gone()
    {
        var was = Phase;
        Phase = MatchPhase.Idle;
        Since = null;
        return was;
    }

    /// <summary>Milliseconds the match has run; it stops at the result. 0 outside a match.</summary>
    public long Elapsed(long now) => Since is not { } since ? 0 : (Phase == MatchPhase.Over ? overAt : now) - since;

    /// <summary>m:ss, or h:mm:ss from an hour.</summary>
    public static string Format(long ms)
    {
        long seconds = Math.Max(0, ms) / 1000;
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
    }
}

/// <summary>A reading counts once it has held for a second, or after five seconds whatever it shows.</summary>
internal sealed class Steady<T>
{
    private long? start;
    private long since;
    private T? last;

    public bool Settled(T value, long now)
    {
        if (start == null || !EqualityComparer<T>.Default.Equals(value, last))
        {
            start ??= now;
            since = now;
            last = value;
        }
        return now - since >= 1000 || now - start >= 5000;
    }
}
