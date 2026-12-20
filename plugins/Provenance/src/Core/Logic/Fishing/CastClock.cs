namespace Provenance.Core.Logic.Fishing;

/// <summary>What the fish timer's clock is showing.</summary>
public enum CastClockState
{
    /// <summary>No cast since the rod came out: nothing to show.</summary>
    None,
    /// <summary>The line is out: the clock counts up.</summary>
    Running,
    /// <summary>Something bit: the clock stopped at the bite and stays there until the next cast.</summary>
    Bit,
    /// <summary>The line came in without a bite: the clock stopped where it was.</summary>
    Ended,
}

/// <summary>The clock at one moment: seconds since the cast (frozen once it stopped).</summary>
public readonly record struct CastClockReading(CastClockState State, double Seconds);

/// <summary>
/// The fish timer's stopwatch, fed the rod's phase every frame (seconds on any steady clock). A cast starts it: the first
/// frame of <see cref="RodPhase.CastingOut"/> from any other phase (a mooch straight after a catch included), or of
/// <see cref="RodPhase.LineOut"/> straight from the rod being ready (the casting frame was missed). The lure animations and
/// the line settling are the same cast. The first frame of <see cref="RodPhase.Bite"/> stops it at the bite; the line
/// coming in without one stops it where it was. The last cast stays shown between casts, and putting the rod away clears it.
/// The polled edge comes a server round trip after the cast was pressed (the bite data counts from the press), so the clock
/// reads a fraction of a second short. Pure.
/// </summary>
public sealed class CastClock
{
    private RodPhase last = RodPhase.Idle;
    private CastClockState state;
    private double startedAt, stoppedAfter;

    /// <summary>Casts seen so far: a change tells a watcher a new cast went out.</summary>
    public int Casts { get; private set; }

    public void Observe(RodPhase phase, double now)
    {
        var newCast = phase == RodPhase.CastingOut && last != RodPhase.CastingOut
                      || phase == RodPhase.LineOut && last is RodPhase.Ready or RodPhase.Idle;
        if (newCast)
        {
            state = CastClockState.Running;
            startedAt = now;
            Casts++;
        }
        else if (state == CastClockState.Running && phase == RodPhase.Bite)
            Stop(CastClockState.Bit, now);
        else if (state == CastClockState.Running && phase is RodPhase.Busy or RodPhase.Ready)
            Stop(CastClockState.Ended, now);
        else if (phase == RodPhase.Idle)
            state = CastClockState.None;
        last = phase;
    }

    public CastClockReading Read(double now) => state switch
    {
        CastClockState.None => new CastClockReading(CastClockState.None, 0),
        CastClockState.Running => new CastClockReading(state, now - startedAt),
        _ => new CastClockReading(state, stoppedAfter),
    };

    private void Stop(CastClockState how, double now)
    {
        state = how;
        stoppedAfter = now - startedAt;
    }
}
