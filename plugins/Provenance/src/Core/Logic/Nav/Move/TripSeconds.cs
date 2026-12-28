using System;
using System.Collections.Generic;
using System.Globalization;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>What a trip spends its time on: the kinds a plan is estimated in, and what only the real time has.</summary>
public enum TripTimeKind : byte
{
    /// <summary>On foot along the ground.</summary>
    Walk,
    /// <summary>On the mount along the ground.</summary>
    Ride,
    Mount,
    TakeOff,
    /// <summary>Flying (or diving) along a flown leg.</summary>
    Fly,
    Land,
    /// <summary>A jump, a drop or a plot's gate.</summary>
    Crossing,
    /// <summary>A lift, a shard, a ferry … from the first word with its holder to standing at the far end.</summary>
    Link,
    /// <summary>Working out the first way (real time only).</summary>
    Planning,
    /// <summary>A step aside when stuck, and working the way out again (real time only).</summary>
    Replanning,
    /// <summary>Held by a talk or a wait (a cast that isn't the mount's own): the character couldn't move (real time only).</summary>
    Held,
}

/// <summary>How a trip ended, for the debug log.</summary>
public enum TripEnd : byte
{
    Arrived,
    /// <summary>It failed by itself (stuck, a step that didn't work, out of time).</summary>
    Failed,
    /// <summary>Stopped from outside: asked to stop, the player moved, a zone change, a refusal.</summary>
    Stopped,
    /// <summary>A new trip took its place.</summary>
    Replaced,
}

/// <summary>Seconds per kind of time: a plan's estimate, or a trip's real time as it goes.</summary>
public sealed class TripSeconds
{
    private static readonly TripTimeKind[] Kinds = Enum.GetValues<TripTimeKind>();
    private readonly double[] seconds = new double[Kinds.Length];

    public double this[TripTimeKind kind] => seconds[(int)kind];

    /// <summary>All of it.</summary>
    public double Total
    {
        get
        {
            var sum = 0.0;
            foreach (var s in seconds) sum += s;
            return sum;
        }
    }

    internal void Add(TripTimeKind kind, double more)
    {
        if (more > 0) seconds[(int)kind] += more;
    }

    internal TripSeconds Copy()
    {
        var copy = new TripSeconds();
        seconds.CopyTo(copy.seconds, 0);
        return copy;
    }

    /// <summary>A kind with less than this on both sides is left out of the line.</summary>
    private const double Negligible = 0.05;

    /// <summary>
    /// One line for the debug log: each kind's estimate beside its real time (kinds with next to nothing on both sides
    /// left out, "-" for a kind the plan doesn't estimate), the totals (the real one without the first planning and the
    /// held frames, which no estimate has), the planning, how many ways the trip was given, how long it stood in flight
    /// (<see cref="AirStands.Text"/>) and how it ended. The values of the time model are checked against these.
    /// </summary>
    public static string Line(TripSeconds? estimated, TripSeconds real, int ways, TripEnd? ended = null, string stood = "")
    {
        var how = ended switch
        {
            TripEnd.Arrived => "; arrived",
            TripEnd.Failed => "; failed",
            TripEnd.Stopped => "; stopped",
            TripEnd.Replaced => "; replaced by a new trip",
            _ => "",
        };
        if (ways == 0) return $"times: no way was planned; planning {S(real[TripTimeKind.Planning])}{how}";
        var parts = new List<string>();
        foreach (var kind in Kinds)
        {
            if (kind == TripTimeKind.Planning) continue;
            var guess = estimated?[kind] ?? 0;
            if (guess < Negligible && real[kind] < Negligible) continue;
            var unestimated = kind is TripTimeKind.Replanning or TripTimeKind.Held || estimated == null;
            parts.Add($"{Name(kind)} {(unestimated ? "-" : S(guess))}/{S(real[kind])}");
        }
        parts.Add($"total {(estimated == null ? "-" : S(estimated.Total))}/{S(real.Total - real[TripTimeKind.Planning] - real[TripTimeKind.Held])}");
        return $"times, estimated/real seconds: {string.Join(", ", parts)}; planning {S(real[TripTimeKind.Planning])}; {ways} {(ways == 1 ? "way" : "ways")}{stood}{how}";
    }

    private static string S(double seconds) => seconds.ToString("0.0", CultureInfo.InvariantCulture);

    private static string Name(TripTimeKind kind) => kind switch
    {
        TripTimeKind.TakeOff => "take-off",
        TripTimeKind.Replanning => "re-planning",
        _ => kind.ToString().ToLowerInvariant(),
    };
}
