using System;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>What a step of a movement test waits for: the previous step, or a moment of the jump after it.</summary>
public enum MoveCue
{
    /// <summary>The previous step (or the test's start).</summary>
    Start,
    /// <summary>
    /// The first frame risen above the crouch after the previous step: the airborne flag comes on with the crouch (0.09 s before
    /// the feet leave), so lift-off is the first frame <see cref="RiseMeters"/> above where the crouch began.
    /// </summary>
    LiftOff,
    /// <summary>The first frame after lift-off lower than the one before it (the top of the arc), after the previous step.</summary>
    Apex,
    /// <summary>The first frame back on the ground after being off it, after the previous step.</summary>
    Landed,
}

/// <summary>
/// One step: <see cref="After"/> seconds past its <see cref="Cue"/>, it changes what is held. <see cref="Turn"/> is the heading in
/// degrees from the heading at the test's start (left positive, as the game's rotation turns); <see cref="Jump"/> presses Jump once.
/// </summary>
public readonly record struct MoveStep(MoveCue Cue, float After, bool? Move = null, float? Turn = null, bool? Walk = null, bool Jump = false);

/// <summary>A scripted series of inputs that measures one thing about how the character moves; <see cref="Room"/> is the open floor it needs ahead, in yalms.</summary>
public sealed record MoveTest(string Name, string What, MoveStep[] Steps, float Room = 14f);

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
    /// <summary>Risen this far above the crouch, the feet have left the ground.</summary>
    public const float RiseMeters = 0.02f;

    private int next;
    private double? start, cueAt, cueSeen, stillSince;
    private bool airSinceStep, move, walk, ended, lifted;
    private float crouchY;
    private float turn;
    private MoveFrame? previous;

    public int StepsDone => next;

    public MoveCommand Next(MoveFrame f)
    {
        start ??= f.Time;
        cueAt ??= f.Time;
        if (ended || f.Time - start.Value > Limit) return End();
        // The jump under way: where its crouch began, and whether the feet have left the ground since.
        if (f.Airborne && previous is not { Airborne: true }) { crouchY = previous?.Position.Y ?? f.Position.Y; lifted = false; }
        var wasLifted = lifted;
        if (f.Airborne && f.Position.Y > crouchY + RiseMeters) lifted = true;
        if (!f.Airborne) lifted = false;
        var jump = false;
        if (next < test.Steps.Length)
        {
            var step = test.Steps[next];
            var cue = CueTime(step.Cue, f, wasLifted);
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
    private double? CueTime(MoveCue cue, MoveFrame f, bool wasLifted)
    {
        if (cueSeen != null) return cueSeen;
        var come = cue switch
        {
            MoveCue.Start => true,
            MoveCue.LiftOff => lifted && !wasLifted,
            MoveCue.Apex => lifted && wasLifted && previous is { } p && f.Position.Y < p.Position.Y,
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

    public static readonly MoveTest[] All = Build();

    private static MoveTest[] Build()
    {
        var tests = new System.Collections.Generic.List<MoveTest>
        {
            new("accel", "run 2 s from standing, then let go: speed up and slow down", [Go(), Stop(after: 2f)]),
            new("walk", "walk 2 s from standing, then let go", [new(MoveCue.Start, 0.3f, Move: true, Walk: true), Stop(after: 2f)]),
            new("turn90", "run, turn a quarter left, run on, stop: the turn rate and the curve", [Go(), new(MoveCue.Start, 1.5f, Turn: 90f), Stop(after: 1.5f)]),
            new("turn180", "run, turn back, run on, stop", [Go(), new(MoveCue.Start, 1.5f, Turn: 180f), Stop(after: 1.5f)]),
            new("hop", "a standing jump, nothing held", [JumpAfter(0.3f)]),
            new("runjump", "run 1.5 s, jump, hold forward to the landing", [Go(), JumpAfter(1.5f), Stop(MoveCue.Landed)]),
            new("walkjump", "walk 1.5 s, jump, hold to the landing", [new(MoveCue.Start, 0.3f, Move: true, Walk: true), JumpAfter(1.5f), Stop(MoveCue.Landed)]),
            new("chain", "run, jump, jump again the moment it lands, hold forward", [Go(), JumpAfter(1.5f), new(MoveCue.Landed, 0f, Jump: true), Stop(MoveCue.Landed)], Room: 20f),
        };
        // What a change of input does at each moment of a running jump: in the crouch, just after lift-off, at the top, past it.
        var moments = new (string Name, MoveCue Cue, float After)[]
        {
            ("c03", MoveCue.Start, 0.03f), ("c06", MoveCue.Start, 0.06f), ("l05", MoveCue.LiftOff, 0.05f), ("a00", MoveCue.Apex, 0f), ("a15", MoveCue.Apex, 0.15f),
        };
        foreach (var (name, cue, after) in moments)
        {
            tests.Add(new($"release-{name}", $"run, jump, let go of forward ({name})", [Go(), JumpAfter(1.5f), new(cue, after, Move: false)]));
            tests.Add(new($"side-{name}", $"run, jump, turn a quarter left ({name}), hold to the landing", [Go(), JumpAfter(1.5f), new(cue, after, Turn: 90f), Stop(MoveCue.Landed)]));
            tests.Add(new($"reverse-{name}", $"run, jump, turn back ({name}), hold to the landing", [Go(), JumpAfter(1.5f), new(cue, after, Turn: 180f), Stop(MoveCue.Landed)]));
            tests.Add(new($"late-{name}", $"a standing jump, forward pressed ({name}), held to the landing", [JumpAfter(0.3f), new(cue, after, Move: true), Stop(MoveCue.Landed)]));
        }
        // Standing starts: forward leading Jump by a few frames' time.
        foreach (var lead in new[] { 0f, 0.013f, 0.026f, 0.04f, 0.06f, 0.1f })
            tests.Add(new($"lead-{lead * 1000:0}", $"from standing, forward then Jump {lead * 1000:0} ms later, held to the landing",
                [new(MoveCue.Start, 0.3f, Move: true, Jump: lead == 0f), .. lead == 0f ? System.Array.Empty<MoveStep>() : [JumpAfter(lead)], Stop(MoveCue.Landed)]));
        return tests.ToArray();
    }
}
