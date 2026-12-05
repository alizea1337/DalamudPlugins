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

    /// <summary>
    /// One line for the debug log: each kind's estimate beside its real time (kinds with neither left out, "-" for a
    /// kind the plan didn't estimate), the totals (the real one without the first planning, which no estimate has), the
    /// planning and how many ways the trip was given. The fixed values of the time model are corrected from these.
    /// </summary>
    public static string Line(TripSeconds? estimated, TripSeconds real, int ways)
    {
        if (ways == 0) return $"times: no way was planned; planning {S(real[TripTimeKind.Planning])}";
        var parts = new List<string>();
        foreach (var kind in Kinds)
        {
            if (kind == TripTimeKind.Planning) continue;
            var guess = estimated?[kind] ?? 0;
            if (guess <= 0 && real[kind] <= 0) continue;
            parts.Add($"{Name(kind)} {(kind == TripTimeKind.Replanning || estimated == null ? "-" : S(guess))}/{S(real[kind])}");
        }
        parts.Add($"total {(estimated == null ? "-" : S(estimated.Total))}/{S(real.Total - real[TripTimeKind.Planning])}");
        return $"times, estimated/real seconds: {string.Join(", ", parts)}; planning {S(real[TripTimeKind.Planning])}; {ways} {(ways == 1 ? "way" : "ways")}";
    }

    private static string S(double seconds) => seconds.ToString("0.0", CultureInfo.InvariantCulture);

    private static string Name(TripTimeKind kind) => kind switch
    {
        TripTimeKind.TakeOff => "take-off",
        TripTimeKind.Replanning => "re-planning",
        _ => kind.ToString().ToLowerInvariant(),
    };
}
