using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>A zone's riding, flying and on-foot Jog speeds for one character (null: not known).</summary>
public readonly record struct ZoneSpeeds(float? Ride, float? Fly, float? Jog = null);

/// <summary>What a ride's median did to the speed kept.</summary>
public enum SpeedVerdict : byte
{
    /// <summary>It agreed with the speed kept and was blended in.</summary>
    Blended,
    /// <summary>It disagreed: blended in as one ride, and kept aside; a second ride agreeing with it takes over.</summary>
    Aside,
    /// <summary>
    /// It agreed with the ride kept aside before it, and the two lie at least <see cref="SpeedBook.ChangedFrom"/> from the speed kept
    /// before them (or nothing was measured before them): the speed changed (a riding map bought), and is theirs now.
    /// </summary>
    Changed,
    /// <summary>Just outside the band: it says the speed is at the edge, but isn't blended in.</summary>
    Clamped,
    /// <summary>Outside the band: left out.</summary>
    Dropped,
}

/// <summary>
/// The speed book: each character's real riding and flying speed per zone, measured on its trips (<see cref="SpeedWatch"/>) and
/// kept on the PC, keyed by the character's content id (never a name) and the territory. A trip's samples of a kind are taken
/// together: their median is the ride's speed, and the samples agreeing with it (within <see cref="Agree"/>) are its weight, at
/// most <see cref="RideWeighsAtMost"/>. The ride is blended into the speed kept by the measured values' rules
/// (<see cref="MoveMeasures"/>): outside the band it is dropped, just outside it (<see cref="MoveMeasures.EdgeMargin"/>) never
/// blended, and before the first ride the assumed speed counts as <see cref="MoveMeasures.ExpectedWeighs"/> samples, so one
/// odd ride moves the speed a third of the way at most. A ride that disagrees with the speed kept is also kept aside: when the
/// next ride agrees with it and the two lie at least <see cref="ChangedFrom"/> from the speed kept before them (a riding map
/// bought), or nothing was measured before them (a zone's first rides: the assumed speed is only a guess), the speed has changed
/// and is taken from the two at once, so a new speed is in use within a ride or two. A smaller step from a measured speed is
/// blended like any ride: nothing real moves a riding speed by 5 to 15 %. Before a zone is measured the time model keeps its
/// assumed speeds (12 and 20 yalms a second) or the estimate it is handed (<see cref="Apply"/>). Thread-safe: trips record on
/// the framework thread, plans read there, and the file is written from a worker.
/// </summary>
public sealed partial class SpeedBook
{
    /// <summary>Two speeds agree within this share of the speed kept (a riding map's step is a third; a frame's jitter well under 1 %).</summary>
    public const float Agree = 0.05f;
    /// <summary>A ride weighs at most this many samples, however long it was: one ride never outweighs the speed kept.</summary>
    public const float RideWeighsAtMost = 2f;
    /// <summary>The speed kept weighs at most this many samples, so a ride always moves it a little.</summary>
    public const float MostWeight = 8f;
    /// <summary>
    /// Two agreeing rides replace the speed kept only this far from it (a riding map's step is a third, the plain mount's 9 against the
    /// assumed 12 a quarter); a smaller gap is blended in.
    /// </summary>
    public const float ChangedFrom = 0.15f;

    private readonly object gate = new();
    private readonly Dictionary<(ulong Character, uint Zone, SpeedKind Kind), Entry> entries = new();
    private long revision;
    private long savedRevision;

    /// <summary>
    /// One speed kept: its value, the rides blended in, its weight, and a ride kept aside (NaN: none) with the measured value before it
    /// (NaN: the ride kept aside was the first).
    /// </summary>
    private sealed class Entry
    {
        public float Value;
        public int Rides;
        public float Weight;
        public float Pending = float.NaN;
        public float PendingWeight;
        public float PendingFrom = float.NaN;
    }

    /// <summary>The speed assumed before a zone is measured: the time model's starting values.</summary>
    public static float Assumed(SpeedKind kind) => kind switch
    {
        SpeedKind.Jog => TripTimeModel.StartingJogSpeed,
        SpeedKind.Fly => TripTimeModel.StartingFlySpeed,
        _ => TripTimeModel.StartingRideSpeed,
    };

    /// <summary>
    /// The band a speed stays in, in yalms a second: riding from below the plain mount's 9 to above the upgraded 12, flying round
    /// the logs' 19 to 21; wide enough for any mount, narrow enough that a walk on the mount or a ride on a moving platform is left out.
    /// </summary>
    public static (float Low, float High) Band(SpeedKind kind) => kind switch
    {
        SpeedKind.Jog => (5f, 10f),
        SpeedKind.Fly => (10f, 32f),
        _ => (6f, 20f),
    };

    /// <summary>The speeds measured for this character in this zone (null where none has been).</summary>
    /// <remarks>The riding speed is the one measured without Jog where there is one, else the one with Jog (<see cref="SpeedKind.RideJogging"/>).</remarks>
    public ZoneSpeeds Measured(ulong character, uint zone)
    {
        lock (gate) return new ZoneSpeeds(RideValue(character, zone), Value(character, zone, SpeedKind.Fly), Value(character, zone, SpeedKind.Jog));
    }

    private float? RideValue(ulong character, uint zone) => Value(character, zone, SpeedKind.Ride) ?? Value(character, zone, SpeedKind.RideJogging);

    private float? Value(ulong character, uint zone, SpeedKind kind)
        => entries.TryGetValue((character, zone, kind), out var e) && e.Rides > 0 ? e.Value : null;

    /// <summary>The zones this character has a measured speed in, with those speeds (for an estimate of a zone not measured yet).</summary>
    public IReadOnlyList<(uint Zone, ZoneSpeeds Speeds)> Zones(ulong character)
    {
        lock (gate)
            return entries.Where(e => e.Key.Character == character && e.Value.Rides > 0).Select(e => e.Key.Zone).Distinct().OrderBy(z => z)
                .Select(z => (z, new ZoneSpeeds(RideValue(character, z), Value(character, z, SpeedKind.Fly), Value(character, z, SpeedKind.Jog)))).ToList();
    }

    /// <summary>
    /// The time model with this character's speeds in this zone: the measured ones; where none is, <paramref name="unmeasured"/>'s
    /// (an estimate from what the game shows, once there is one), else the model's own (the assumed 12 and 20).
    /// </summary>
    public TripTimeModel Apply(TripTimeModel times, ulong character, uint zone, ZoneSpeeds unmeasured = default)
    {
        var measured = character == 0 ? default : Measured(character, zone);
        return times with
        {
            RideSpeed = measured.Ride ?? unmeasured.Ride ?? times.RideSpeed,
            JogSpeed = measured.Jog ?? unmeasured.Jog ?? times.JogSpeed,
            FlySpeed = measured.Fly ?? unmeasured.Fly ?? times.FlySpeed,
        };
    }

    /// <summary>
    /// A trip's speed samples: per kind, the median blended in for this character and zone. Says, for the debug log, every sample
    /// and what the ride did ("no speed samples" when there were none). Nothing is kept without a character (logged out).
    /// </summary>
    public string Record(ulong character, uint zone, IReadOnlyList<SpeedSample> samples)
    {
        if (samples.Count == 0) return "no speed samples";
        var parts = new List<string>();
        foreach (var kind in Kinds)
        {
            var mine = samples.Where(s => s.Kind == kind).ToList();
            if (mine.Count == 0) continue;
            var median = Median(mine.Select(s => s.Speed));
            var agreeing = mine.Count(s => MathF.Abs(s.Speed - median) <= Agree * median);
            var listed = string.Join(", ", mine.Select(s => $"{N(s.Speed)} y/s over {s.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s"
                + (MathF.Abs(s.Speed - median) <= Agree * median ? "" : ", off the median")));
            var head = $"{Name(kind)} {listed}: median {N(median)} y/s of {mine.Count} ({agreeing} agreeing)";
            if (character == 0)
            {
                parts.Add(head + ", not kept (no character known)");
                continue;
            }
            if (agreeing == 0)
            {
                parts.Add(head + ", no agreeing samples, not kept");
                continue;
            }
            var verdict = Add(character, zone, kind, median, MathF.Min(agreeing, RideWeighsAtMost));
            var now = Value(character, zone, kind) is { } v ? $"{N(v)} y/s" : "not measured";
            var (low, high) = Band(kind);
            parts.Add(head + verdict switch
            {
                SpeedVerdict.Dropped => $", dropped (outside {N(low)} to {N(high)})",
                SpeedVerdict.Clamped => $", at the band's edge, not blended (still {now})",
                SpeedVerdict.Aside => $", now {now}; kept aside, a second ride like it takes over",
                SpeedVerdict.Changed => $", agrees with the ride kept aside: changed, now {now}",
                _ => $", now {now}",
            });
        }
        return string.Join("; ", parts);
    }

    /// <summary>One ride's speed of a kind, with its weight in samples, into the speed kept.</summary>
    public SpeedVerdict Add(ulong character, uint zone, SpeedKind kind, float speed, float weight)
    {
        var (low, high) = Band(kind);
        if (!float.IsFinite(speed) || !(weight > 0) || speed < low * (1 - MoveMeasures.EdgeMargin) || speed > high * (1 + MoveMeasures.EdgeMargin))
            return SpeedVerdict.Dropped;
        if (speed < low || speed > high) return SpeedVerdict.Clamped;
        lock (gate)
        {
            if (!entries.TryGetValue((character, zone, kind), out var e))
                entries[(character, zone, kind)] = e = new Entry { Value = Assumed(kind), Weight = MoveMeasures.ExpectedWeighs };
            SpeedVerdict verdict;
            if (MathF.Abs(speed - e.Value) <= Agree * e.Value)
            {
                Blend(e, speed, weight);
                e.Pending = e.PendingFrom = float.NaN;
                verdict = SpeedVerdict.Blended;
            }
            else if (MathF.Abs(speed - e.Pending) <= Agree * e.Pending
                     && (e.Pending * e.PendingWeight + speed * weight) / (e.PendingWeight + weight) is var both
                     && (float.IsNaN(e.PendingFrom) || MathF.Abs(both - e.PendingFrom) >= ChangedFrom * e.PendingFrom))
            {
                e.Value = Math.Clamp(both, low, high);
                e.Weight = MathF.Min(e.PendingWeight + weight, MostWeight);
                e.Pending = e.PendingFrom = float.NaN;
                verdict = SpeedVerdict.Changed;
            }
            else
            {
                var before = e.Rides == 0 ? float.NaN : e.Value;
                Blend(e, speed, weight);
                (e.Pending, e.PendingWeight, e.PendingFrom) = (speed, weight, before);
                verdict = SpeedVerdict.Aside;
            }
            if (e.Rides < int.MaxValue) e.Rides++;
            revision++;
            return verdict;
        }

        void Blend(Entry e, float value, float w)
        {
            e.Value = Math.Clamp(e.Value + w / (e.Weight + w) * (value - e.Value), low, high);
            e.Weight = MathF.Min(e.Weight + w, MostWeight);
        }
    }

    /// <summary>For the debug log and the bug report: this character's speeds in this zone, or that none is measured.</summary>
    public string Line(ulong character, uint zone)
    {
        lock (gate)
        {
            var parts = new List<string>();
            foreach (var kind in Kinds)
            {
                var measured = entries.TryGetValue((character, zone, kind), out var e) && e.Rides > 0;
                // Rides with Jog only where there are some: they are a question for later reports, not a speed in use beside the other.
                if (!measured && kind == SpeedKind.RideJogging) continue;
                parts.Add(measured
                    ? $"{Name(kind)} {N(e!.Value)} y/s ({e.Rides} {(e.Rides == 1 ? "ride" : "rides")})"
                    : $"{Name(kind)} not measured (assumed {N(Assumed(kind))} y/s)");
            }
            return string.Join(", ", parts);
        }
    }

    private static float Median(IEnumerable<float> values)
    {
        var sorted = values.Order().ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    private static string Name(SpeedKind kind) => kind switch { SpeedKind.Jog => "jog", SpeedKind.Fly => "fly", SpeedKind.RideJogging => "ride with Jog", _ => "ride" };

    /// <summary>Every kind the book keeps, in the order the log lists them.</summary>
    private static readonly SpeedKind[] Kinds = [SpeedKind.Ride, SpeedKind.RideJogging, SpeedKind.Fly, SpeedKind.Jog];

    private static string N(float value) => value.ToString("0.00", CultureInfo.InvariantCulture);
}
