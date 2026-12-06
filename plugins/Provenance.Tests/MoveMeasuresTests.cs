using System;
using System.Collections.Generic;
using System.IO;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The movement values Provenance measures itself (mounting, take-off, landing, teleports, links …): each starts at its
/// expected value, takes in samples from trips, never leaves its band and is kept on the PC.
/// </summary>
public class MoveMeasuresTests
{
    [Fact]
    public void BeforeAnySampleEveryValueIsItsExpectedValue()
    {
        var store = new MoveMeasures();

        Assert.Equal(1.7f, store[MoveMeasure.Mount]);
        Assert.Equal(0.75f, store[MoveMeasure.TakeOffStandingAuto]);
        Assert.Equal(1.0f, store[MoveMeasure.Land]);
        Assert.Equal(8.5f, store[MoveMeasure.Teleport]);
        Assert.Equal(30f, store.ClimbDegrees);
        Assert.Equal(12f, store[MoveMeasure.LinkLift]);
        Assert.Equal(0, store.Count(MoveMeasure.Mount));
        // The time model built from it is the starting model.
        Assert.Equal(TripTimeModel.Starting, store.Times(manualTakeOff: null));
    }

    [Fact]
    public void ASampleInsideTheBandMovesTheValueTowardsIt()
    {
        var store = new MoveMeasures();

        Assert.Equal(SampleVerdict.Kept, store.Add(new MeasureSample(MoveMeasure.Mount, 1.3f)));

        // The expected value counts as several samples: the first real one moves the value a fifth of the way.
        Assert.Equal(1.62f, store[MoveMeasure.Mount], 3);
        Assert.Equal(1, store.Count(MoveMeasure.Mount));
        for (var i = 0; i < 30; i++) store.Add(new MeasureSample(MoveMeasure.Mount, 1.3f));
        Assert.Equal(1.3f, store[MoveMeasure.Mount], 2);
    }

    [Fact]
    public void TheTenthSampleMovesTheValueAsFarAsTheFirst()
    {
        var store = new MoveMeasures();
        for (var i = 0; i < 9; i++) store.Add(new MeasureSample(MoveMeasure.Mount, 1.7f));
        var before = store[MoveMeasure.Mount];

        store.Add(new MeasureSample(MoveMeasure.Mount, 1.2f));

        // A fifth of the way, as the first sample moves it from the expected value.
        Assert.Equal(before + MoveMeasures.SampleWeight * (1.2f - before), store[MoveMeasure.Mount], 4);
        Assert.Equal(0.2f, MoveMeasures.SampleWeight, 4);
    }

    [Fact]
    public void ANewRegularValueIsPickedUpWithinAFewSamplesEvenAfterMany()
    {
        var store = new MoveMeasures();
        for (var i = 0; i < 200; i++) store.Add(new MeasureSample(MoveMeasure.Teleport, 8f));

        // A slower PC or a new game patch: the loading takes longer from now on.
        for (var i = 0; i < 10; i++) store.Add(new MeasureSample(MoveMeasure.Teleport, 14f));

        Assert.InRange(store[MoveMeasure.Teleport], 13f, 14f);
    }

    [Fact]
    public void ASampleOutsideTheBandIsDroppedOnBothSides()
    {
        var store = new MoveMeasures();

        // A teleport "done" in a second (the clock caught the end of someone else's), and one that waited half a minute.
        Assert.Equal(SampleVerdict.Dropped, store.Add(new MeasureSample(MoveMeasure.Teleport, 1f)));
        Assert.Equal(SampleVerdict.Dropped, store.Add(new MeasureSample(MoveMeasure.Teleport, 34f)));
        // A climb on the flat: the mount flew level, it didn't climb at its limit.
        Assert.Equal(SampleVerdict.Dropped, store.Add(new MeasureSample(MoveMeasure.Climb, 2f)));
        Assert.Equal(SampleVerdict.Dropped, store.Add(new MeasureSample(MoveMeasure.Mount, float.NaN)));
        Assert.Equal(8.5f, store[MoveMeasure.Teleport]);
        Assert.Equal(30f, store.ClimbDegrees);
        Assert.Equal(0, store.Count(MoveMeasure.Teleport));
        Assert.Equal(0, store.Count(MoveMeasure.Climb));
    }

    [Fact]
    public void ASampleJustOutsideTheBandSaysSoButIsNeverBlendedIn()
    {
        var store = new MoveMeasures();

        // A lift that hung for 40 s (its band ends at 36): one such ride must not make the lift look slow for good.
        Assert.Equal(SampleVerdict.Clamped, store.Add(new MeasureSample(MoveMeasure.LinkLift, 40f)));
        // A teleport of 4.5 s, a little under the band's 5.
        Assert.Equal(SampleVerdict.Clamped, store.Add(new MeasureSample(MoveMeasure.Teleport, 4.5f)));

        Assert.Equal(12f, store[MoveMeasure.LinkLift]);
        Assert.Equal(8.5f, store[MoveMeasure.Teleport]);
        Assert.Equal(0, store.Count(MoveMeasure.LinkLift));
        Assert.Contains("at the band's edge, not blended", store.Record(new[] { new MeasureSample(MoveMeasure.LinkLift, 39f) }));
    }

    [Fact]
    public void OneSlowRideMovesALinksTimeOnlyALittle()
    {
        var store = new MoveMeasures();

        // A lift that took 30 s once (a slow scene), inside the band.
        store.Add(new MeasureSample(MoveMeasure.LinkLift, 30f));

        Assert.Equal(15.6f, store[MoveMeasure.LinkLift], 2);
    }

    [Fact]
    public void AClimbCountsOnlyOnceASecondTakeOffAgrees()
    {
        var store = new MoveMeasures();

        // A take-off into a slope: the terrain held the climb at 12 degrees, which looks like the mount's own limit.
        Assert.Equal(SampleVerdict.Unconfirmed, store.Add(new MeasureSample(MoveMeasure.Climb, 12f)));
        Assert.Equal(30f, store.ClimbDegrees);
        // The next take-off climbs at 24: no agreement, still nothing.
        Assert.Equal(SampleVerdict.Unconfirmed, store.Add(new MeasureSample(MoveMeasure.Climb, 24f)));
        Assert.Equal(0, store.Count(MoveMeasure.Climb));
        // A third at 25 agrees with the one before: the mount's limit.
        Assert.Equal(SampleVerdict.Kept, store.Add(new MeasureSample(MoveMeasure.Climb, 25f)));
        Assert.Equal(29f, store.ClimbDegrees, 2);
        Assert.Equal(1, store.Count(MoveMeasure.Climb));
    }

    [Theory]
    [InlineData(MoveMeasure.Mount)]
    [InlineData(MoveMeasure.TakeOffMovingManualYalms)]
    [InlineData(MoveMeasure.Climb)]
    [InlineData(MoveMeasure.Teleport)]
    [InlineData(MoveMeasure.Gate)]
    [InlineData(MoveMeasure.LinkWard)]
    public void TheStoredValueNeverLeavesItsBand(MoveMeasure what)
    {
        var store = new MoveMeasures();
        var (low, high) = MoveMeasures.Band(what);
        var random = new Random(7);
        for (var i = 0; i < 500; i++)
        {
            // Anything from far below the band to far above it.
            var sample = low - (high - low) + (float)random.NextDouble() * 3 * (high - low);
            store.Add(new MeasureSample(what, sample));
            Assert.InRange(store[what], low, high);
        }
        // Samples at the band's edge itself bring the value there (one just beyond it is never blended in).
        for (var i = 0; i < 80; i++) store.Add(new MeasureSample(what, high));
        Assert.Equal(high, store[what], 3);
    }

    [Fact]
    public void TheTimeModelReadsTheMeasuredValuesOnceSamplesExist()
    {
        var store = new MoveMeasures();
        for (var i = 0; i < 40; i++)
        {
            store.Add(new MeasureSample(MoveMeasure.Mount, 1.2f));
            store.Add(new MeasureSample(MoveMeasure.TakeOffStandingManual, 1.1f));
            store.Add(new MeasureSample(MoveMeasure.Land, 1.4f));
            store.Add(new MeasureSample(MoveMeasure.Teleport, 11f));
            store.Add(new MeasureSample(MoveMeasure.Gate, 2f));
            store.Add(new MeasureSample(MoveMeasure.Jump, 1.1f));
            store.Add(new MeasureSample(MoveMeasure.LinkShard, 6f));
        }

        var manual = store.Times(manualTakeOff: true);
        Assert.Equal(1.2f, manual.MountSeconds, 2);
        Assert.Equal(1.1f, manual.TakeOffSeconds, 2);
        Assert.Equal(1.4f, manual.LandSeconds, 2);
        Assert.Equal(11f, manual.TeleportSeconds, 2);
        Assert.Equal(2f, manual.GateSeconds, 2);
        Assert.Equal(1.1f, manual.JumpSeconds, 2);
        Assert.Equal(6f, manual.Link(LinkKind.Shard), 2);
        // A kind of link never taken keeps its starting time.
        Assert.Equal(12f, manual.Link(LinkKind.Lift));
        // Auto take-off has no samples: still the expected value (and an unknown mode reads as the game's default, Auto).
        Assert.Equal(0.75f, store.Times(manualTakeOff: false).TakeOffSeconds);
        Assert.Equal(0.75f, store.Times(manualTakeOff: null).TakeOffSeconds);
    }

    [Fact]
    public void TakeOffValuesAreKeptApartForStandingAndMovingAndBothModes()
    {
        var store = new MoveMeasures();
        for (var i = 0; i < 40; i++)
        {
            store.Add(new MeasureSample(MoveMeasures.TakeOffTime(moving: true, manual: false), 1.2f));
            store.Add(new MeasureSample(MoveMeasures.TakeOffDistance(moving: true, manual: false), 11f));
        }

        Assert.Equal((1.2f, 11f), Round(store.TakeOff(moving: true, manual: false)));
        Assert.Equal((0.75f, MoveMeasures.ExpectedMovingTakeOffYalms), Round(store.TakeOff(moving: true, manual: true)));
        Assert.Equal((0.75f, MoveMeasures.ExpectedStandingTakeOffYalms), Round(store.TakeOff(moving: false, manual: false)));
        static (float, float) Round((float S, float Y) v) => (MathF.Round(v.S, 2), MathF.Round(v.Y, 2));
    }

    [Fact]
    public void TheLogLineNamesTheMeasuredValuesAndWhatHappenedToEachSample()
    {
        var store = new MoveMeasures();
        store.Add(new MeasureSample(MoveMeasure.Land, 0.9f));

        Assert.Contains("land 0.98 s (1 sample)", store.Line());
        Assert.DoesNotContain("mount", store.Line());

        var said = store.Record(new[] { new MeasureSample(MoveMeasure.Mount, 1.5f), new MeasureSample(MoveMeasure.Teleport, 400f) });
        Assert.Contains("mount 1.50 s (now 1.66 s)", said);
        Assert.Contains("teleport 400.00 s dropped", said);
        Assert.Equal("no samples", store.Record(Array.Empty<MeasureSample>()));
    }

    [Fact]
    public void TheValuesSurviveARestartAndTheFileHoldsNothingButNumbers()
    {
        var folder = Path.Combine(Path.GetTempPath(), "prov-measures-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "movement_values.json");
        try
        {
            var store = MoveMeasures.Load(path, out var warning);
            Assert.Null(warning);
            Assert.False(store.Dirty);
            store.Add(new MeasureSample(MoveMeasure.Mount, 1.3f));
            store.Add(new MeasureSample(MoveMeasure.LinkLift, 20f));
            Assert.True(store.Dirty);
            Assert.True(store.TrySave(path, out warning));
            Assert.Null(warning);
            Assert.False(store.Dirty);

            var again = MoveMeasures.Load(path, out warning);
            Assert.Null(warning);
            Assert.Equal(store[MoveMeasure.Mount], again[MoveMeasure.Mount]);
            Assert.Equal(1, again.Count(MoveMeasure.LinkLift));
            Assert.Equal(store[MoveMeasure.LinkLift], again[MoveMeasure.LinkLift]);
            Assert.Equal(0, again.Count(MoveMeasure.Land));

            var text = File.ReadAllText(path);
            Assert.Contains("\"mount\"", text);
            Assert.DoesNotContain("Land", text, StringComparison.OrdinalIgnoreCase);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void AMissingBrokenOrOddFileStartsFromTheExpectedValues()
    {
        var folder = Path.Combine(Path.GetTempPath(), "prov-measures-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "movement_values.json");
        try
        {
            Assert.Equal(1.7f, MoveMeasures.Load(path, out var warning)[MoveMeasure.Mount]);
            Assert.Null(warning);

            File.WriteAllText(path, "{ not json");
            var broken = MoveMeasures.Load(path, out warning);
            Assert.NotNull(warning);
            Assert.Equal(1.7f, broken[MoveMeasure.Mount]);
            Assert.True(File.Exists(path + ".bad"));

            // Out of the band, not a number, a negative count, a value a later version knows: each read sanely or passed over.
            File.WriteAllText(path, "{\"v\":1,\"values\":{\"mount\":{\"value\":99,\"count\":4},\"land\":{\"value\":\"x\",\"count\":1},"
                + "\"teleport\":{\"value\":9,\"count\":-3},\"swim\":{\"value\":3,\"count\":2}}}");
            var odd = MoveMeasures.Load(path, out warning);
            Assert.Equal(MoveMeasures.Band(MoveMeasure.Mount).High, odd[MoveMeasure.Mount]);
            Assert.Equal(4, odd.Count(MoveMeasure.Mount));
            Assert.Equal(1.0f, odd[MoveMeasure.Land]);
            Assert.Equal(0, odd.Count(MoveMeasure.Teleport));

            // A file of a later format is left as it is and never written over.
            File.WriteAllText(path, "{\"v\":2,\"values\":{}}");
            var later = MoveMeasures.Load(path, out warning);
            Assert.NotNull(warning);
            later.Add(new MeasureSample(MoveMeasure.Mount, 1.5f));
            Assert.False(later.TrySave(path, out _));
            Assert.Equal("{\"v\":2,\"values\":{}}", File.ReadAllText(path));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void ATeleportIsTimedFromItsCastToStandingInTheNewZoneOnlyWhenItWentThrough()
    {
        var clock = new TeleportClock();
        // An arrival without a teleport of its own (something else brought the character there): no sample.
        Assert.Null(clock.Arrived(5));

        clock.Cast(10, inZone: false);
        Assert.Equal(new MeasureSample(MoveMeasure.Teleport, 8.5f), clock.Arrived(18.5));
        Assert.Null(clock.Arrived(30));

        // Interrupted (no loading screen came) and cast again: timed from the new cast.
        clock.Cast(40, inZone: false);
        clock.Cast(47, inZone: false);
        Assert.Equal(new MeasureSample(MoveMeasure.Teleport, 9f), clock.Arrived(56));

        // The trip was given up or cancelled meanwhile.
        clock.Cast(60, inZone: false);
        clock.CutShort();
        Assert.Null(clock.Arrived(69));
    }

    /// <summary>Plays a teleport frame by frame at 30 a second, with the game's casting and loading flags as given for each moment.</summary>
    private static void Frames(TeleportClock clock, double from, double to, Func<double, (bool Casting, bool Loading)> state)
    {
        for (var t = from; t < to; t += 1 / 30.0)
        {
            var (casting, loading) = state(t);
            clock.Frame(t, casting, loading);
        }
    }

    [Fact]
    public void ATeleportWithinTheZoneIsKeptApartFromOneToAnotherZone()
    {
        var clock = new TeleportClock();
        clock.Cast(0, inZone: true);
        // 5 s of cast, half a second of the teleport's own effect, 3 s of loading screen.
        Frames(clock, 0, 8.5, t => (t < 5, t >= 5.5));

        Assert.Equal(new MeasureSample(MoveMeasure.TeleportInZone, 8.5f), clock.Arrived(8.5));

        var store = new MoveMeasures();
        store.Add(new MeasureSample(MoveMeasure.TeleportInZone, 6f));
        Assert.Equal(1, store.Count(MoveMeasure.TeleportInZone));
        Assert.Equal(0, store.Count(MoveMeasure.Teleport));
        Assert.Equal(store[MoveMeasure.TeleportInZone], store.Times(null).InZoneTeleportSeconds);
        Assert.Equal(TripTimeModel.StartingTeleportSeconds, store.Times(null).TeleportSeconds);
    }

    [Fact]
    public void ATeleportIsAskedForOnlyOnceNoCastHasRunForAWhile()
    {
        var clock = new TeleportClock();
        Assert.True(clock.Quiet(0));

        // Another plugin's teleport is casting: ours waits for it and for its loading screen's moment after it.
        Frames(clock, 0, 5, t => (true, false));
        Assert.False(clock.Quiet(5));
        Frames(clock, 5, 7, t => (false, false));
        Assert.False(clock.Quiet(7));
        Frames(clock, 7, 8.2, t => (false, false));
        Assert.True(clock.Quiet(8.2));
    }

    [Fact]
    public void AMeasurementCutShortSaysWhy()
    {
        // The casting flag flickers off and on during the cast.
        var flicker = new TeleportClock();
        flicker.Cast(0, inZone: false);
        var said = new List<string>();
        for (var t = 0.0; t < 6; t += 1 / 30.0)
            if (flicker.Frame(t, t is < 2 or >= 2.1, false) is { } why) said.Add(why);
        Assert.Single(said);
        Assert.Contains("flickered", said[0]);
        Assert.Null(flicker.Arrived(9));

        // The cast ended and nothing loaded.
        var interrupted = new TeleportClock();
        interrupted.Cast(0, inZone: false);
        said.Clear();
        for (var t = 0.0; t < 8; t += 1 / 30.0)
            if (interrupted.Frame(t, t < 2, false) is { } why) said.Add(why);
        Assert.Single(said);
        Assert.Contains("no loading screen", said[0]);
    }

    [Fact]
    public void ACastCutShortIsSeenAsStoppedOnlyOnceNoCastHasRunForAWhile()
    {
        // The casting flag flickers off and on during the cast: the measurement is dropped, but the cast still runs, so the travel code
        // must not walk on yet (the teleport may still come).
        var flicker = new TeleportClock();
        flicker.Cast(0, inZone: true);
        var stoppedAt = double.NaN;
        for (var t = 0.0; t < 9; t += 1 / 30.0)
        {
            flicker.Frame(t, t is < 2 or (>= 2.1 and < 5), false);
            if (double.IsNaN(stoppedAt) && flicker.CastStopped(t)) stoppedAt = t;
        }
        Assert.InRange(stoppedAt, 7.9, 8.1);

        // The cast ended and nothing loaded: stopped as soon as the clock gives up on it.
        var interrupted = new TeleportClock();
        interrupted.Cast(0, inZone: true);
        stoppedAt = double.NaN;
        for (var t = 0.0; t < 8; t += 1 / 30.0)
        {
            interrupted.Frame(t, t < 2, false);
            if (double.IsNaN(stoppedAt) && interrupted.CastStopped(t)) stoppedAt = t;
        }
        Assert.InRange(stoppedAt, 5, 5.1);

        // A cast that went through, and one cast afresh: never stopped.
        var through = new TeleportClock();
        through.Cast(0, inZone: true);
        Frames(through, 0, 8.5, t => (t < 5, t >= 5.5));
        Assert.False(through.CastStopped(8.5));
        interrupted.Cast(10, inZone: true);
        Assert.False(interrupted.CastStopped(20));
    }

    [Fact]
    public void ATeleportWhoseCastEndsWithoutALoadingScreenGivesNoSample()
    {
        // The cast was interrupted (moved, attacked) and the player cast again at once: the loading screen that follows
        // belongs to the second cast, which started 3 s after ours.
        var recast = new TeleportClock();
        recast.Cast(0, inZone: false);
        Frames(recast, 0, 14, t => (t is < 2 or (>= 3 and < 8), t >= 8.5));
        Assert.Null(recast.Arrived(14));

        // Another cast was already running when the request went out; it ended, and nothing loaded for a while.
        var other = new TeleportClock();
        other.Cast(0, inZone: false);
        Frames(other, 0, 6, t => (t < 1.5, false));
        Frames(other, 6, 11, t => (false, t >= 6));
        Assert.Null(other.Arrived(11));
    }
}
