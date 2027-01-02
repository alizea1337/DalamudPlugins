using System;
using System.Numerics;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Timing;
using Xunit;

namespace Provenance.Tests;

public class AirCheckTests
{
    private static readonly Vector3 Spot = new(100, 0, 100);
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(10);

    private static Vector3 At(float x, float z) => new(x, 80, z);

    /// <summary>Two looks <see cref="AirCheck.Dwell"/> apart, as a node's absence has to hold: the second one's verdict.</summary>
    private static AirVerdict Held(AirCheck air, Vector3 me, TimeSpan? settled, TimeSpan? age)
    {
        air.Observe(me, false, settled, age);
        return air.Observe(me, false, settled + AirCheck.Dwell, age);
    }

    [Fact]
    public void Timed_landing_accepts_a_late_spawn_and_does_not_count_an_empty_opening_frame()
    {
        var now = DateTime.UnixEpoch;
        var check = new TimedLanding(Spot, now);
        for (int i = 0; i < 30; i++)
            Assert.Equal(SpotArrival.WaitForNode, check.Observe(now.AddSeconds(i), 4, Spot, true, false, TimeSpan.FromSeconds(i)));
        Assert.Equal(SpotArrival.Approach, check.Observe(now.AddSeconds(30), 4, Spot, true, true, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void A_landing_needs_continuous_observations_in_the_same_load_and_has_a_bound()
    {
        var now = DateTime.UnixEpoch;
        var check = new TimedLanding(Spot, now);
        var age = TimeSpan.FromMinutes(2);
        SpotArrival Look(int seconds, uint sequence = 1, bool ready = true)
            => check.Observe(now.AddSeconds(seconds), sequence, Spot, ready, false, age);
        for (var i = 0; i <= 4; i++) Assert.Equal(SpotArrival.WaitForNode, Look(i));
        Assert.Equal(SpotArrival.WaitForNode, Look(5, 2));
        Assert.Equal(SpotArrival.WaitForNode, Look(8, 2));
        for (var i = 9; i <= 12; i++) Assert.Equal(SpotArrival.WaitForNode, Look(i, 2));
        Assert.Equal(SpotArrival.Empty, Look(13, 2));
        Assert.Equal(SpotArrival.WaitForNode, Look(14, 2, false));
        Assert.Equal(SpotArrival.Unreachable, Look(60, 2, false));
    }

    [Theory]
    // Before the opening nothing is missed, wherever the visit stands.
    [InlineData(0, null, true, true, true)]
    [InlineData(0, null, false, false, true)]
    // The opening has come, but the visit hasn't looked yet, or the node may still be due.
    [InlineData(40, null, false, false, false)]
    [InlineData(5, 4, false, false, false)]
    [InlineData(28, 28, false, false, false)]
    [InlineData(40, 2, false, false, false)]
    // The round's last spot, or not.
    [InlineData(40, 4, false, false, true)]
    [InlineData(40, 4, true, false, false)]
    // Always up: no opening to wait for.
    [InlineData(null, 4, false, false, true)]
    // The sweep of a group that opens once ends its visit by itself.
    [InlineData(40, 4, false, true, false)]
    [InlineData(40, 4, true, true, false)]
    public void Other_work_may_take_over_only_when_no_node_is_missed_by_it(int? windowAge, int? landedFor, bool otherSpotsLeft, bool opensOnce, bool leaves)
    {
        static TimeSpan? Seconds(int? s) => s is { } value ? TimeSpan.FromSeconds(value) : null;
        Assert.Equal(leaves, TimedLanding.MayLeave(Seconds(windowAge), Seconds(landedFor), otherSpotsLeft, opensOnce));
    }

    [Fact]
    public void AVisibleNodeIsPresentWhateverElseIsTrue()
    {
        var air = new AirCheck([Spot]);
        Assert.Equal(AirVerdict.Present, air.Observe(At(110, 100), nodeSeen: true, null, null));
        Assert.Equal(AirVerdict.Present, air.Observe(At(900, 900), nodeSeen: true, Settled, TimeSpan.Zero));
    }

    [Fact]
    public void NoNodeWithinRangeOfTheOnePositionIsEmpty()
    {
        var air = new AirCheck([Spot]);
        Assert.Equal(AirVerdict.Empty, Held(air, At(120, 100), Settled, null));
    }

    [Fact]
    public void RangeIsHorizontalAndIgnoresHeight()
    {
        var air = new AirCheck([Spot]);
        Assert.Equal(AirVerdict.Empty, Held(air, new Vector3(100, 400, 130), Settled, null));
    }

    [Fact]
    public void NoNodeBeyondTheRangeSaysNothing()
    {
        var air = new AirCheck([Spot]);
        Assert.Equal(AirVerdict.Unknown, air.Observe(At(100 + AirCheck.Range + 1, 100), false, Settled, null));
        Assert.False(air.InRange(At(100 + AirCheck.Range + 1, 100)));
        Assert.True(air.InRange(At(100 + AirCheck.Range - 1, 100)));
    }

    [Fact]
    public void OneFrameWithoutTheNodeIsNotEnoughItMustHoldForTheDwell()
    {
        var air = new AirCheck([Spot]);
        Assert.Equal(AirVerdict.Unknown, air.Observe(At(110, 100), false, Settled, null));
        Assert.Equal(AirVerdict.Unknown, air.Observe(At(110, 100), false, Settled + AirCheck.Dwell - TimeSpan.FromMilliseconds(1), null));
        Assert.Equal(AirVerdict.Empty, air.Observe(At(110, 100), false, Settled + AirCheck.Dwell, null));
    }

    [Fact]
    public void AnyUnknownFrameOrASeenNodeStartsTheDwellOver()
    {
        foreach (var breaker in new Func<AirCheck, AirVerdict>[]
        {
            a => a.Observe(At(110, 100), false, null, null),
            a => a.Observe(At(110, 100), false, TimeSpan.FromSeconds(1), null),
            a => a.Observe(At(110, 100), false, Settled + TimeSpan.FromSeconds(1), TimeSpan.Zero),
            a => a.Observe(At(500, 500), false, Settled + TimeSpan.FromSeconds(1), null),
            a => a.Observe(At(110, 100), true, Settled + TimeSpan.FromSeconds(1), null),
        })
        {
            var air = new AirCheck([Spot]);
            air.Observe(At(110, 100), false, Settled, null);
            breaker(air);
            Assert.Equal(AirVerdict.Unknown, air.Observe(At(110, 100), false, Settled + AirCheck.Dwell, null));
            Assert.Equal(AirVerdict.Empty, air.Observe(At(110, 100), false, Settled + AirCheck.Dwell + AirCheck.Dwell, null));
        }
    }

    [Fact]
    public void SeveralPositionsAreEmptyOnlyOnceEachWasCovered()
    {
        var far = new Vector3(300, 0, 100);
        var air = new AirCheck([Spot, far]);
        Assert.Equal(AirVerdict.Unknown, air.Observe(At(110, 100), false, Settled, null));
        // Back out of both ranges: what was covered stays covered.
        Assert.Equal(AirVerdict.Unknown, air.Observe(At(200, 100), false, Settled, null));
        Assert.Equal(AirVerdict.Empty, Held(air, At(290, 100), Settled, null));
    }

    [Fact]
    public void SeveralPositionsInOneRangeAreCoveredTogether()
    {
        var air = new AirCheck([Spot, new Vector3(120, 0, 100)]);
        Assert.Equal(AirVerdict.Empty, Held(air, At(110, 100), Settled, null));
    }

    [Fact]
    public void ANodeSeenLaterIsPresentEvenAfterCoveringAPosition()
    {
        var air = new AirCheck([Spot, new Vector3(300, 0, 100)]);
        air.Observe(At(110, 100), false, Settled, null);
        Assert.Equal(AirVerdict.Present, air.Observe(At(250, 100), true, Settled, null));
    }

    [Fact]
    public void LoadingOrUnsettledTableIsUnknownAndCoversNothing()
    {
        var air = new AirCheck([Spot]);
        Assert.Equal(AirVerdict.Unknown, air.Observe(At(110, 100), false, null, null));
        Assert.Equal(AirVerdict.Unknown, air.Observe(At(110, 100), false, AirCheck.Settle - TimeSpan.FromMilliseconds(1), null));
        Assert.Equal(AirVerdict.Empty, Held(air, At(110, 100), AirCheck.Settle, null));
    }

    [Fact]
    public void ATimedNodeIsNotCalledEmptyBeforeItsWindowAndSpawnGrace()
    {
        var air = new AirCheck([Spot]);
        // Window closed (age zero) or only just opened.
        Assert.Equal(AirVerdict.Unknown, air.Observe(At(110, 100), false, Settled, TimeSpan.Zero));
        Assert.Equal(AirVerdict.Unknown, air.Observe(At(110, 100), false, Settled, AirCheck.SpawnGrace - TimeSpan.FromSeconds(1)));
        Assert.Equal(AirVerdict.Empty, Held(air, At(110, 100), Settled, AirCheck.SpawnGrace));
    }

    [Fact]
    public void SpawnGraceIsTenEorzeanMinutes()
        => Assert.Equal(10 * 175.0 / 60, AirCheck.SpawnGrace.TotalSeconds, 6);

    [Fact]
    public void WindowAgeCountsFromTheStartOfTheRunOfUpHours()
    {
        const uint mask = (1u << 8) | (1u << 9);
        // Eorzea hour 9.5 = 9.5 * 175 real seconds into a day; the window opened at hour 8.
        var now = DateTimeOffset.FromUnixTimeSeconds((long)(9.5 * 175) + 24 * 175 * 1000);
        var age = AirCheck.WindowAge(mask, now);
        Assert.NotNull(age);
        Assert.Equal(1.5 * 175, age!.Value.TotalSeconds, 0);
    }

    [Fact]
    public void WindowAgeIsZeroWhileClosedAndNullWithoutAWindow()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds((long)(3.5 * 175));
        Assert.Equal(TimeSpan.Zero, AirCheck.WindowAge(1u << 8, now));
        Assert.Null(AirCheck.WindowAge(Eorzea.AllHours, now));
    }

    [Fact]
    public void WindowAgeWrapsPastMidnight()
    {
        const uint mask = (1u << 23) | 1u;
        var now = DateTimeOffset.FromUnixTimeSeconds((long)(0.5 * 175) + 24 * 175 * 1000);
        Assert.Equal(1.5 * 175, AirCheck.WindowAge(mask, now)!.Value.TotalSeconds, 0);
    }

    [Fact]
    public void LandedSamplesAreRateLimited()
    {
        var limit = new SampleLimit(TimeSpan.FromSeconds(5));
        var t = DateTime.UnixEpoch;
        Assert.True(limit.Allow(t));
        Assert.False(limit.Allow(t.AddSeconds(4)));
        Assert.True(limit.Allow(t.AddSeconds(5)));
    }
}
