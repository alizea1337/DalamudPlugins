using System;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>What a step of a movement test waits for: the previous step, or a moment of the jump after it.</summary>
public enum MoveCue
{
    /// <summary>The previous step (or the test's start).</summary>
    Start,
    /// <summary>The first frame off the ground after the previous step.</summary>
    Airborne,
    /// <summary>The first frame off the ground that is lower than the one before it, after the previous step.</summary>
    Apex,
    /// <summary>The first frame back on the ground after being off it, after the previous step.</summary>
    Landed,
}

/// <summary>
/// One step: <see cref="After"/> seconds past its <see cref="Cue"/>, it changes what is held. <see cref="Turn"/> is the heading in
/// degrees from the heading at the test's start (left positive, as the game's rotation turns); <see cref="Jump"/> presses Jump once.
/// </summary>
public readonly record struct MoveStep(MoveCue Cue, float After, bool? Move = null, float? Turn = null, bool? Walk = null, bool Jump = false);

/// <summary>A scripted series of inputs that measures one thing about how the character moves.</summary>
public sealed record MoveTest(string Name, string What, MoveStep[] Steps);

/// <summary>A frame of the character as the test sees it (seconds, feet, off the ground).</summary>
public readonly record struct MoveFrame(double Time, Vector3 Position, bool Airborne);

/// <summary>What to hold this frame: forward or not, the heading (game rotation, radians), walking, a Jump press; or the test is over.</summary>
public readonly record struct MoveCommand(bool Move, float Heading, bool Walk, bool Jump, bool Done);

/// <summary>
/// Runs a <see cref="MoveTest"/> frame by frame: each step fires once its cue has come after the previous step and its delay has
/// passed. After the last step the test ends once the character is on the ground and still for <see cref="SettleSeconds"/>, and
/// always by <see cref="Limit"/> seconds.
/// </summary>
public sealed class MoveTestRun(MoveTest test, float startHeading)
{
    public const double Limit = 10;
    public const double SettleSeconds = 0.5;
    private const float StillMeters = 0.005f;

    private int next;
    private double? start, cueAt, cueSeen, stillSince;
    private bool airSinceStep, move, walk, ended;
    private float turn;
    private MoveFrame? previous;

    public int StepsDone => next;

    public MoveCommand Next(MoveFrame f)
    {
        start ??= f.Time;
        cueAt ??= f.Time;
        if (ended || f.Time - start.Value > Limit) return End();
        var jump = false;
        if (next < test.Steps.Length)
        {
            var step = test.Steps[next];
            var cue = CueTime(step.Cue, f);
            if (cue is { } at && f.Time - at >= step.After)
            {
                if (step.Move is { } m) move = m;
                if (step.Walk is { } w) walk = w;
                if (step.Turn is { } t) turn = t;
                jump = step.Jump;
                next++;
                cueAt = f.Time;
                airSinceStep = false;
                cueSeen = null;
            }
        }
        if (f.Airborne) airSinceStep = true;
        if (next >= test.Steps.Length && !jump)
        {
            var still = !f.Airborne && previous is { } p && !p.Airborne && Vector3.Distance(p.Position, f.Position) <= StillMeters;
            stillSince = still ? stillSince ?? Math.Max(previous!.Value.Time, cueAt!.Value) : null;
            if (stillSince is { } since && f.Time - since >= SettleSeconds) return End();
        }
        previous = f;
        return new MoveCommand(move, startHeading + turn * MathF.PI / 180f, walk, jump, false);
    }

    /// <summary>When the step's cue came (it stays come once seen), or null while it hasn't.</summary>
    private double? CueTime(MoveCue cue, MoveFrame f)
    {
        if (cueSeen != null) return cueSeen;
        var come = cue switch
        {
            MoveCue.Start => true,
            MoveCue.Airborne => f.Airborne,
            MoveCue.Apex => f.Airborne && previous is { Airborne: true } p && f.Position.Y < p.Position.Y,
            MoveCue.Landed => !f.Airborne && airSinceStep,
            _ => false,
        };
        if (!come) return null;
        cueSeen = cue == MoveCue.Start ? cueAt : f.Time;
        return cueSeen;
    }

    private MoveCommand End()
    {
        ended = true;
        return new MoveCommand(false, 0, false, false, true);
    }
}

/// <summary>
/// The named tests of <c>/prov nav move</c>. Each starts standing, facing an open stretch; the turns and the jumps go forward, the
/// side tests to the left. Together they measure speed and acceleration on foot, the turn rate, the jumps (standing, from a run,
/// walking) and what steering in the air does.
/// </summary>
public static class MoveTests
{
    private static MoveStep Go(float after = 0.3f) => new(MoveCue.Start, after, Move: true);
    private static MoveStep Stop(MoveCue cue = MoveCue.Start, float after = 0f) => new(cue, after, Move: false);
    private static MoveStep JumpAfter(float after) => new(MoveCue.Start, after, Jump: true);

    public static readonly MoveTest[] All =
    [
        new("accel", "run 2 s from standing, then let go: speed up and slow down", [Go(), Stop(after: 2f)]),
        new("walk", "walk 2 s from standing, then let go", [new(MoveCue.Start, 0.3f, Move: true, Walk: true), Stop(after: 2f)]),
        new("turn90", "run, turn a quarter left, run on, stop: the turn rate and the curve", [Go(), new(MoveCue.Start, 1.5f, Turn: 90f), Stop(after: 1.5f)]),
        new("turn180", "run, turn back, run on, stop", [Go(), new(MoveCue.Start, 1.5f, Turn: 180f), Stop(after: 1.5f)]),
        new("hop", "a standing jump, nothing held", [JumpAfter(0.3f)]),
        new("hopfwd", "forward and Jump on the same frame from standing, held to the landing", [new(MoveCue.Start, 0.3f, Move: true, Jump: true), Stop(MoveCue.Landed)]),
        new("hopfwd2", "forward, Jump 0.1 s later, held to the landing", [Go(), JumpAfter(0.1f), Stop(MoveCue.Landed)]),
        new("runjump", "run 1.5 s, jump, hold forward to the landing", [Go(), JumpAfter(1.5f), Stop(MoveCue.Landed)]),
        new("walkjump", "walk 1.5 s, jump, hold to the landing", [new(MoveCue.Start, 0.3f, Move: true, Walk: true), JumpAfter(1.5f), Stop(MoveCue.Landed)]),
        new("release", "run, jump, let go of forward at the top", [Go(), JumpAfter(1.5f), Stop(MoveCue.Apex)]),
        new("releaseearly", "run, jump, let go of forward just after leaving the ground", [Go(), JumpAfter(1.5f), Stop(MoveCue.Airborne, 0.05f)]),
        new("late", "a standing jump, forward pressed at the top", [JumpAfter(0.3f), new(MoveCue.Apex, 0f, Move: true), Stop(MoveCue.Landed)]),
        new("lateearly", "a standing jump, forward pressed just after leaving the ground", [JumpAfter(0.3f), new(MoveCue.Airborne, 0.05f, Move: true), Stop(MoveCue.Landed)]),
        new("reverse", "run, jump, turn back at the top, hold forward", [Go(), JumpAfter(1.5f), new(MoveCue.Apex, 0f, Turn: 180f), Stop(MoveCue.Landed)]),
        new("reverseearly", "run, jump, turn back just after leaving the ground", [Go(), JumpAfter(1.5f), new(MoveCue.Airborne, 0.05f, Turn: 180f), Stop(MoveCue.Landed)]),
        new("side", "run, jump, turn a quarter left at the top, hold forward", [Go(), JumpAfter(1.5f), new(MoveCue.Apex, 0f, Turn: 90f), Stop(MoveCue.Landed)]),
        new("sideearly", "run, jump, turn a quarter left just after leaving the ground", [Go(), JumpAfter(1.5f), new(MoveCue.Airborne, 0.05f, Turn: 90f), Stop(MoveCue.Landed)]),
        new("twice", "run, jump, turn back at the top, then forward again 0.1 s later: does a second change count", [Go(), JumpAfter(1.5f), new(MoveCue.Apex, 0f, Turn: 180f), new(MoveCue.Start, 0.1f, Turn: 0f), Stop(MoveCue.Landed)]),
        new("chain", "run, jump, jump again the moment it lands, hold forward", [Go(), JumpAfter(1.5f), new(MoveCue.Landed, 0f, Jump: true), Stop(MoveCue.Landed)]),
        new("short", "run 0.3 s, jump, hold forward: a short run-up", [Go(), JumpAfter(0.3f), Stop(MoveCue.Landed)]),
    ];
}
