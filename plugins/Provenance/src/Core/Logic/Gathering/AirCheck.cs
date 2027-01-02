using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Timing;

namespace Provenance.Core.Logic.Gathering;

/// <summary>A timed visit can land before the node appears. Only a settled absence in range counts.</summary>
internal sealed class TimedLanding(Vector3 spot, DateTime started)
{
    private readonly AirCheck check = new([spot]);
    private DateTime? since;
    private DateTime last;
    private uint load;

    public TimeSpan LandedFor(DateTime now) => now - started;

    /// <summary>
    /// Whether other work may take over while no node is in sight. Before the opening that misses nothing. After it the node can still be
    /// due to show, or stand at a spot of this round not looked at yet. A group that opens once (unspoiled, legendary) isn't left then:
    /// its visit ends by itself two seconds later, at the last spot, and leaving sooner would lose that result and cost another trip.
    /// </summary>
    /// <param name="windowAge">As for <see cref="AirCheck.Observe"/>: zero while closed, null without a window.</param>
    /// <param name="landedFor">Null while the visit still waits to look.</param>
    public static bool MayLeave(TimeSpan? windowAge, TimeSpan? landedFor, bool otherSpotsLeft, bool opensOnce)
        => windowAge == TimeSpan.Zero
            || !opensOnce && !otherSpotsLeft && landedFor >= AirCheck.Settle && !(windowAge < AirCheck.SpawnGrace);

    public SpotArrival Observe(DateTime now, uint sequence, Vector3 position, bool ready, bool visible, TimeSpan? windowAge)
    {
        if (ready && visible) return SpotArrival.Approach;
        if (!ready || sequence != load || now - last > TimeSpan.FromSeconds(1)) since = null;
        load = sequence;
        last = now;
        if (ready) since ??= now;
        if (check.Observe(position, false, now - since, windowAge) == AirVerdict.Empty) return SpotArrival.Empty;
        return now - started >= TimeSpan.FromSeconds(45) ? SpotArrival.Unreachable : SpotArrival.WaitForNode;
    }
}

/// <summary>What the object table says about a node from where the character is.</summary>
internal enum AirVerdict
{
    /// <summary>Nothing to conclude (too far, still loading, window not settled, other positions uncovered).</summary>
    Unknown,
    /// <summary>A node of the group is in the table (targetable or not): arrive and gather as usual.</summary>
    Present,
    /// <summary>No node while the character was in range of every position: the spot is empty, no landing needed.</summary>
    Empty,
}

/// <summary>
/// Calls a spawn spot empty from the air: the game keeps only objects near the player, so a node's absence counts only
/// while the character is within <see cref="Range"/> of the spot. One instance per visit of a spot; it remembers which of
/// the spot's positions the character has been in range of with the node absent.
/// </summary>
internal sealed class AirCheck(IReadOnlyList<Vector3> positions)
{
    /// <summary>
    /// Horizontal yalms within which an absent node means an empty spot. A starting value, not measured: the debug log's
    /// "air range" lines (nearest gathering object when landing) are for tuning it. Keep it conservative.
    /// </summary>
    public const float Range = 40f;

    /// <summary>The object table must have been usable this long (since the last loading screen) before absence counts.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

    /// <summary>
    /// A timed node may show in the table only some Eorzean minutes after its window opens (the other bot waits 5 with several
    /// search points and 10 with one); the larger value, never earlier.
    /// </summary>
    public static readonly TimeSpan SpawnGrace = TimeSpan.FromSeconds(10 * Eorzea.RealSecondsPerHour / 60);

    /// <summary>
    /// The absence must hold this long, frame after frame in range with the table settled, before the spot is called empty: objects
    /// stream in over some seconds after a teleport, and one frame without the node proves little. Any unknown frame starts it over.
    /// </summary>
    public static readonly TimeSpan Dwell = TimeSpan.FromSeconds(2);

    private readonly bool[] covered = new bool[positions.Count];
    private TimeSpan? absentSince;

    /// <summary>The character is within <see cref="Range"/> of one of the positions (covered or not): the table is worth looking at.</summary>
    public bool InRange(Vector3 me)
    {
        for (var i = 0; i < positions.Count; i++)
            if (Across(me, positions[i]) <= Range) return true;
        return false;
    }

    /// <param name="nodeSeen">Any object of the node's group is in the table, targetable or not.</param>
    /// <param name="settledFor">How long the table has been usable (also the clock of <see cref="Dwell"/>); null while loading, between areas, in a cutscene, dead or in another zone.</param>
    /// <param name="windowAge">Timed nodes: how long the window has been open (zero while closed); null for nodes without a window.</param>
    public AirVerdict Observe(Vector3 me, bool nodeSeen, TimeSpan? settledFor, TimeSpan? windowAge)
    {
        if (nodeSeen) { absentSince = null; return AirVerdict.Present; }
        if (settledFor is not { } settled || settled < Settle || windowAge is { } age && age < SpawnGrace) { absentSince = null; return AirVerdict.Unknown; }
        var all = true;
        var near = false;
        for (var i = 0; i < covered.Length; i++)
        {
            if (Across(me, positions[i]) <= Range) covered[i] = near = true;
            all &= covered[i];
        }
        if (!near) { absentSince = null; return AirVerdict.Unknown; }
        if (absentSince is not { } since || settled < since) absentSince = since = settled;
        return all && settled - since >= Dwell ? AirVerdict.Empty : AirVerdict.Unknown;
    }

    /// <summary>How long the node's window has been open: zero while closed, null when it has no window to wait for.</summary>
    public static TimeSpan? WindowAge(uint mask, DateTimeOffset now)
    {
        if ((mask & Eorzea.AllHours) == Eorzea.AllHours || (mask & Eorzea.AllHours) == 0) return null;
        var hour = Eorzea.Hour(now);
        var whole = (int)hour;
        if (!Eorzea.IsUp(mask, now)) return TimeSpan.Zero;
        var back = 0;
        while (back < 23 && (mask & (1u << ((whole - back - 1 + 48) % 24))) != 0) back++;
        return TimeSpan.FromSeconds((hour - (whole - back)) * Eorzea.RealSecondsPerHour);
    }

    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
}

/// <summary>Lets a debug line through at most once per interval.</summary>
internal sealed class SampleLimit(TimeSpan every)
{
    private DateTime last = DateTime.MinValue;

    public bool Allow(DateTime now)
    {
        if (last != DateTime.MinValue && now - last < every) return false;
        last = now;
        return true;
    }
}
