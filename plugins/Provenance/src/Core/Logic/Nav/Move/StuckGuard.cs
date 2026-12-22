using System;
using System.Collections.Generic;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>What the stuck guard makes of the last frames.</summary>
public enum StuckVerdict : byte
{
    Fine,
    /// <summary>No headway: step aside and find the way again (once a snag, a few times a trip).</summary>
    StepAside,
    /// <summary>Give up; <see cref="StuckGuard.Cause"/> says why.</summary>
    Fail,
}

/// <summary>Why the guard gave up.</summary>
public enum StuckCause : byte
{
    None,
    /// <summary>No headway, even after a step aside and a new path.</summary>
    NoHeadway,
    /// <summary>No headway where the map says one walks straight on: something it counts as open is shut (a gate, a door).</summary>
    BlockedWhereOpen,
    /// <summary>The character goes fast somewhere other than it is steered: another plugin (or something else) moves it too.</summary>
    SteeredElsewhere,
}

/// <param name="Window">No headway this long counts as stuck.</param>
/// <param name="Headway">Headway is the way left shrinking by at least this many yalms.</param>
/// <param name="ElsewhereSpeed">Moving at least this fast (yalms a second)...</param>
/// <param name="ElsewhereAngle">...this far off the heading steered (radians)...</param>
/// <param name="ElsewhereFor">...this long is something else steering.</param>
public readonly record struct StuckLimits(TimeSpan Window, float Headway, float ElsewhereSpeed, float ElsewhereAngle, TimeSpan ElsewhereFor)
{
    private const float Deg = MathF.PI / 180f;

    public static StuckLimits OnFoot => new(TimeSpan.FromSeconds(3.5), 1f, 2.5f, 75 * Deg, TimeSpan.FromSeconds(1.5));

    /// <summary>In the air: turns are wider and slower, so more time before judging.</summary>
    public static StuckLimits Flying => new(TimeSpan.FromSeconds(4.5), 1.5f, 4f, 75 * Deg, TimeSpan.FromSeconds(2.5));
}

/// <summary>
/// Watches a trip's headway: the way left along the path must shrink. No headway for <see cref="StuckLimits.Window"/>
/// means one short recovery (a step aside and a new path), and no headway again means giving up, with the cause:
/// where the map says the way straight on is open, it is named a closed gate or door (the map counts gates as open).
/// A snag well further on (<see cref="HeadwayForAnother"/>) is another one and gets its own recovery, at most
/// <see cref="MostRecoveries"/> in all. Being pushed towards an edge shows at once, and the first <see cref="MostPushes"/> are free of that count.
/// Independently, the character moving fast in a direction well off the one it is steered along for a while means
/// something else is steering it at the same time (another plugin): that stops the trip at once. Steps that don't move
/// along the path (mounting, taking off, landing) are held: they have bounds of their own.
/// </summary>
public sealed class StuckGuard
{
    /// <summary>The speed and direction actually moved are taken over this much time.</summary>
    private const double SpeedSpan = 0.4;
    /// <summary>This much headway (yalms) since the last recovery earns another one.</summary>
    private const float HeadwayForAnother = 30f;
    /// <summary>A trip never has more recoveries than this: each new path adds to its time limit, so long ways back to the same blocked place must end.</summary>
    private const int MostRecoveries = 3;
    /// <summary>
    /// So many steps away from an edge are made before they count as recoveries: a push costs a moment, not the whole window, and on a cliff
    /// path the next thing on the way is often nearer than <see cref="HeadwayForAnother"/>.
    /// </summary>
    private const int MostPushes = 2;
    private readonly StuckLimits limits;
    private readonly Queue<(double At, Vector3 Pos)> recent = new();
    private double headwaySince = double.NaN;
    private float best = float.MaxValue;
    /// <summary>The headway made since the last recovery. A pause or a new path (<see cref="Hold"/>) keeps it.</summary>
    private float gained;
    private double elsewhereSince = double.NaN;

    public StuckGuard(StuckLimits limits) => this.limits = limits;

    public StuckCause Cause { get; private set; }

    private int pushes;

    /// <summary>How many recoveries this trip has had.</summary>
    public int Recoveries { get; private set; }

    /// <summary>A step that doesn't move along the path: not judged, and the clocks start again after it.</summary>
    public void Hold(double now)
    {
        headwaySince = now;
        best = float.MaxValue;
        elsewhereSince = double.NaN;
        recent.Clear();
    }

    /// <summary>The step aside and the new path are done: judged afresh from here.</summary>
    public void Recovered(double now) => Hold(now);

    /// <param name="remaining">The way left along the path.</param>
    /// <param name="heading">The heading the character is steered along; null while it isn't (a pause).</param>
    /// <param name="openAhead">The map says the way straight on (a few yalms) can be walked.</param>
    public StuckVerdict Check(double now, float remaining, Vector3 position, float? heading, bool openAhead)
    {
        if (double.IsNaN(headwaySince)) headwaySince = now;
        if (SteeredElsewhere(now, position, heading))
        {
            Cause = StuckCause.SteeredElsewhere;
            return StuckVerdict.Fail;
        }

        if (best == float.MaxValue || remaining <= best - limits.Headway)
        {
            if (best != float.MaxValue) gained += best - remaining;
            best = remaining;
            headwaySince = now;
            return StuckVerdict.Fine;
        }
        return now - headwaySince < limits.Window.TotalSeconds ? StuckVerdict.Fine : Blocked(now, openAhead);
    }

    /// <summary>Something pushes the character towards an edge: a step away from it while one is left, else judged like a blocked way.</summary>
    public StuckVerdict Pushed(double now, bool openAhead)
    {
        if (pushes >= MostPushes) return Blocked(now, openAhead);
        pushes++;
        Hold(now);
        return StuckVerdict.StepAside;
    }

    /// <summary>No way on from here, known without waiting for the window to run out: a recovery while one is left, else giving up.</summary>
    public StuckVerdict Blocked(double now, bool openAhead)
    {
        if (Recoveries == 0 || Recoveries < MostRecoveries && gained >= HeadwayForAnother)
        {
            Recoveries++;
            gained = 0;
            Hold(now);
            return StuckVerdict.StepAside;
        }
        Cause = openAhead ? StuckCause.BlockedWhereOpen : StuckCause.NoHeadway;
        return StuckVerdict.Fail;
    }

    private bool SteeredElsewhere(double now, Vector3 position, float? heading)
    {
        recent.Enqueue((now, position));
        while (recent.Count > 1 && now - recent.Peek().At > SpeedSpan) recent.Dequeue();
        var (then, from) = recent.Peek();
        var span = now - then;
        var moved = new Vector2(position.X - from.X, position.Z - from.Z);
        var wrong = heading is { } h && span >= SpeedSpan * 0.5 && moved.Length() / span >= limits.ElsewhereSpeed
                    && MathF.Abs(Heading.Wrap(MathF.Atan2(moved.X, moved.Y) - h)) > limits.ElsewhereAngle;
        if (!wrong)
        {
            elsewhereSince = double.NaN;
            return false;
        }
        if (double.IsNaN(elsewhereSince)) elsewhereSince = now;
        return now - elsewhereSince >= limits.ElsewhereFor.TotalSeconds;
    }
}
