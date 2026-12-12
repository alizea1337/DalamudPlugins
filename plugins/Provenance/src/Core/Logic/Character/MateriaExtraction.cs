using System;

namespace Provenance.Core.Logic.Character;

internal enum MateriaHandoff { Continue, Wait, Close }

/// <summary>
/// One materia extraction's progress: its time limit, the pieces it has done, the wait for the last piece's materia, and
/// the few seconds its windows get to close afterwards. It counts as under way only within its time limit, so a run that
/// stopped ticking it halfway can't keep anything (the run's free-slot stop) waiting on it for ever.
/// </summary>
public sealed class MateriaExtraction
{
    /// <summary>How long a confirmed piece's materia and spiritbond reset get to show up before the bags are counted anyway.</summary>
    public static readonly TimeSpan ResultArrives = TimeSpan.FromSeconds(5);
    /// <summary>How long its windows are tried to close after it ended (they can't while the game is busy with a scene).</summary>
    public static readonly TimeSpan CloseFor = TimeSpan.FromSeconds(3);

    /// <summary>A few seconds a piece, and never less than a minute.</summary>
    public static TimeSpan TimeLimit(int pieces) => TimeSpan.FromSeconds(Math.Max(60, 20 + 8 * pieces));

    private bool started;
    private DateTime deadline;
    private int lastPieces;
    private DateTime? confirmedAt;
    private int piecesAtConfirm;
    private DateTime? closeUntil;

    /// <summary>Pieces whose spiritbond reset during this extraction (a click the game didn't act on counts for nothing).</summary>
    public int Extracted { get; private set; }

    /// <summary>The attempt closed early to hand over. Keep the outcome through window cleanup.</summary>
    internal bool HandedOff { get; private set; }

    public void Start(DateTime now, int pieces)
    {
        started = true;
        deadline = now + TimeLimit(pieces);
        lastPieces = pieces;
        confirmedAt = null;
        closeUntil = null;
        Extracted = 0;
        HandedOff = false;
    }

    /// <summary>The owning worker must still tick this attempt through timeout and window cleanup.
    /// Unlike UnderWay, this must never gate the run's free-slot stop.</summary>
    public bool Pending => started || closeUntil.HasValue;

    public bool UnderWay(DateTime now) => started && now <= deadline;
    public bool TimedOut(DateTime now) => started && now > deadline;

    /// <summary>A piece's extraction was confirmed, with this many pieces at 100% just before.</summary>
    public void Confirmed(DateTime now, int pieces)
    {
        Observe(pieces);
        confirmedAt = now;
        piecesAtConfirm = pieces;
    }

    /// <summary>The pieces at 100% now: each one fewer is a piece done.</summary>
    public void Observe(int pieces)
    {
        if (pieces < lastPieces) Extracted += lastPieces - pieces;
        lastPieces = pieces;
    }

    /// <summary>The last confirmed piece's materia isn't in the bags yet (its spiritbond hasn't reset), and there's still time for it.</summary>
    public bool AwaitingResult(DateTime now, int pieces)
    {
        Observe(pieces);
        return confirmedAt is { } at && pieces >= piecesAtConfirm && now - at < ResultArrives;
    }

    /// <summary>A handoff or a change of gear (unknown piece count) waits only for an already confirmed piece.</summary>
    internal MateriaHandoff Handoff(DateTime now, int? pieces, bool requested)
    {
        if (!requested && pieces != null) return MateriaHandoff.Continue;
        if (AwaitingResult(now, pieces ?? lastPieces)) return MateriaHandoff.Wait;
        HandedOff = true;
        return MateriaHandoff.Close;
    }

    /// <summary>Over (or cancelled): no longer under way.</summary>
    public void End()
    {
        started = false;
        confirmedAt = null;
        closeUntil = null;
    }

    /// <summary>Over, with its windows still to close for <see cref="CloseFor"/>.</summary>
    public void BeginClosing(DateTime now)
    {
        End();
        closeUntil = now + CloseFor;
    }

    public bool Closing(DateTime now) => closeUntil is { } until && now <= until;
}
