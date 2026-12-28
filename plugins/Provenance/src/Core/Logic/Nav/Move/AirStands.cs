using System.Globalization;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// How long a trip stood still in flight (in the air or under water), told by where the mount really was and not by what it was ordered to do: a mount held to turn
/// and one that is ordered on but doesn't move both hover. Landing isn't counted (coming down and over its spot is a step of its own),
/// nor is a frame held by a talk or a gap between frames.
/// </summary>
internal sealed class AirStands
{
    /// <summary>Slower than this (yalms a second, climbing included) is standing: a lift does 9, a mount setting off passes it in its first frames.</summary>
    private const float Moving = 1.5f;
    /// <summary>Less than this in all isn't worth saying (seconds): the first frames of every run-up are as slow as standing.</summary>
    private const double Negligible = 0.15;

    private double? lastAt;
    private Vector3 last;
    private double run;

    /// <summary>All of it, and the longest single stand, in seconds.</summary>
    public double Seconds { get; private set; }
    public double Longest { get; private set; }

    /// <summary>One frame: where the mount is, and whether it is in the air on its way.</summary>
    public void Frame(double now, Vector3 at, bool flying)
    {
        if (flying && lastAt is { } before && now > before && now - before <= Trip.FrameGap)
        {
            var time = now - before;
            if (Vector3.Distance(at, last) < Moving * time)
            {
                Seconds += time;
                run += time;
                if (run > Longest) Longest = run;
            }
            else run = 0;
        }
        else run = 0;
        lastAt = flying ? now : null;
        last = at;
    }

    /// <summary>Between two frames the trip was held: what comes after is another stand.</summary>
    public void Held() => lastAt = null;

    /// <summary>The end of a trip's times line in the debug log; empty when it never stood.</summary>
    public string Text => Seconds < Negligible ? ""
        : string.Create(CultureInfo.InvariantCulture, $"; stood in flight {Seconds:0.0} s, longest {Longest:0.0} s");
}
