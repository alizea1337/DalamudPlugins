using System;
using Provenance.Core.Logic.Combat;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// A Hunting Log trip that finds nothing, by the hunter's own order: 25 seconds without a mark at an area, the respawn wait at the
/// last one, then the next area. It has to end as "not found" before the log's own limits end it with another reason.
/// </summary>
public sealed class HuntingSearchTests
{
    private const string NotFound = "not found", TooLong = "took too long", Fought = "fought to its end", Stalled = "kill count stopped changing";
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    /// <param name="way">Seconds between two areas.</param>
    /// <param name="creditAt">When a first kill is credited, at area <paramref name="creditSpot"/>; null: no mark is ever found.</param>
    /// <param name="markAt">When a mark is met after that, in seconds since the credit; its fight takes as long as the hunter lets one run.</param>
    /// <param name="backAt">When marks stand at the credited area again, in seconds since the credit; one is met once the hunt is there.</param>
    private static (string End, double SinceCredit) Search(int areas, double way, double? creditAt = null, int creditSpot = 0, double? markAt = null, double? backAt = null)
    {
        var credit = new HuntingCredit(0, 3, further: areas - 1);
        var spots = new HuntSpots(areas, HuntingPlan.Rounds(areas));
        spots.Counted(0);
        var deadline = credit.Deadline(Start);
        // Gear, the teleport and the ride from the aetheryte.
        var now = Start.AddSeconds(120);
        int kills = 0, fights = 0;
        var from = Start;
        if (creditAt is { } at)
        {
            for (var i = 0; i < creditSpot; i++) spots.NotFound();
            now = from = Start.AddSeconds(at);
            credit.Check(0, 0, now.AddSeconds(-20), engaged: true);
            kills = fights = 1;
        }
        var since = now;
        DateTimeOffset? fight = null;
        while (true)
        {
            var passed = (now - from).TotalSeconds;
            if (now >= deadline) return (TooLong, passed);
            var before = credit.Count;
            var state = credit.Check(kills, fights, now, engaged: fight != null);
            deadline = credit.Deadline(deadline, before, now);
            if (state == HuntingState.Stalled) return (Stalled, passed);
            spots.Counted(credit.Count);
            if (fight is { } begun)
            {
                if (now - begun >= HuntEngagement.Limit) return (Fought, passed);
            }
            else if (markAt <= passed || backAt <= passed && spots.Spot == creditSpot && now >= since) fight = now;
            else if ((now - since).TotalSeconds > 25 && !spots.WaitForRespawn(now.UtcDateTime))
            {
                if (!spots.NotFound()) return (NotFound, passed);
                since = now.AddSeconds(way);
            }
            now = now.AddSeconds(0.5);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void An_empty_search_ends_as_not_found_before_either_limit(int areas)
    {
        foreach (var way in new[] { 0.0, 20, 45 })
        {
            Assert.Equal(NotFound, Search(areas, way).End);
            // The first kill early in the trip, and so late that only what a credit leaves the trip counts.
            foreach (var creditAt in new[] { 140.0, 580 })
                for (var spot = 0; spot < areas; spot++)
                    Assert.Equal((areas, way, creditAt, spot, NotFound), (areas, way, creditAt, spot, Search(areas, way, creditAt, spot).End));
        }
    }

    [Theory]
    [InlineData(1, 100)]
    [InlineData(2, 250)]
    [InlineData(3, 320)]
    [InlineData(4, 390)]
    [InlineData(5, 460)]
    public void A_mark_met_at_the_end_of_the_search_is_fought_for_as_long_as_the_hunter_fights_one(int areas, double markAt)
    {
        foreach (var creditAt in new[] { 140.0, 580 })
            Assert.Equal((creditAt, Fought), (creditAt, Search(areas, 45, creditAt, 0, markAt).End));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Marks_back_at_the_area_that_gave_the_last_kill_are_met_again_once_the_others_were_empty(int areas)
    {
        foreach (var way in new[] { 0.0, 20, 45 })
            foreach (var creditAt in new[] { 140.0, 580 })
                for (var spot = 0; spot < areas; spot++)
                    Assert.Equal((areas, way, creditAt, spot, Fought), (areas, way, creditAt, spot, Search(areas, way, creditAt, spot, backAt: 60).End));
    }

    [Fact]
    public void Six_minutes_without_credit_never_end_a_fight_under_way_but_the_search_after_it()
    {
        var credit = new HuntingCredit(0, 3);
        credit.Check(0, 0, Start, engaged: true);
        Assert.Equal(HuntingState.Working, credit.Check(1, 1, Start));
        Assert.Equal(HuntingState.Working, credit.Check(1, 1, Start.AddSeconds(350), engaged: true));
        Assert.Equal(HuntingState.Working, credit.Check(1, 1, Start.AddSeconds(360), engaged: true));
        Assert.Equal(HuntingState.Working, credit.Check(1, 1, Start.AddSeconds(469), engaged: true));
        Assert.Equal(HuntingState.Stalled, credit.Check(1, 1, Start.AddSeconds(470)));
    }
}
