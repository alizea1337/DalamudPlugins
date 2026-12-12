using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The speed book: the character's real riding and flying speed, measured on steady stretches of a trip (straight on, neither
/// speeding up nor slowing down, on gentle slopes, frame after frame), the median of a ride's samples blended into the value kept
/// per character and zone on the PC; the time model reads it, 12 and 20 yalms a second before a zone is measured.
/// </summary>
public class NavSpeedBookTests
{
    private const double Frame = 1 / 30.0;

    /// <summary>Feeds the watch a movement frame by frame: where the character is at each moment, and what it is doing.</summary>
    private static List<SpeedSample> Watch(SpeedWatch watch, double from, double to, Func<double, Vector3> at, Func<double, SpeedKind?> kind)
    {
        var samples = new List<SpeedSample>();
        for (var t = from; t < to; t += Frame)
            if (watch.Frame(t, at(t), kind(t)) is { } sample) samples.Add(sample);
        return samples;
    }

    [Fact]
    public void FootJogChangesOnlyTheJogEstimateForThatCharacterAndZone()
    {
        var book = new SpeedBook();
        var times = new TripTimeModel();
        var jog = new SpeedSample(SpeedKind.Jog, 8, 4);
        book.Record(1, 2, [jog]);
        book.Record(1, 2, [jog]);

        var measured = book.Apply(times, 1, 2);
        Assert.Equal(8f, measured.JogSpeed);
        Assert.Equal(times.RunSpeed, measured.RunSpeed);
        Assert.Equal(times.RideSpeed, measured.RideSpeed);
        Assert.Equal(times.JogSpeed, book.Apply(times, 2, 2).JogSpeed);
        Assert.Equal(times.JogSpeed, book.Apply(times, 1, 3).JogSpeed);
        Assert.Equal(8f, SpeedEstimate.Times(book, times, 1, 3, _ => null).JogSpeed);
    }

    [Fact]
    public void ASteadyStraightRideGivesSamplesOfItsSpeed()
    {
        var watch = new SpeedWatch();

        // 13 s along a straight road at 11.5 y/s, then the trip ends (the frames stop being a ride).
        var samples = Watch(watch, 0, 13, t => new Vector3(0, 0, 11.5f * (float)t), _ => SpeedKind.Ride);
        samples.AddRange(Watch(watch, 13, 13.5, _ => new Vector3(0, 0, 11.5f * 13), _ => null));

        Assert.True(samples.Count >= 3, $"{samples.Count} samples");
        Assert.All(samples, s => Assert.Equal(SpeedKind.Ride, s.Kind));
        Assert.All(samples, s => Assert.Equal(11.5f, s.Speed, 1));
        Assert.All(samples, s => Assert.InRange(s.Seconds, SpeedWatch.Shortest, SpeedWatch.Longest + SpeedWatch.Piece));
    }

    [Fact]
    public void SpeedingUpAndSlowingDownAreNotMeasured()
    {
        var watch = new SpeedWatch();

        // From standing to 12 y/s over 1.5 s, 1.4 s steady (too short a stretch), slowing over a second, standing.
        static float Along(double t) => (float)(t < 1.5 ? 4 * t * t : t < 2.9 ? 9 + 12 * (t - 1.5) : t < 3.9 ? 25.8 + 12 * (t - 2.9) - 6 * (t - 2.9) * (t - 2.9) : 31.8);
        var samples = Watch(watch, 0, 6, t => new Vector3(Along(t), 0, 0), _ => SpeedKind.Ride);

        Assert.Empty(samples);
    }

    [Fact]
    public void ATurnSplitsTheStretchAndIsNeverInsideASample()
    {
        var watch = new SpeedWatch();

        // 3 s north, a quarter circle of radius 6 in about 0.8 s (slower through it, 11 y/s), then 3 s east, all at 12 y/s otherwise.
        var turnFrom = 3.0;
        var turnTime = 6 * MathF.PI / 2 / 11;
        Vector3 At(double t)
        {
            if (t < turnFrom) return new Vector3(0, 0, 12 * (float)t);
            if (t < turnFrom + turnTime)
            {
                var a = (float)((t - turnFrom) / turnTime * Math.PI / 2);
                return new Vector3(6 - 6 * MathF.Cos(a), 0, 36 + 6 * MathF.Sin(a));
            }
            return new Vector3(6 + 12 * (float)(t - turnFrom - turnTime), 0, 42);
        }
        var samples = Watch(watch, 0, 7.5, At, _ => SpeedKind.Ride);
        samples.AddRange(Watch(watch, 7.5, 8, _ => At(7.5), _ => null));

        Assert.Equal(2, samples.Count);
        Assert.All(samples, s => Assert.Equal(12f, s.Speed, 1));
    }

    [Fact]
    public void ASteepSlopeAFrameGapAndAnotherWayOfMovingEndTheStretch()
    {
        // Up a slope of 20 degrees: the ground speed there isn't the riding speed on the flat.
        var climb = new SpeedWatch();
        var up = Watch(climb, 0, 6, t => new Vector3(0, 12 * (float)t * MathF.Sin(20 * MathF.PI / 180), 12 * (float)t * MathF.Cos(20 * MathF.PI / 180)), _ => SpeedKind.Ride);
        Assert.Empty(up);

        // The game froze for half a second every 1.5 s: no stretch reaches 2 s.
        var stalls = new SpeedWatch();
        var samples = new List<SpeedSample>();
        for (var t = 0.0; t < 10; t += t % 1.5 > 1.5 - Frame * 1.5 ? 0.5 : Frame)
            if (stalls.Frame(t, new Vector3(0, 0, 12 * (float)t), SpeedKind.Ride) is { } s) samples.Add(s);
        Assert.Empty(samples);

        // Riding, then flying on at once: a stretch never mixes the two.
        var mixed = new SpeedWatch();
        var both = Watch(mixed, 0, 3, t => new Vector3(0, 0, 12 * (float)t), t => t < 1.5 ? SpeedKind.Ride : SpeedKind.Fly);
        Assert.Empty(both);
    }

    [Fact]
    public void AFlightIsMeasuredAlongItsGentleClimb()
    {
        var watch = new SpeedWatch();
        var dir = Vector3.Normalize(new Vector3(1, 0.15f, 1));

        var samples = Watch(watch, 0, 9, t => dir * 20.5f * (float)t, _ => SpeedKind.Fly);

        Assert.True(samples.Count >= 2);
        Assert.All(samples, s => Assert.Equal((SpeedKind.Fly, 20.5f), (s.Kind, MathF.Round(s.Speed, 1))));
    }

    // The book: per character and zone, the median of each ride blended into the value kept.

    private const ulong Mine = 0x0040_0000_1234_5678, Alt = 0x0040_0000_8765_4321;
    private const uint Lakeland = 813, Kholusia = 814;

    /// <summary>A ride's samples: steady stretches round the speed with a little jitter, and maybe one odd one (an uphill bit, a slower patch).</summary>
    private static SpeedSample[] Ride(float speed, SpeedKind kind = SpeedKind.Ride, float? odd = null)
    {
        var samples = new List<SpeedSample> { new(kind, speed * 1.004f, 3.1f), new(kind, speed * 0.997f, 4f), new(kind, speed, 2.4f), new(kind, speed * 1.001f, 4f) };
        if (odd is { } o) samples.Add(new(kind, o, 2.2f));
        return samples.ToArray();
    }

    [Fact]
    public void BeforeAZoneIsMeasuredTheTimeModelKeepsTheAssumedSpeeds()
    {
        var book = new SpeedBook();

        var times = book.Apply(TripTimeModel.Starting, Mine, Lakeland);

        Assert.Equal((12f, 20f), (times.RideSpeed, times.FlySpeed));
        Assert.Equal(new ZoneSpeeds(null, null), book.Measured(Mine, Lakeland));
        // An estimate from elsewhere (the zone's unlocks, ticket 17) stands in until the zone is measured.
        var estimated = book.Apply(TripTimeModel.Starting, Mine, Lakeland, new ZoneSpeeds(9f, null));
        Assert.Equal((9f, 20f), (estimated.RideSpeed, estimated.FlySpeed));
    }

    [Fact]
    public void AZonesRealSpeedIsTakenWithinTwoRidesAndTheTimeModelUsesIt()
    {
        var book = new SpeedBook();

        // No riding map for this zone yet: the mount rides at 9, flies at 18.5. One ride with an odd uphill sample.
        book.Record(Mine, Lakeland, Ride(9f, odd: 7.4f).Concat(Ride(18.5f, SpeedKind.Fly)).ToArray());
        Assert.InRange(book.Measured(Mine, Lakeland).Ride!.Value, 9.5f, 11.5f);
        book.Record(Mine, Lakeland, Ride(9f).Concat(Ride(18.5f, SpeedKind.Fly)).ToArray());

        var times = book.Apply(TripTimeModel.Starting, Mine, Lakeland);
        Assert.Equal(9f, times.RideSpeed, 1);
        Assert.Equal(18.5f, times.FlySpeed, 1);
    }

    [Fact]
    public void ABoughtRidingMapIsPickedUpWithinARideOrTwo()
    {
        var book = new SpeedBook();
        for (var i = 0; i < 20; i++) book.Record(Mine, Lakeland, Ride(9f));
        Assert.Equal(9f, book.Measured(Mine, Lakeland).Ride!.Value, 1);

        // The riding map is read: 12 from now on.
        book.Record(Mine, Lakeland, Ride(12f));
        book.Record(Mine, Lakeland, Ride(12f));

        Assert.Equal(12f, book.Measured(Mine, Lakeland).Ride!.Value, 1);
    }

    [Fact]
    public void OneOddRideMovesTheSpeedLittleAndTheNextOrdinaryOnesBringItBack()
    {
        var book = new SpeedBook();
        for (var i = 0; i < 20; i++) book.Record(Mine, Lakeland, Ride(12f));

        // A ride whose every stretch was slowed (something the trip didn't see).
        book.Record(Mine, Lakeland, Ride(10.5f));
        Assert.InRange(book.Measured(Mine, Lakeland).Ride!.Value, 11.5f, 12f);
        for (var i = 0; i < 4; i++) book.Record(Mine, Lakeland, Ride(12f));

        Assert.InRange(book.Measured(Mine, Lakeland).Ride!.Value, 11.85f, 12f);
    }

    [Fact]
    public void TwoAgreeingRidesASmallStepOffAreBlendedNotTakenOutright()
    {
        // Nothing real moves a riding speed by 5 to 15 % (a riding map is a third): two such rides are blended in like any other.
        var book = new SpeedBook();
        for (var i = 0; i < 20; i++) book.Record(Mine, Lakeland, Ride(12f));

        book.Record(Mine, Lakeland, Ride(11f));
        var said = book.Record(Mine, Lakeland, Ride(11f));

        Assert.DoesNotContain("changed", said);
        Assert.InRange(book.Measured(Mine, Lakeland).Ride!.Value, 11.5f, 11.9f);
    }

    [Fact]
    public void OddAndOrdinaryRidesTakenByTurnsKeepTheSpeedNearTheOrdinaryOne()
    {
        var book = new SpeedBook();
        for (var i = 0; i < 20; i++) book.Record(Mine, Lakeland, Ride(12f));

        var said = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            said.Add(book.Record(Mine, Lakeland, Ride(10.8f)));
            said.Add(book.Record(Mine, Lakeland, Ride(12f)));
        }

        // Never taken outright: blended towards what the rides say, between the two.
        Assert.All(said, line => Assert.DoesNotContain("changed", line));
        Assert.InRange(book.Measured(Mine, Lakeland).Ride!.Value, 11.3f, 12f);
    }

    [Fact]
    public void ARideWithNoAgreeingSamplesIsSaidSoAndNotKept()
    {
        var book = new SpeedBook();

        // Two stretches far apart: the median lies between them and neither agrees with it.
        var said = book.Record(Mine, Lakeland, [new SpeedSample(SpeedKind.Ride, 9f, 3f), new SpeedSample(SpeedKind.Ride, 12f, 3f)]);

        Assert.Contains("no agreeing samples", said);
        Assert.DoesNotContain("outside", said);
        Assert.Equal(new ZoneSpeeds(null, null), book.Measured(Mine, Lakeland));
    }

    [Fact]
    public void TheLoggedReplayCarriesTheSpeedsThePlanUsed()
    {
        var book = new SpeedBook();
        book.Record(Mine, Lakeland, Ride(9f).Concat(Ride(18.5f, SpeedKind.Fly)).ToArray());
        book.Record(Mine, Lakeland, Ride(9f).Concat(Ride(18.5f, SpeedKind.Fly)).ToArray());
        var times = book.Apply(TripTimeModel.Starting, Mine, Lakeland);
        var request = new TripRequest(Vector3.Zero, new Vector3(0, 0, 300), 1f, MayFly: true, MayMount: true, Mounted: false, Flying: false, Diving: false);

        var replay = TripReplay.Read(TripReplay.Arguments(Lakeland, request, new TripVariation(5), null, times).Split(' '));

        Assert.Equal(times.RideSpeed, replay.Times.RideSpeed);
        Assert.Equal(times.FlySpeed, replay.Times.FlySpeed);
    }

    [Fact]
    public void SpeedsAreKeptPerCharacterAndZone()
    {
        var book = new SpeedBook();
        book.Record(Mine, Lakeland, Ride(9f));
        book.Record(Mine, Lakeland, Ride(9f));

        Assert.Equal(new ZoneSpeeds(null, null), book.Measured(Mine, Kholusia));
        Assert.Equal(new ZoneSpeeds(null, null), book.Measured(Alt, Lakeland));
        Assert.Equal(12f, book.Apply(TripTimeModel.Starting, Alt, Lakeland).RideSpeed);
        Assert.Equal(new[] { Lakeland }, book.Zones(Mine).Select(z => z.Zone));
        // No character known (logged out): nothing is kept, nothing is read.
        Assert.Contains("not kept", book.Record(0, Lakeland, Ride(9f)));
        Assert.Empty(book.Zones(0));
    }

    [Fact]
    public void ASpeedOutsideItsBandIsNeverTaken()
    {
        var book = new SpeedBook();

        // Walking on the mount (a slow walk toggled), and a flight carried along by something (a moving platform).
        var said = book.Record(Mine, Lakeland, Ride(3f).Concat(Ride(45f, SpeedKind.Fly)).ToArray());

        Assert.Equal(new ZoneSpeeds(null, null), book.Measured(Mine, Lakeland));
        Assert.Contains("dropped", said);
    }

    [Fact]
    public void TheLogLineSaysEachSampleAndWhatTheRideDid()
    {
        var book = new SpeedBook();

        var said = book.Record(Mine, Lakeland, Ride(9f, odd: 7.4f));

        Assert.Contains("ride 9.04 y/s over 3.1 s", said);
        Assert.Contains("7.40 y/s over 2.2 s, off the median", said);
        Assert.Contains("median 9.00 y/s of 5 (4 agreeing)", said);
        Assert.Contains("now 11.00 y/s", said);
        Assert.DoesNotContain(Mine.ToString(), said);
        Assert.Equal("no speed samples", book.Record(Mine, Lakeland, Array.Empty<SpeedSample>()));
    }

    [Fact]
    public void TheSpeedsSurviveARestartAndTheFileHoldsNothingButNumbers()
    {
        var folder = Path.Combine(Path.GetTempPath(), "prov-speeds-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "movement_speeds.json");
        try
        {
            var book = SpeedBook.Load(path, out var warning);
            Assert.Null(warning);
            book.Record(Mine, Lakeland, Ride(9f));
            book.Record(Mine, Lakeland, Ride(18.5f, SpeedKind.Fly));
            book.Record(Mine, Lakeland, Ride(7.5f, SpeedKind.Jog));
            book.Record(Alt, Kholusia, Ride(12f));
            book.Record(Alt, Lakeland, Ride(13f, SpeedKind.RideJogging));
            Assert.True(book.Dirty);
            Assert.True(book.TrySave(path, out warning));
            Assert.Null(warning);
            Assert.False(book.Dirty);

            var again = SpeedBook.Load(path, out warning);
            Assert.Null(warning);
            Assert.Equal(book.Measured(Mine, Lakeland), again.Measured(Mine, Lakeland));
            Assert.Equal(book.Measured(Alt, Kholusia), again.Measured(Alt, Kholusia));
            // Rides with Jog, kept apart, come back as such.
            Assert.Equal(book.Line(Alt, Lakeland), again.Line(Alt, Lakeland));
            Assert.Contains("ride with Jog", again.Line(Alt, Lakeland));
            // The ride kept aside came back too: a second ride at 9 takes the value there at once.
            again.Record(Mine, Lakeland, Ride(9f));
            Assert.Equal(9f, again.Measured(Mine, Lakeland).Ride!.Value, 1);

            // Numbers only: the characters' ids and the zones' numbers as keys, and the fields' own names; never a name.
            var text = File.ReadAllText(path);
            var words = System.Text.RegularExpressions.Regex.Matches(text, "[a-zA-Z]+").Select(m => m.Value).Distinct();
            Assert.All(words, w => Assert.Contains(w, new[] { "v", "characters", "ride", "fly", "rideJogging", "jog", "value", "rides", "weight", "pending", "pendingWeight", "pendingFrom", "E" }));
            Assert.Contains($"\"{Mine}\"", text);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void ABrokenOddOrLaterSpeedsFileStartsFromTheAssumedSpeeds()
    {
        var folder = Path.Combine(Path.GetTempPath(), "prov-speeds-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "movement_speeds.json");
        try
        {
            File.WriteAllText(path, "{ not json");
            var broken = SpeedBook.Load(path, out var warning);
            Assert.NotNull(warning);
            Assert.Equal(new ZoneSpeeds(null, null), broken.Measured(Mine, Lakeland));
            Assert.True(File.Exists(path + ".bad"));

            // A value out of the band is taken at its edge; one that isn't a number, or a key that isn't one, is passed over.
            File.WriteAllText(path, "{\"v\":1,\"characters\":{\"" + Mine + "\":{\"813\":{\"ride\":{\"value\":99,\"rides\":3,\"weight\":6},"
                + "\"fly\":{\"value\":\"x\",\"rides\":1,\"weight\":1}},\"zone\":{}},\"someone\":{}}}");
            var odd = SpeedBook.Load(path, out warning);
            Assert.NotNull(warning);
            Assert.Equal(SpeedBook.Band(SpeedKind.Ride).High, odd.Measured(Mine, Lakeland).Ride);
            Assert.Null(odd.Measured(Mine, Lakeland).Fly);

            // Larger than any real file: left in place and never written over (moving it aside would lose every character's speeds).
            var huge = "{\"v\":1,\"characters\":{}}" + new string(' ', 2 * 1024 * 1024);
            File.WriteAllText(path, huge);
            var backups = Directory.GetFiles(folder, "*.bad*").Length;
            var large = SpeedBook.Load(path, out warning);
            Assert.NotNull(warning);
            Assert.Equal(backups, Directory.GetFiles(folder, "*.bad*").Length);
            large.Record(Mine, Lakeland, Ride(9f));
            Assert.False(large.Dirty);
            Assert.False(large.TrySave(path, out _));
            Assert.Equal(huge.Length, new FileInfo(path).Length);

            File.WriteAllText(path, "{\"v\":2,\"characters\":{}}");
            var later = SpeedBook.Load(path, out warning);
            Assert.NotNull(warning);
            later.Record(Mine, Lakeland, Ride(9f));
            Assert.False(later.TrySave(path, out _));
            Assert.Equal("{\"v\":2,\"characters\":{}}", File.ReadAllText(path));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
