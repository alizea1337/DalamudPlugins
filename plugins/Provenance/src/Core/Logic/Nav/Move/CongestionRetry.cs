namespace Provenance.Core.Logic.Nav.Move;

/// <summary>What to do about a refused teleport or zone change (<see cref="CongestionRetry.Seen"/>).</summary>
public enum CongestionAction { Retry, GiveUp }

/// <param name="Action">Try again, or stop and fail.</param>
/// <param name="At">Retry: the time (seconds, the caller's own clock) to ask again at.</param>
/// <param name="Try">Retry: which try this is, 1 up to <see cref="CongestionRetry.Tries"/>.</param>
public readonly record struct CongestionAnswer(CongestionAction Action, double At = 0, int Try = 0);

/// <summary>
/// The game refuses to leave an area under heavy server load ("Due to extreme server load, you were unable to leave this area",
/// LogMessage 754). The travel code asks again, <see cref="Tries"/> times, <see cref="Spacing"/> seconds apart; the next refusal
/// after those fails the trip. The same message seen again before the retry is due is the same refusal, not a new try. An arrival
/// (<see cref="Reset"/>) gives the tries back.
/// </summary>
public sealed class CongestionRetry
{
    /// <summary>Retries after a refusal (a starting value).</summary>
    public const int Tries = 3;

    /// <summary>Seconds between a refusal and the next ask (a starting value).</summary>
    public const double Spacing = 5;

    private int used;
    private double dueAt = double.NegativeInfinity;

    public CongestionAnswer Seen(double now)
    {
        if (now < dueAt) return new(CongestionAction.Retry, dueAt, used);
        if (used >= Tries) return new(CongestionAction.GiveUp);
        used++;
        dueAt = now + Spacing;
        return new(CongestionAction.Retry, dueAt, used);
    }

    public void Reset()
    {
        used = 0;
        dueAt = double.NegativeInfinity;
    }
}
