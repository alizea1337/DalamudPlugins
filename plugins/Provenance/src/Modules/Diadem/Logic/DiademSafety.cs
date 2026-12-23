using System;

namespace Provenance.Modules.Diadem.Logic;

/// <summary>
/// Decides whether Diadem gathering may act this frame. Leaving the duty, dying or logging out stops at once;
/// a load screen or a scene (the duty's opening event, for one) is waited out for a bounded time.
/// </summary>
internal static class DiademSafety
{
    public enum Verdict { Go, Wait, Stop }

    public static readonly TimeSpan Bound = TimeSpan.FromSeconds(60);

    public static Verdict Classify(bool inside, bool alive, bool loggingOut, bool busy, DateTime now, DateTime? waitingSince)
    {
        if (!inside || !alive || loggingOut) return Verdict.Stop;
        if (!busy) return Verdict.Go;
        return waitingSince is { } since && now - since >= Bound ? Verdict.Stop : Verdict.Wait;
    }

    /// <summary>Whether gathering may be started: a scene still playing (the duty's opening event) is no reason to refuse, it is waited out.</summary>
    public static bool MayStart(bool inside, bool alive, bool loggingOut, bool busy)
        => Classify(inside, alive, loggingOut, busy, default, waitingSince: null) != Verdict.Stop;
}
