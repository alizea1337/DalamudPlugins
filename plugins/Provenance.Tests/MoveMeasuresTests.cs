using System;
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

        // The expected value counts as one sample: the first real one moves the value half way.
        Assert.Equal(1.5f, store[MoveMeasure.Mount], 3);
        Assert.Equal(1, store.Count(MoveMeasure.Mount));
        for (var i = 0; i < 30; i++) store.Add(new MeasureSample(MoveMeasure.Mount, 1.3f));
        Assert.Equal(1.3f, store[MoveMeasure.Mount], 2);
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
    public void ASampleFarOutsideTheBandIsDroppedAndOneJustOutsideCountsAsTheBandsEdge()
    {
        var store = new MoveMeasures();
        var (low, high) = MoveMeasures.Band(MoveMeasure.Mount);

        Assert.Equal(SampleVerdict.Dropped, store.Add(new MeasureSample(MoveMeasure.Mount, high * 10)));
        Assert.Equal(SampleVerdict.Dropped, store.Add(new MeasureSample(MoveMeasure.Mount, float.NaN)));
        Assert.Equal(SampleVerdict.Dropped, store.Add(new MeasureSample(MoveMeasure.Mount, -5f)));
        Assert.Equal(1.7f, store[MoveMeasure.Mount]);
        Assert.Equal(0, store.Count(MoveMeasure.Mount));

        Assert.Equal(SampleVerdict.Clamped, store.Add(new MeasureSample(MoveMeasure.Mount, high + 0.1f)));
        Assert.Equal(1, store.Count(MoveMeasure.Mount));
        Assert.InRange(store[MoveMeasure.Mount], 1.7f, high);
        Assert.True(low < 1.7f);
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
        for (var i = 0; i < 80; i++) store.Add(new MeasureSample(what, high + (high - low) * 0.4f));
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

        Assert.Contains("land 0.95 s (1 sample)", store.Line());
        Assert.DoesNotContain("mount", store.Line());

        var said = store.Record(new[] { new MeasureSample(MoveMeasure.Mount, 1.5f), new MeasureSample(MoveMeasure.Teleport, 400f) });
        Assert.Contains("mount 1.50 s (now 1.60 s)", said);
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

        clock.Cast(10);
        Assert.Equal(8.5f, clock.Arrived(18.5));
        Assert.Null(clock.Arrived(30));

        // Interrupted (no loading screen came) and cast again: timed from the new cast.
        clock.Cast(40);
        clock.Cast(47);
        Assert.Equal(9f, clock.Arrived(56));

        // The trip was given up or cancelled meanwhile.
        clock.Cast(60);
        clock.CutShort();
        Assert.Null(clock.Arrived(69));
    }
}
