using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class RefusedLandingsTests
{
    private const long Day = 86400;

    private sealed class TempFolder : IDisposable
    {
        public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("provenance-refused-").FullName;
        public string Path => System.IO.Path.Combine(Directory, "refused_landings.json");
        public void Dispose() => System.IO.Directory.Delete(Directory, true);
    }

    /// <summary>A spot refused on two trips, as one has to be before it counts.</summary>
    private static void Twice(RefusedLandings store, uint zone, Vector3 spot, long now)
    {
        store.Add(zone, spot, now);
        store.Add(zone, spot, now);
    }

    [Fact]
    public void ASpotRefusedOnlyOnceIsKeptButNotHandedOutUntilItIsRefusedAgain()
    {
        var store = RefusedLandings.Load("none", "v", 0, out _);
        store.Add(1, new Vector3(5, 0, 5), 100);
        Assert.Equal(1, store.Count);
        Assert.Empty(store.Near(1, new Vector3(5, 0, 5), 10, 100));
        store.Add(1, new Vector3(5.2f, 0, 5), 200);
        Assert.Single(store.Near(1, new Vector3(5, 0, 5), 10, 200));
    }

    [Fact]
    public void TheCountSurvivesASaveAndAFileWithoutOneCountsAsOnce()
    {
        using var folder = new TempFolder();
        var store = RefusedLandings.Load(folder.Path, "v", 0, out _);
        store.Add(1, new Vector3(5, 0, 5), 100);
        Assert.True(store.TrySave(folder.Path, out _));
        Assert.Empty(RefusedLandings.Load(folder.Path, "v", 200, out _).Near(1, new Vector3(5, 0, 5), 10, 200));
        // Refused again in a later session: now it counts.
        var again = RefusedLandings.Load(folder.Path, "v", 200, out _);
        again.Add(1, new Vector3(5, 0, 5), 200);
        Assert.Single(again.Near(1, new Vector3(5, 0, 5), 10, 200));

        File.WriteAllText(folder.Path, """{"v":1,"game":"v","zones":{"1":[{"x":5,"y":0,"z":5,"at":100}]}}""");
        var old = RefusedLandings.Load(folder.Path, "v", 200, out _);
        Assert.Equal(1, old.Count);
        Assert.Empty(old.Near(1, new Vector3(5, 0, 5), 10, 200));
    }

    [Fact]
    public void ARefusedLandingComesBackAfterASaveAndALoad()
    {
        using var folder = new TempFolder();
        var store = RefusedLandings.Load(folder.Path, "2026.01.01", 1000, out var warning);
        Assert.Null(warning);
        Twice(store, 132, new Vector3(10.5f, 3.25f, -4f), 1000);
        Assert.True(store.Dirty);
        Assert.True(store.TrySave(folder.Path, out warning), warning);
        Assert.False(store.Dirty);

        var again = RefusedLandings.Load(folder.Path, "2026.01.01", 2000, out warning);
        Assert.Null(warning);
        Assert.Equal([new Vector3(10.5f, 3.25f, -4f)], again.Near(132, new Vector3(12, 3, -4), 30, 2000));
        Assert.Empty(again.Near(133, new Vector3(12, 3, -4), 30, 2000));
        Assert.Empty(again.Near(132, new Vector3(200, 3, -4), 30, 2000));
        Assert.False(again.Dirty);
    }

    [Fact]
    public void ASpotAskedForAgainOnlyRefreshesItsTime()
    {
        var store = RefusedLandings.Load("none", "v", 0, out _);
        store.Add(1, new Vector3(5, 0, 5), 100);
        store.Add(1, new Vector3(5.4f, 0, 5), 200);
        Assert.Single(store.Near(1, new Vector3(5, 0, 5), 10, 200));
        // Refreshed: still there past the first time's expiry.
        Assert.Single(store.Near(1, new Vector3(5, 0, 5), 10, 100 + RefusedLandings.ExpiresAfter + 50));
    }

    [Fact]
    public void ASpotExpiresAfterFourteenDays()
    {
        var store = RefusedLandings.Load("none", "v", 0, out _);
        Twice(store, 1, new Vector3(5, 0, 5), 100);
        Assert.Single(store.Near(1, new Vector3(5, 0, 5), 10, 100 + 14 * Day));
        Assert.Empty(store.Near(1, new Vector3(5, 0, 5), 10, 100 + 14 * Day + 1));
    }

    [Fact]
    public void ExpiredSpotsAreNotLoadedAndTheFileIsWrittenAgainWithoutThem()
    {
        using var folder = new TempFolder();
        var store = RefusedLandings.Load(folder.Path, "v", 0, out _);
        store.Add(1, new Vector3(5, 0, 5), 100);
        store.Add(1, new Vector3(50, 0, 5), 100 + 20 * Day);
        Assert.True(store.TrySave(folder.Path, out _));

        var later = RefusedLandings.Load(folder.Path, "v", 100 + 30 * Day, out _);
        Assert.Equal(1, later.Count);
        Assert.True(later.Dirty);
    }

    [Fact]
    public void AGamePatchForgetsEverything()
    {
        using var folder = new TempFolder();
        var store = RefusedLandings.Load(folder.Path, "old", 0, out _);
        store.Add(1, new Vector3(5, 0, 5), 10);
        Assert.True(store.TrySave(folder.Path, out _));

        var patched = RefusedLandings.Load(folder.Path, "new", 20, out _);
        Assert.Equal(0, patched.Count);
        Assert.True(patched.Dirty);
        // An unknown game version (could not be read) keeps what the file holds.
        var unknown = RefusedLandings.Load(folder.Path, "", 20, out _);
        Assert.Equal(1, unknown.Count);
    }

    [Fact]
    public void TheStoreHoldsAtMostSoManyPerZoneAndInAllDroppingTheOldest()
    {
        var store = RefusedLandings.Load("none", "v", 0, out _);
        for (var i = 0; i < RefusedLandings.MostPerZone + 10; i++) Twice(store, 1, new Vector3(i * 10, 0, 0), 100 + i);
        Assert.Equal(RefusedLandings.MostPerZone, store.Count);
        Assert.Empty(store.Near(1, new Vector3(0, 0, 0), 1, 1000));
        Assert.Single(store.Near(1, new Vector3((RefusedLandings.MostPerZone + 9) * 10, 0, 0), 1, 1000));

        var many = RefusedLandings.Load("none", "v", 0, out _);
        for (uint zone = 1; zone <= 100; zone++)
            for (var i = 0; i < RefusedLandings.MostPerZone; i++) Twice(many, zone, new Vector3(i * 10, 0, 0), 100 + zone);
        Assert.Equal(RefusedLandings.MostInAll, many.Count);
        Assert.Single(many.Near(100, new Vector3(0, 0, 0), 1, 1000));
        Assert.Empty(many.Near(1, new Vector3(0, 0, 0), 1, 1000));
    }

    [Fact]
    public void NonsenseIsNotStoredAndBrokenEntriesAreSkippedOnLoad()
    {
        var store = RefusedLandings.Load("none", "v", 0, out _);
        store.Add(0, new Vector3(1, 1, 1), 10);
        store.Add(1, new Vector3(float.NaN, 1, 1), 10);
        store.Add(1, new Vector3(1, float.PositiveInfinity, 1), 10);
        Assert.Equal(0, store.Count);

        using var folder = new TempFolder();
        File.WriteAllText(folder.Path, """
            {"v":1,"game":"v","zones":{"1":[{"x":1,"y":2,"z":3,"at":50},{"x":"bad"},{"x":1,"y":1,"z":1,"at":999999999999}],"abc":[{"x":1,"y":2,"z":3,"at":50}]}}
            """);
        var loaded = RefusedLandings.Load(folder.Path, "v", 100, out _);
        Assert.Equal(1, loaded.Count);
        Assert.True(loaded.Dirty);
    }

    [Fact]
    public void ABrokenFileIsKeptAsideAndAnUnknownFormatIsLeftAlone()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.Path, "not json");
        var store = RefusedLandings.Load(folder.Path, "v", 0, out var warning);
        Assert.NotNull(warning);
        Assert.Equal(0, store.Count);
        Assert.True(File.Exists(folder.Path + ".bad"));

        File.WriteAllText(folder.Path, """{"v":99}""");
        var future = RefusedLandings.Load(folder.Path, "v", 0, out warning);
        Assert.NotNull(warning);
        future.Add(1, new Vector3(1, 1, 1), 5);
        Assert.False(future.Dirty);
        Assert.False(future.TrySave(folder.Path, out _));
        Assert.Contains("99", File.ReadAllText(folder.Path));
    }

    [Fact]
    public void ThePlannerKeepsEveryLandingAwayFromAKnownRefusal()
    {
        var variation = new TripVariation(1) { RefusedKnown = [new Vector3(0, 0, 0), new Vector3(30, 0, 0)] };
        Assert.True(TripPlanner.Refused(new Vector3(30, 0, 3), variation));
        Assert.True(TripPlanner.Refused(new Vector3(1, 0, 0), variation));
        Assert.False(TripPlanner.Refused(new Vector3(15, 0, 0), variation));
        Assert.False(TripPlanner.Refused(new Vector3(1, 0, 0), new TripVariation(1)));
    }

    [Fact]
    public void TheReplayLineCarriesTheKnownRefusals()
    {
        var variation = new TripVariation(5) { RefusedKnown = [new Vector3(-216.5f, 31.39f, 123.34f), new Vector3(1, 2, 3)] };
        var r = new TripRequest(new Vector3(0, 0, -150), Vector3.Zero, 1f, MayFly: true, MayMount: true, Mounted: false, Flying: false, Diving: false);
        var line = TripReplay.Arguments(1191, r, variation, null);
        Assert.Contains("--refused-known -216.5/31.39/123.34", line);
        Assert.Contains("--refused-known 1/2/3", line);
        var read = TripReplay.Read(line.Split(' ')).Variation;
        Assert.Equal(variation.RefusedKnown, read.RefusedKnown!.ToArray());
    }

    [Fact]
    public void TheOptionsTheReplayWritesAreNotReportedAsUnknown()
    {
        var variation = new TripVariation(5) { RefusedKnown = [new Vector3(1, 2, 3)] };
        var r = new TripRequest(new Vector3(0, 0, -150), Vector3.Zero, 1f, MayFly: true, MayMount: true, Mounted: false, Flying: false, Diving: false)
        { Occupied = new[] { new Vector3(4, 5, 6) } };
        var line = TripReplay.Arguments(1191, r, variation, null);
        Assert.Contains("--occupied 4/5/6", line);
        var args = line.Split(' ');
        Assert.Empty(TripReplay.Unknown(args, new System.Collections.Generic.HashSet<string>()));
        Assert.Equal(r.Occupied, TripReplay.Read(args).Request.Occupied);
    }
}
