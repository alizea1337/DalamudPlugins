using System;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>How the character moves on a stretch the speed book measures. The names are the saved file's keys (in camel case): never rename one.</summary>
public enum SpeedKind : byte
{
    /// <summary>Riding on the ground.</summary>
    Ride,
    /// <summary>Flying.</summary>
    Fly,
    /// <summary>
    /// Riding on the ground with Jog's status on. Kept apart from <see cref="Ride"/>: whether Jog lasts onto the mount and speeds it isn't
    /// known (no session measures it), so the debug log shows both and the book uses this only where no ride without Jog is measured.
    /// </summary>
    RideJogging,
    /// <summary>Jogging on foot, after Sprint has expired.</summary>
    Jog,
}

/// <summary>One steady stretch: how fast the character went along it, and for how long.</summary>
public readonly record struct SpeedSample(SpeedKind Kind, float Speed, float Seconds);

/// <summary>
/// Finds the steady stretches of a ride or a flight, frame by frame, for the speed book (<see cref="SpeedBook"/>): at least
/// <see cref="Shortest"/> seconds going straight on (<see cref="Straightest"/>), neither speeding up nor slowing down
/// (<see cref="Steady"/>), on no steeper slope than <see cref="RideSlope"/> or <see cref="FlySlope"/>, with no frame gap over
/// <see cref="Trip.FrameGap"/>. The stretch is judged in pieces of <see cref="Piece"/> seconds: a piece that turns, changes
/// speed, climbs too steeply or barely moves ends the stretch (handed back as a sample if it was long enough) and the next
/// starts after it, the change having begun somewhere inside it; a stretch is handed back at <see cref="Longest"/>, so a long straight road gives several samples for the
/// ride's median. The caller says each frame whether the character is riding or flying where it may be measured (null: held,
/// turning a ridden corner, standing, swimming or diving, another phase): such a frame ends the stretch too. Starting values all,
/// chosen so that a frame's jitter (a few milliseconds at 60 frames a second) stays well inside them.
/// </summary>
public sealed class SpeedWatch
{
    /// <summary>A stretch shorter than this gives no sample; one this long is handed back and the next starts.</summary>
    public const double Shortest = 2, Longest = 4;
    /// <summary>The stretch is judged in pieces this long.</summary>
    public const double Piece = 0.5;
    /// <summary>A piece faster or slower than the stretch so far by more than this share is a change of speed.</summary>
    public const float Steady = 0.05f;
    /// <summary>A piece heading more than this off the stretch's first piece (radians) is a turn; gentle bows stay inside it.</summary>
    public const float Straightest = 10f * MathF.PI / 180f;
    /// <summary>A piece whose way is longer than its straight line by more than this share turned within it.</summary>
    private const float Wander = 0.01f;
    /// <summary>
    /// A frame's step heading more than this off the piece's first step (radians) turned within the piece: the steering's own
    /// wander (1.5 degrees either side) stays inside it, the end of a turn doesn't.
    /// </summary>
    private const float StepTurn = 4f * MathF.PI / 180f;
    /// <summary>The steepest slope measured on (radians): riding up a hill, and a flight's climb or descent.</summary>
    public const float RideSlope = 10f * MathF.PI / 180f, FlySlope = 15f * MathF.PI / 180f;
    /// <summary>A piece slower than this (yalms a second) isn't riding or flying at all.</summary>
    private const float Slowest = 2f;

    private SpeedKind kind;
    private bool watching;
    private double lastAt;
    private Vector3 last;
    // The piece under way: where and when it started, the way covered since.
    private double pieceFrom;
    private Vector3 pieceStart;
    private float pieceWay;
    private Vector3? pieceStep;
    private bool pieceTurned;
    // The stretch: its pieces so far (none: no seconds), and its first piece's heading.
    private double stretchSeconds;
    private float stretchWay;
    private Vector3 stretchHeading;

    /// <summary>One frame: where the character is, and how it moves where it may be measured (null: not now). A finished steady stretch, or null.</summary>
    public SpeedSample? Frame(double now, Vector3 at, SpeedKind? moving)
    {
        if (moving is not { } k || !watching || k != kind || !(now > lastAt) || now - lastAt > Trip.FrameGap)
        {
            var finished = Close();
            watching = moving.HasValue;
            if (moving is { } start)
            {
                kind = start;
                StartPiece(now, at);
            }
            lastAt = now;
            last = at;
            return finished;
        }
        var step = at - last;
        pieceWay += step.Length();
        if (kind != SpeedKind.Fly) step.Y = 0;
        if (step.LengthSquared() > 1e-6f)
        {
            step = Vector3.Normalize(step);
            if (pieceStep is not { } first) pieceStep = step;
            else if (MathF.Acos(Math.Clamp(Vector3.Dot(step, first), -1f, 1f)) > StepTurn) pieceTurned = true;
        }
        lastAt = now;
        last = at;
        if (now - pieceFrom < Piece) return null;
        var sample = Judge(now, at);
        StartPiece(now, at);
        return sample;
    }

    /// <summary>A piece is complete: added to the stretch, or the end of it.</summary>
    private SpeedSample? Judge(double now, Vector3 at)
    {
        var seconds = now - pieceFrom;
        var line = at - pieceStart;
        var straight = line.Length();
        var speed = pieceWay / (float)seconds;
        var across = new Vector2(line.X, line.Z).Length();
        var heading = kind == SpeedKind.Fly ? line : new Vector3(line.X, 0, line.Z);
        var usable = speed >= Slowest && straight > 0 && !pieceTurned && pieceWay <= straight * (1 + Wander)
                     && MathF.Atan2(MathF.Abs(line.Y), across) <= (kind == SpeedKind.Fly ? FlySlope : RideSlope);
        if (!usable) return Close();
        heading = Vector3.Normalize(heading);
        if (stretchSeconds > 0)
        {
            var mean = stretchWay / (float)stretchSeconds;
            var turned = MathF.Acos(Math.Clamp(Vector3.Dot(heading, stretchHeading), -1f, 1f));
            // The change began somewhere in this piece: it can't start the next stretch either.
            if (MathF.Abs(speed - mean) > Steady * mean || turned > Straightest) return Close();
        }
        else stretchHeading = heading;
        stretchSeconds += seconds;
        stretchWay += pieceWay;
        return stretchSeconds >= Longest ? Close() : null;
    }

    /// <summary>Ends the stretch: its sample when it was long enough.</summary>
    private SpeedSample? Close()
    {
        var sample = stretchSeconds >= Shortest ? new SpeedSample(kind, stretchWay / (float)stretchSeconds, (float)stretchSeconds) : (SpeedSample?)null;
        stretchSeconds = 0;
        stretchWay = 0;
        return sample;
    }

    private void StartPiece(double now, Vector3 at)
    {
        pieceFrom = now;
        pieceStart = at;
        pieceWay = 0;
        pieceStep = null;
        pieceTurned = false;
    }
}
