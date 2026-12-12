using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class LearnedStuckTests
{
    internal const long Week = 7 * 86400;
    private static readonly Vector3 Place = new(2.04f, 0, 5);

    [Fact]
    public void ThreeRecentFailuresMustBeSeparateAndInTheSameDirection()
    {
        var store = new LearnedStuck();
        void Fail(long at, float heading = 0) => store.Fail(132, Place, heading, StuckCause.NoHeadway, at);
        Fail(1);
        Fail(2);
        Fail(Week + 50);
        Fail(Week + 51, MathF.PI);
        var spots = store.For(132, Week + 51);
        Assert.Equal(2, spots.Length);
        Assert.Equal(2f, spots[0].X);
        Assert.False(spots[0].Repeated(Week + 51));
        Fail(Week + 52);
        Fail(Week + 53);
        Assert.True(store.For(132, Week + 53)[0].Repeated(Week + 53));
        Assert.Empty(store.For(132, Week * 3 + 54));
    }

    [Fact]
    public void OnlyGroundedHeadwayThroughTheSpotHealsOnceDuringATrip()
    {
        var store = new LearnedStuck();
        for (var at = 1; at <= 4; at++) store.Fail(132, Vector3.Zero, 0, StuckCause.NoHeadway, at);
        var pass = new StuckPass();
        bool Walk(float z, bool grounded = true, float x = 0) => pass.Observe(store, 132, new Vector3(x, 0, z), 10, grounded);
        Walk(2); Walk(0); Walk(-2);
        Walk(0.1f); Walk(0.15f); Walk(0.05f); Walk(0.1f);
        Assert.Equal(4, store.For(132, 10).Single().Count);
        Walk(-2); Walk(0, false); Walk(2);
        Walk(-2, false); Walk(-2, x: 2); Walk(2, x: 2);
        Assert.Equal(4, store.For(132, 10).Single().Count);
        Walk(-2); Walk(-0.1f); Walk(0.1f);
        Assert.True(Walk(2));
        Walk(-2); Walk(2);
        Assert.Equal(3, store.For(132, 10).Single().Count);
        pass.Reset();
        Walk(-2); Walk(2);
        Assert.False(store.For(132, 10).Single().Repeated(10));
    }

    [Fact]
    public void RestoringPreservesRecencyAndOnlyANewKnownPatchHalvesCountsAndLifetime()
    {
        using var folder = new TempFolder();
        var store = LearnedStuck.Load(folder.Path, "7.4", 10, out var warning);
        Assert.Null(warning);
        for (int t = 10; t <= 15; t++) store.Fail(132, Place, 0, StuckCause.BlockedWhereOpen, t, 13, StuckAttempt.Jump);
        Assert.True(store.TrySave(folder.Path, out warning), warning);
        Assert.False(store.Dirty);
        var unknownVersion = LearnedStuck.Load(folder.Path, "", 16, out warning);
        Assert.Null(warning);
        Assert.Equal(6, unknownVersion.For(132, 16).Single().Count);
        Assert.True(unknownVersion.TrySave(folder.Path, out _));

        var patched = LearnedStuck.Load(folder.Path, "7.5", 16, out warning);
        Assert.Null(warning);
        Assert.True(patched.Dirty);
        var spot = patched.For(132, 16).Single();
        Assert.Equal((3, 13u, StuckAttempt.Jump, 10L, 15L), (spot.Count, spot.Link, spot.Tried, spot.First, spot.Last));
        Assert.True(spot.Repeated(16));
        Assert.True(patched.TrySave(folder.Path, out _));
        var again = LearnedStuck.Load(folder.Path, "7.5", 17, out _);
        Assert.Equal(3, again.For(132, 17).Single().Count);
        Assert.Empty(again.For(132, 15 + Week));
    }

    [Fact]
    public void InvalidFileIsPreservedAndANewStoreCanBeSaved()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.Path, "{ trying");
        var store = LearnedStuck.Load(folder.Path, "7.5", 10, out var warning);
        Assert.NotNull(warning);
        Assert.Empty(store.For(132, 10));
        store.Fail(132, Place, 0, StuckCause.NoHeadway, 10);
        Assert.True(store.TrySave(folder.Path, out warning), warning);
        Assert.Equal("{ trying", File.ReadAllText(Directory.GetFiles(folder.Directory, "*.bad*").Single()));
        Assert.Single(LearnedStuck.Load(folder.Path, "7.5", 11, out _).For(132, 11));
    }

    [Fact]
    public void FullZonesAndFullStoresEvictTheOldestAndSnapshotsRemainIndependent()
    {
        var store = new LearnedStuck();
        for (var i = 0; i < 65; i++) store.Fail(1, new(i * 4, 0, 0), 0, StuckCause.NoHeadway, i);
        var firstZone = store.For(1, 65);
        Assert.Equal(64, firstZone.Length);
        Assert.Equal(1, firstZone.Min(s => s.Last));
        for (uint zone = 2; zone <= 9; zone++)
            for (var i = 0; i < 64; i++) store.Fail(zone, new(i * 4, 0, 0), 0, StuckCause.NoHeadway, 100 + zone);
        Assert.Empty(store.For(1, 120));
        Assert.Equal(512, Enumerable.Range(1, 9).Sum(z => store.For((uint)z, 120).Length));
        Assert.Equal(1, firstZone[0].Count);
        Assert.Equal(1, firstZone[0].Last);
    }

    [Fact]
    public void CausesLinksFloorsAndPassesRetainTheirIdentity()
    {
        var store = new LearnedStuck();
        Assert.False(store.Fail(1, Place, 0, StuckCause.SteeredElsewhere, 1));
        Assert.False(store.Fail(1, Place, float.NaN, StuckCause.NoHeadway, 1));
        Assert.False(store.Fail(1, new(float.MaxValue, 0, 0), 0, StuckCause.NoHeadway, 1));
        store.Fail(1, Place, 0, StuckCause.NoHeadway, 2);
        store.Fail(1, Place + new Vector3(1, 0, 0), 0, StuckCause.BlockedWhereOpen, 3);
        store.Fail(1, Place + new Vector3(0, 4, 0), 0, StuckCause.NoHeadway, 4);
        store.Fail(1, Place, 0, StuckCause.NoHeadway, 5, 7, StuckAttempt.Jump);
        Assert.Equal(3, store.For(1, 6).Length);
        var merged = store.For(1, 6).Single(s => s.Count == 2);
        Assert.Equal((2.5f, StuckCause.BlockedWhereOpen), (merged.X, merged.Cause));

        var pass = new StuckPass();
        pass.Observe(store, 1, Place - Vector3.UnitZ * 2, 6, true);
        Assert.True(pass.Observe(store, 1, Place + Vector3.UnitZ * 2, 6, true));
        Assert.All(store.For(1, 6), s => Assert.Equal(1, s.Count));
        Assert.Contains(store.For(1, 6), s => s.Link == 7);
    }

    [Fact]
    public void InvalidAndDuplicateRestoredRecordsCannotAddMoreCost()
    {
        using var folder = new TempFolder();
        const string entry = """{"x":2,"y":0,"z":5,"heading":0,"cause":"NoHeadway","count":1,"first":1,"last":1,"link":0,"tried":"StepAside"}""";
        var inactive = entry.Replace("NoHeadway", "SteeredElsewhere");
        var future = entry.Replace("\"last\":1", "\"last\":900");
        File.WriteAllText(folder.Path, """{"v":1,"gameVersion":"7.5","zones":{"132":[""" + string.Join(",", entry, entry, inactive, future) + "]}}");
        var store = LearnedStuck.Load(folder.Path, "7.5", 10, out var warning);
        Assert.NotNull(warning);
        Assert.Equal(1, store.For(132, 10).Single().Count);
        Assert.True(store.Dirty);
        Assert.True(store.TrySave(folder.Path, out _));
        var repaired = LearnedStuck.Load(folder.Path, "7.5", 10, out warning);
        Assert.Null(warning);
        Assert.False(repaired.Dirty);
        Assert.Equal(1, Assert.Single(repaired.For(132, 10)).Last);
    }

    [Fact]
    public void AFutureFormatIsLeftUntouchedAfterNewFailures()
    {
        using var folder = new TempFolder();
        const string newer = """{"v":2,"newData":true}""";
        File.WriteAllText(folder.Path, newer);
        var store = LearnedStuck.Load(folder.Path, "7.5", 10, out var warning);
        Assert.NotNull(warning);
        Assert.True(store.Fail(1, Place, 0, StuckCause.NoHeadway, 10));
        Assert.False(store.Dirty);
        Assert.False(store.TrySave(folder.Path, out warning));
        Assert.NotNull(warning);
        Assert.Equal(newer, File.ReadAllText(folder.Path));
    }

    [Fact]
    public async Task AWriterStillPreparingItsFileAtUnloadCannotOverwriteTheNextInstance()
    {
        using var folder = new TempFolder();
        var old = new LearnedStuck();
        old.Fail(132, Place, 0, StuckCause.NoHeadway, 1);
        Assert.True(old.TrySave(folder.Path, out _));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        // Its own thread, not the pool: under a busy parallel test run a pool task can start late. The limits only
        // bound a broken run.
        var writer = Task.Factory.StartNew(() => old.WriteAtomically(folder.Path, stream =>
        {
            stream.WriteByte(100);
            entered.SetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(60))) throw new TimeoutException();
        }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            old.Close();
            var current = LearnedStuck.Load(folder.Path, "", 2, out var warning);
            Assert.Null(warning);
            Assert.Single(current.For(132, 2));
            current.Fail(132, Place, 0, StuckCause.NoHeadway, 2);
            Assert.True(current.TrySave(folder.Path, out warning), warning);
        }
        finally
        {
            resume.Set();
            await writer.WaitAsync(TimeSpan.FromSeconds(30));
        }
        Assert.False(await writer);
        Assert.False(old.TrySave(folder.Path, out _));
        Assert.Equal(2, LearnedStuck.Load(folder.Path, "", 3, out _).For(132, 3).Single().Count);
        Assert.Empty(Directory.GetFiles(folder.Directory, "*.tmp"));
    }

    private sealed class TempFolder : IDisposable
    {
        public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("provenance-stuck-").FullName;
        public string Path => System.IO.Path.Combine(Directory, "learned_stuck.json");
        public void Dispose() => System.IO.Directory.Delete(Directory, true);
    }

    [Fact]
    public void Clock_rollback_preserves_the_spacing_of_observations_across_reload()
    {
        using var folder = new TempFolder();
        var store = LearnedStuck.Load(folder.Path, "7.5", 4 * Week, out _);
        foreach (var t in new[] { 2 * Week, 3 * Week, 3 * Week + 10 })
            store.Fail(132, Place, 0, StuckCause.NoHeadway, t);
        Assert.True(store.TrySave(folder.Path, out _));
        var now = 3 * Week;
        var restored = LearnedStuck.Load(folder.Path, "7.5", now, out var warning);
        Assert.Null(warning);
        Assert.True(restored.Dirty);
        Assert.True(restored.TrySave(folder.Path, out _));
        restored = LearnedStuck.Load(folder.Path, "7.5", now, out warning);
        var spot = Assert.Single(restored.For(132, now));
        Assert.False(restored.Dirty);
        Assert.Equal(now, spot.Last);
        Assert.Equal(2 * Week - 10, spot.First);
        Assert.False(spot.Repeated(now));
    }
}
