using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Planning;
using Xunit;

namespace Provenance.Tests;

public class DeliveryTourTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;
    private static readonly Vector3 Here = Vector3.Zero;
    private static readonly Vector3 Crystal = new(100, 0, 0);
    private static readonly TripTimeModel Times = TripTimeModel.Starting with { TeleportSeconds = 8 };
    private static TourArrival Entry(uint zone) => new([new TeleportOption(zone, "crystal", Crystal, 100)], Times);
    private static Task<IReadOnlyList<float?>?> Answer(params float?[] values)
        => Task.FromResult<IReadOnlyList<float?>?>(values);

    [Fact]
    public void Pins_without_heights_use_travel_estimates_without_claiming_unreachable_ground()
    {
        TourStop[] stops = [new(1, new(400, 0, 0), KnownHeight: false), new(1, new(30, 55, 0))];
        using var tour = new VisitTour(stops, 1, Here, Now, Entry, (_, _, _) =>
            throw new InvalidOperationException("Never request map paths from an assumed floor"));
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal([1, 0], result.Order);
        Assert.Empty(result.Blocked);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void If_the_tour_is_incomplete_prefer_a_reachable_first_leg_without_dropping_an_unaffordable_one(bool local, bool pinned)
    {
        TourStop[] stops = [new(1, new(400, 0, 0)), new(local ? 1u : 2u, new(30, 0, 0))];
        const float never = float.PositiveInfinity;
        using var tour = new VisitTour(stops, 1, Here, Now, zone => Entry(zone) with { Spendable = 0 },
            (stop, _, _) => stop.At.X == 400
                ? (local ? Answer(never, 5, never) : Answer(never, 5))
                : (local ? Answer(2, never, never) : Answer(2)), keepPriority: pinned);
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(pinned ? new[] { 0, 1 } : new[] { 1, 0 }, result.Order);
        Assert.Empty(result.Blocked);
    }

    [Fact]
    public void A_tour_answer_is_only_for_the_same_territory_and_start_position()
    {
        using var tour = new VisitTour([new(1, Crystal)], 1, Here, Now, Entry, (_, _, _) => Answer(12, 8));
        Assert.True(tour.StartsAt(1, new(2, 0, 0)));
        Assert.False(tour.StartsAt(2, Here));
        Assert.False(tour.StartsAt(1, new(2.1f, 0, 0)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Missing_maps_still_compare_travel_time_and_keep_known_dead_ends(bool partial)
    {
        TourStop[] stops = [new(1, new(900, 0, 0)), new(1, new(45, 0, 0)), new(1, new(10, 0, 0))];
        using var tour = new VisitTour(stops, 1, Here, Now, _ => new([], Times), (stop, _, _) =>
            partial && stop.At.X == 10 ? Answer(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity) : null);
        Assert.True(tour.TryFinish(Now, out var result));
        if (partial)
        {
            Assert.Equal([2], result.Blocked);
            Assert.Equal([1, 0, 2], result.Order);
        }
        else
        {
            Assert.Empty(result.Blocked);
            Assert.Equal([2, 1, 0], result.Order);
        }
    }

    [Theory]
    [InlineData(17, 100, false, 0)] // 40 - (17 + 3) is the same 20 second saving required on the real trip.
    [InlineData(18, 100, false, 1)]
    [InlineData(17, 99, false, 1)]
    [InlineData(17, 0, true, 0)]
    public void Local_legs_require_a_real_saving_and_an_affordable_shortcut(float load, int left, bool ticket, int first)
    {
        TourStop[] stops = [new(1, new(550, 0, 0)), new(1, new(350, 0, 0))];
        var times = Times with { InZoneTeleportSeconds = load };
        using var tour = new VisitTour(stops, 1, Here, Now,
            zone => new([new TeleportOption(zone, "crystal", new Vector3(520, 0, 0), 100, ticket)], times, Spendable: left),
            (stop, _, _) => stop.At.X == 550 ? Answer(40, 3, 20) : Answer(30, 17, 20));
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(first, result.Order[0]);
    }

    [Theory]
    [InlineData(true, false, 90, false, 1)]
    [InlineData(false, false, 90, false, 1)]
    [InlineData(true, true, 90, false, 0)]
    [InlineData(true, false, 100, false, 0)]
    [InlineData(true, false, null, false, 0)]
    [InlineData(true, false, 90, true, 0)]
    [InlineData(false, false, 90, true, 0)]
    public void An_unaffordable_zone_can_wait_behind_a_trip_that_can_be_paid_for(
        bool mapped, bool ticket, int? gil, bool pinned, int first)
    {
        TourStop[] stops = [new(2, Vector3.UnitX), new(3, Vector3.UnitZ)];
        using var tour = new VisitTour(stops, 1, Here, Now, zone =>
            new([new TeleportOption(zone, "crystal", mapped ? Crystal : null, zone == 2 ? 100 : 20, ticket)], Times, GilInBags: gil),
            (stop, _, _) => stop.Zone == 2 ? Answer(1) : Answer(60), keepPriority: pinned);
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal([first, 1 - first], result.Order);
        Assert.Empty(result.Blocked);
    }

    [Theory]
    [InlineData(90, 1)]
    [InlineData(100, 0)]
    public void Entering_a_zone_uses_the_affordable_arrival_if_one_exists(int gil, int first)
    {
        TourStop[] stops = [new(2, Vector3.UnitX), new(3, Vector3.UnitZ)];
        using var tour = new VisitTour(stops, 1, Here, Now,
            zone => new([new TeleportOption(1, "fast", Crystal, 100), new(2, "slow", Crystal * 2, 20)], Times, GilInBags: gil),
            (stop, _, _) => stop.Zone == 2 ? Answer(2, 23) : Answer(12, 12));
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(first, result.Order[0]);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void A_missing_crystal_path_cannot_compete_as_a_measured_shortcut(bool mapped, int first)
    {
        TourStop[] stops = [new(1, new(400, 0, 0)), new(1, new(200, 0, 0))];
        using var tour = new VisitTour(stops, 1, Here, Now,
            zone => new([new TeleportOption(zone, "crystal", new Vector3(300, 0, 0), 0)], Times),
            (stop, _, _) => stop.At.X == 400 ? Answer(55, mapped ? 10 : null, 20) : Answer(25, 10, 20));
        Assert.True(tour.TryFinish(Now, out var result));
        // A mapped 55 s beats the saving threshold. With no crystal path the trip compares two straight estimates instead.
        Assert.Equal(first, result.Order[0]);
    }

    [Fact]
    public void KeepTheCurrentZoneFirstThenCompareWholeVisitsIncludingDirectedLegs()
    {
        TourStop[] stops = [new(1, new(1, 0, 0)), new(2, new(2, 0, 0)), new(2, new(3, 0, 0)), new(3, new(4, 0, 0))];
        using var tour = new VisitTour(stops, 1, Here, Now, Entry, (stop, from, _) =>
        {
            Assert.Equal(stop.Zone == 1 ? Here : Crystal, from[0]);
            return stop.At.X switch
            {
                1 => Answer(60, 50),
                2 => Answer(1, 3),
                3 => Answer(2, 40),
                _ => Answer(4)
            };
        });
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(new[] { 0, 3, 2, 1 }, result.Order);
        Assert.Empty(result.Blocked);
    }

    [Fact]
    public void AnIndirectOrMissingMapIsUnknownAndOnlyAllBlockedApproachesWarn()
    {
        TourStop[] stops = [new(2, Vector3.UnitX), new(3, Vector3.UnitY), new(4, Vector3.UnitZ)];
        using var tour = new VisitTour(stops, 1, Here, Now,
            zone => zone == 4 ? new TourArrival([], Times) : Entry(zone),
            (stop, _, _) => stop.Zone == 2 ? Answer(float.PositiveInfinity) : Answer((float?)null));
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(new[] { 0 }, result.Blocked);
        Assert.Equal(new[] { 1, 2, 0 }, result.Order);
    }

    [Theory]
    [InlineData(12f, false)]
    [InlineData(float.PositiveInfinity, true)]
    public void SingleLocalClientMayStillBeReachedFromAnUnlockedCrystal(float fromCrystal, bool blocked)
    {
        using var tour = new VisitTour([new(1, Vector3.UnitX)], 1, Here, Now, Entry, (_, starts, _) =>
        {
            Assert.Equal(new[] { Here, Crystal }, starts);
            return Answer(float.PositiveInfinity, fromCrystal);
        });
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(blocked ? new[] { 0 } : Array.Empty<int>(), result.Blocked);
        Assert.Equal(new[] { 0 }, result.Order);
    }

    [Fact]
    public void ASharedTimeoutNeverHoldsTheTourOrCallsAMissingAnswerBlocked()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<float?>?>();
        CancellationToken token = default;
        using var tour = new VisitTour([new(2, Vector3.UnitX), new(3, Vector3.UnitY)], 1, Here, Now, Entry,
            (_, _, cancel) => { token = cancel; return pending.Task; });
        Assert.False(tour.TryFinish(Now, out _));
        Assert.True(tour.TryFinish(Now.AddSeconds(2), out var result));
        Assert.Equal(new[] { 0, 1 }, result.Order);
        Assert.Empty(result.Blocked);
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public void TitlePrioritySurvivesEvenWhenTheSecondClientIsCloser()
    {
        TourStop[] stops = [new(2, Vector3.UnitX), new(1, Vector3.UnitZ)];
        using var tour = new VisitTour(stops, 1, Here, Now, Entry,
            (stop, _, _) => stop.Zone == 2 ? Answer(80) : Answer(1, 2), keepPriority: true);
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(new[] { 0, 1 }, result.Order);
    }

    [Fact]
    public void CompareTheActualCrystalChoiceIncludingTheCheaperWithinFiveSecondsRule()
    {
        TourStop[] stops = [new(2, Vector3.UnitX), new(3, Vector3.UnitZ)];
        using var tour = new VisitTour(stops, 1, Here, Now,
            zone => new TourArrival([new(1, "near", Crystal, 900), new(2, "cheap", Crystal * 2, 20)], Times),
            (stop, _, _) => stop.Zone == 2 ? Answer(1, 6) : Answer(float.PositiveInfinity, 4));
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(new[] { 1, 0 }, result.Order);
        Assert.Empty(result.Blocked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADisconnectedPairCannotReachItselfButAnUnknownEntryStaysPossible(bool unknown)
    {
        TourStop[] stops = [new(2, Vector3.UnitX), new(2, Vector3.UnitY)];
        using var tour = new VisitTour(stops, 1, Here, Now, Entry, (stop, _, _) =>
            Answer(unknown && stop.At == Vector3.UnitY ? null : float.PositiveInfinity, 5));
        Assert.True(tour.TryFinish(Now, out var result));
        Assert.Equal(unknown ? Array.Empty<int>() : new[] { 0, 1 }, result.Blocked);
    }
}
