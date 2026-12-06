using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// A movement value Provenance measures for itself during normal trips. The names are the saved file's keys (in camel
/// case): never rename one; a new value goes at the end.
/// </summary>
public enum MoveMeasure : byte
{
    /// <summary>Seconds from pressing the mount to being on it.</summary>
    Mount,
    /// <summary>Seconds from the first jump to flying, by how the take-off started (standing or moving) and the game's take-off mode.</summary>
    TakeOffStandingAuto,
    TakeOffStandingManual,
    TakeOffMovingAuto,
    TakeOffMovingManual,
    /// <summary>Yalms covered across the ground from the first jump until flying, as above.</summary>
    TakeOffStandingAutoYalms,
    TakeOffStandingManualYalms,
    TakeOffMovingAutoYalms,
    TakeOffMovingManualYalms,
    /// <summary>Degrees the mount climbs at, at most, right after taking off while moving forward.</summary>
    Climb,
    /// <summary>Seconds from pressing Dismount over the spot to down on the ground.</summary>
    Land,
    /// <summary>Seconds from the teleport's cast to standing in the new zone.</summary>
    Teleport,
    /// <summary>Seconds a plot's gate takes to open once the character is at it.</summary>
    Gate,
    /// <summary>Seconds in the air for a jump across or down a ledge, and for a drop off one.</summary>
    Jump,
    Drop,
    /// <summary>Seconds a link takes, by its kind, from the first word with its holder to standing at the far end.</summary>
    LinkLift,
    LinkShard,
    LinkTransporter,
    LinkCosmoliner,
    LinkWard,
    /// <summary>Seconds from a teleport's cast to standing elsewhere in the same zone (<see cref="Teleport"/> is to another zone).</summary>
    TeleportInZone,
}

/// <summary>One measurement taken on a trip (or a teleport), not yet blended into the stored value.</summary>
public readonly record struct MeasureSample(MoveMeasure What, float Value);

/// <summary>What a sample did to its value.</summary>
public enum SampleVerdict : byte
{
    Kept,
    /// <summary>
    /// Just outside the band (within <see cref="MoveMeasures.EdgeMargin"/> of its edge): it says the value is at the edge, but
    /// isn't blended in.
    /// </summary>
    Clamped,
    /// <summary>Outside the band (or not a number): left out.</summary>
    Dropped,
    /// <summary>
    /// Inside the band, but of a value that needs a second agreeing sample (<see cref="MoveMeasures.NeedsAgreement"/>) and the
    /// sample before it disagreed: kept aside until the next one agrees.
    /// </summary>
    Unconfirmed,
}

/// <summary>
/// The movement values Provenance measures itself, one store per PC (nothing in it belongs to a character: the speeds per
/// character and zone are kept elsewhere, <see cref="SpeedBook"/>). Each value has an expected value it starts at, a band
/// round it that it never leaves, and a count of the samples blended in. A sample outside the band is dropped; one just
/// outside (within <see cref="EdgeMargin"/>) says the value is at the edge but is never blended in either: a hung lift or a
/// teleport that waited on something else would drag the value to the edge, and a link priced that slow is avoided and
/// never corrected. The rest are blended in with one weight, <see cref="SampleWeight"/>: the expected value counts as
/// <see cref="ExpectedWeighs"/> samples against the first, and every later sample weighs as much, so one odd sample moves the
/// value a fifth of the way while a changed value (a slower PC, a game patch) is picked up within a few samples. A value one obstacle can
/// fake (<see cref="NeedsAgreement"/>) takes a sample only once the one before it agrees. Samples come only from steps that
/// finished normally; deciding that is the trip's (and the teleport clock's) job. Thread-safe: trips and teleports add on the framework thread, plans read the
/// time model there, and the file is written from a worker.
/// </summary>
public sealed partial class MoveMeasures
{
    /// <summary>
    /// A standing take-off rises in place: the take-off holds the mount still until it flies. Starting value, to be
    /// measured (the 0.34.1 take-off traces record where the mount was).
    /// </summary>
    public const float ExpectedStandingTakeOffYalms = 0f;
    /// <summary>
    /// A take-off while riding forward carries on at riding speed for the take-off's time: 12 y/s for 0.75 s, about 9
    /// yalms. Starting value, to be measured (nothing takes off moving before the forward take-off).
    /// </summary>
    public const float ExpectedMovingTakeOffYalms = 9f;
    /// <summary>The climb right after take-off, from the owner's design of the forward take-off: 30 degrees until measured.</summary>
    public const float ExpectedClimbDegrees = 30f;
    /// <summary>The expected value counts as this many samples: the first real one moves the value a fifth of the way.</summary>
    public const float ExpectedWeighs = 4f;
    /// <summary>
    /// Each sample moves the value this share of the way: the first against the expected value (1 in 1 + <see cref="ExpectedWeighs"/>),
    /// and every later one alike, so the value keeps following a changed reality instead of hardening with the count.
    /// </summary>
    public const float SampleWeight = 1f / (1f + ExpectedWeighs);
    /// <summary>
    /// A sample at most this share (of the edge's own value) beyond an edge of its band counts as at that edge, and is not
    /// blended in; further out it is dropped. A band starting at 0 has no margin below.
    /// </summary>
    public const float EdgeMargin = 0.15f;
    /// <summary>Two climbs agree within this many degrees.</summary>
    public const float ClimbAgrees = 5f;

    private static readonly MoveMeasure[] All = Enum.GetValues<MoveMeasure>();
    private readonly object gate = new();
    private readonly float[] values = All.Select(Expected).ToArray();
    private readonly int[] counts = new int[All.Length];
    /// <summary>The last sample of each value that needs agreement (NaN: none yet this session).</summary>
    private readonly float[] lastSample = All.Select(_ => float.NaN).ToArray();
    private long revision;
    private long savedRevision;

    /// <summary>The value now (its expected value until a sample came in).</summary>
    public float this[MoveMeasure what] { get { lock (gate) return values[(int)what]; } }

    /// <summary>How many samples have been blended into the value.</summary>
    public int Count(MoveMeasure what) { lock (gate) return counts[(int)what]; }

    /// <summary>The climb after take-off, in degrees.</summary>
    public float ClimbDegrees => this[MoveMeasure.Climb];

    /// <summary>The take-off's time and the distance it covers across the ground, for a start standing or moving and a take-off mode (unknown: the game's default, Auto).</summary>
    public (float Seconds, float Yalms) TakeOff(bool moving, bool? manual)
    {
        lock (gate) return (values[(int)TakeOffTime(moving, manual)], values[(int)TakeOffDistance(moving, manual)]);
    }

    public static MoveMeasure TakeOffTime(bool moving, bool? manual)
        => (moving, manual == true) switch
        {
            (false, false) => MoveMeasure.TakeOffStandingAuto,
            (false, true) => MoveMeasure.TakeOffStandingManual,
            (true, false) => MoveMeasure.TakeOffMovingAuto,
            _ => MoveMeasure.TakeOffMovingManual,
        };

    public static MoveMeasure TakeOffDistance(bool moving, bool? manual)
        => TakeOffTime(moving, manual) switch
        {
            MoveMeasure.TakeOffStandingAuto => MoveMeasure.TakeOffStandingAutoYalms,
            MoveMeasure.TakeOffStandingManual => MoveMeasure.TakeOffStandingManualYalms,
            MoveMeasure.TakeOffMovingAuto => MoveMeasure.TakeOffMovingAutoYalms,
            _ => MoveMeasure.TakeOffMovingManualYalms,
        };

    /// <summary>The measure for a teleport within the zone or to another one.</summary>
    public static MoveMeasure TeleportOf(bool inZone) => inZone ? MoveMeasure.TeleportInZone : MoveMeasure.Teleport;

    /// <summary>
    /// Values a single obstacle can fake take a sample only when the one before it agrees: a climb blocked by the terrain in
    /// front looks just like the mount's own limit, but the next take-off rarely meets the same slope.
    /// </summary>
    public static bool NeedsAgreement(MoveMeasure what) => what == MoveMeasure.Climb;

    /// <summary>The measure for taking a link of this kind (null: a kind that isn't taken as a link).</summary>
    public static MoveMeasure? Link(LinkKind kind) => kind switch
    {
        LinkKind.Lift => MoveMeasure.LinkLift,
        LinkKind.Shard => MoveMeasure.LinkShard,
        LinkKind.Transporter => MoveMeasure.LinkTransporter,
        LinkKind.Cosmoliner => MoveMeasure.LinkCosmoliner,
        LinkKind.WardSubdivision => MoveMeasure.LinkWard,
        _ => null,
    };

    private static readonly (MoveMeasure Measure, LinkKind Kind)[] LinkKinds =
    [
        (MoveMeasure.LinkLift, LinkKind.Lift), (MoveMeasure.LinkShard, LinkKind.Shard), (MoveMeasure.LinkTransporter, LinkKind.Transporter),
        (MoveMeasure.LinkCosmoliner, LinkKind.Cosmoliner), (MoveMeasure.LinkWard, LinkKind.WardSubdivision),
    ];

    /// <summary>
    /// The value each measure starts at. The times are the time model's starting values (each with its source there);
    /// the take-off distances and the climb are named above.
    /// </summary>
    public static float Expected(MoveMeasure what) => what switch
    {
        MoveMeasure.Mount => TripTimeModel.StartingMountSeconds,
        // Only standing take-offs were in the logs; a moving one starts at the same time until measured.
        >= MoveMeasure.TakeOffStandingAuto and <= MoveMeasure.TakeOffMovingManual => TripTimeModel.StartingTakeOffSeconds,
        MoveMeasure.TakeOffStandingAutoYalms or MoveMeasure.TakeOffStandingManualYalms => ExpectedStandingTakeOffYalms,
        MoveMeasure.TakeOffMovingAutoYalms or MoveMeasure.TakeOffMovingManualYalms => ExpectedMovingTakeOffYalms,
        MoveMeasure.Climb => ExpectedClimbDegrees,
        MoveMeasure.Land => TripTimeModel.StartingLandSeconds,
        MoveMeasure.Teleport => TripTimeModel.StartingTeleportSeconds,
        MoveMeasure.TeleportInZone => TripTimeModel.StartingInZoneTeleportSeconds,
        MoveMeasure.Gate => TripTimeModel.StartingGateSeconds,
        MoveMeasure.Jump => TripTimeModel.StartingJumpSeconds,
        MoveMeasure.Drop => TripTimeModel.StartingDropSeconds,
        _ => NavFilter.InteractionSeconds(LinkKinds.First(l => l.Measure == what).Kind),
    };

    /// <summary>
    /// The band a value stays in: wide enough for any PC and mount (the steps' own time limits bound the times), narrow
    /// enough that a sample from a step that went wrong can't make a plan absurd.
    /// </summary>
    public static (float Low, float High) Band(MoveMeasure what) => what switch
    {
        // The logs: 1.65 to 1.71 s; a try gets 5 s.
        MoveMeasure.Mount => (0.8f, 4f),
        // The logs: 0.74 to 0.85 s from standing; a try gets 3 s.
        >= MoveMeasure.TakeOffStandingAuto and <= MoveMeasure.TakeOffMovingManual => (0.3f, 3f),
        MoveMeasure.TakeOffStandingAutoYalms or MoveMeasure.TakeOffStandingManualYalms => (0f, 4f),
        MoveMeasure.TakeOffMovingAutoYalms or MoveMeasure.TakeOffMovingManualYalms => (0f, 20f),
        MoveMeasure.Climb => (10f, 70f),
        // The logs: 0.75 to 1.13 s; a try gets 4 s.
        MoveMeasure.Land => (0.4f, 4f),
        // The logs: 7.2 to 10.4 s; a slow disk loads longer.
        MoveMeasure.Teleport or MoveMeasure.TeleportInZone => (5f, 25f),
        // The trip waits 8 s for a gate.
        MoveMeasure.Gate => (0f, 8f),
        MoveMeasure.Jump => (0.3f, 2.5f),
        MoveMeasure.Drop => (0.1f, 2.5f),
        _ => (Expected(what) / 3, Expected(what) * 3),
    };

    /// <summary>
    /// Blends one sample in: dropped outside the band (or not a number); at the edge but not blended within
    /// <see cref="EdgeMargin"/> beyond it; kept aside when it needs a second agreeing sample and the one before disagreed;
    /// else blended in.
    /// </summary>
    public SampleVerdict Add(MeasureSample sample)
    {
        if (!Enum.IsDefined(sample.What)) return SampleVerdict.Dropped;
        var (low, high) = Band(sample.What);
        var value = sample.Value;
        if (!float.IsFinite(value) || value < low * (1 - EdgeMargin) || value > high * (1 + EdgeMargin)) return SampleVerdict.Dropped;
        if (value < low || value > high) return SampleVerdict.Clamped;
        lock (gate)
        {
            var i = (int)sample.What;
            if (NeedsAgreement(sample.What))
            {
                var before = lastSample[i];
                lastSample[i] = value;
                if (!(MathF.Abs(value - before) <= ClimbAgrees)) return SampleVerdict.Unconfirmed;
            }
            values[i] = Math.Clamp(values[i] + SampleWeight * (value - values[i]), low, high);
            if (counts[i] < int.MaxValue) counts[i]++;
            revision++;
        }
        return SampleVerdict.Kept;
    }

    /// <summary>
    /// The time model from these values, for a plan asked now (<paramref name="manualTakeOff"/>: the game's take-off
    /// mode, null when unknown). A kind of link enters it only once it has been measured, so an unmeasured model equals
    /// <see cref="TripTimeModel.Starting"/>. Speeds are not measured here: the caller sets them (<c>with</c>).
    /// </summary>
    public TripTimeModel Times(bool? manualTakeOff)
    {
        lock (gate)
        {
            Dictionary<LinkKind, float>? links = null;
            foreach (var (measure, kind) in LinkKinds)
                if (counts[(int)measure] > 0) (links ??= new())[kind] = values[(int)measure];
            return new TripTimeModel
            {
                MountSeconds = values[(int)MoveMeasure.Mount],
                TakeOffSeconds = values[(int)TakeOffTime(false, manualTakeOff)],
                TakeOffMovingSeconds = values[(int)TakeOffTime(true, manualTakeOff)],
                TakeOffYalms = values[(int)TakeOffDistance(true, manualTakeOff)],
                LandSeconds = values[(int)MoveMeasure.Land],
                TeleportSeconds = values[(int)MoveMeasure.Teleport],
                InZoneTeleportSeconds = values[(int)MoveMeasure.TeleportInZone],
                GateSeconds = values[(int)MoveMeasure.Gate],
                JumpSeconds = values[(int)MoveMeasure.Jump],
                DropSeconds = values[(int)MoveMeasure.Drop],
                ClimbDegrees = values[(int)MoveMeasure.Climb],
                LinkSeconds = links,
            };
        }
    }

    /// <summary>For the debug log: the values measured so far with their sample counts (the rest are at their expected values).</summary>
    public string Line()
    {
        var parts = new List<string>();
        lock (gate)
            foreach (var what in All)
                if (counts[(int)what] > 0)
                    parts.Add($"{Name(what)} {Show(what, values[(int)what])} ({counts[(int)what]} {(counts[(int)what] == 1 ? "sample" : "samples")})");
        return parts.Count == 0 ? "all at their expected values" : string.Join(", ", parts) + "; the rest at their expected values";
    }

    /// <summary>Blends a trip's samples in and says, for the debug log, what each did ("no samples" when there were none).</summary>
    public string Record(IReadOnlyList<MeasureSample> samples)
    {
        if (samples.Count == 0) return "no samples";
        var parts = new List<string>();
        foreach (var sample in samples)
        {
            var verdict = Add(sample);
            var (low, high) = Band(sample.What);
            var said = $"{Name(sample.What)} {Show(sample.What, sample.Value)}";
            var now = Show(sample.What, this[sample.What]);
            parts.Add(verdict switch
            {
                SampleVerdict.Dropped => $"{said} dropped (outside {N(low)} to {N(high)})",
                SampleVerdict.Clamped => $"{said} at the band's edge, not blended (still {now})",
                SampleVerdict.Unconfirmed => $"{said} kept aside until the next one agrees (still {now})",
                _ => $"{said} (now {now})",
            });
        }
        return string.Join(", ", parts);
    }

    /// <summary>The value's name in the debug log.</summary>
    public static string Name(MoveMeasure what) => what switch
    {
        MoveMeasure.TakeOffStandingAuto => "take-off standing, auto",
        MoveMeasure.TakeOffStandingManual => "take-off standing, manual",
        MoveMeasure.TakeOffMovingAuto => "take-off moving, auto",
        MoveMeasure.TakeOffMovingManual => "take-off moving, manual",
        MoveMeasure.TakeOffStandingAutoYalms => "take-off distance standing, auto",
        MoveMeasure.TakeOffStandingManualYalms => "take-off distance standing, manual",
        MoveMeasure.TakeOffMovingAutoYalms => "take-off distance moving, auto",
        MoveMeasure.TakeOffMovingManualYalms => "take-off distance moving, manual",
        MoveMeasure.LinkLift => "link lift",
        MoveMeasure.LinkShard => "link shard",
        MoveMeasure.LinkTransporter => "link transporter",
        MoveMeasure.LinkCosmoliner => "link cosmoliner",
        MoveMeasure.LinkWard => "link ward",
        MoveMeasure.TeleportInZone => "teleport within the zone",
        _ => what.ToString().ToLowerInvariant(),
    };

    private static string Show(MoveMeasure what, float value) => what switch
    {
        >= MoveMeasure.TakeOffStandingAutoYalms and <= MoveMeasure.TakeOffMovingManualYalms => $"{N(value)} y",
        MoveMeasure.Climb => $"{N(value)} degrees",
        _ => $"{N(value)} s",
    };

    private static string N(float value) => value.ToString("0.00", CultureInfo.InvariantCulture);
}
