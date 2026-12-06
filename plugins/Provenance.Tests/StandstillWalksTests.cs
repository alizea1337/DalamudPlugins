using System.Numerics;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Walks Travel asks for again that end where they start (0.36.1 report: Foundation's aetheryte, range 6; the map's ground ends
/// 6.5 yalms from the crystal, the character stopped 6.15 across, and a walk of 0 yalms was asked for every 0.3 s for 16 s).
/// </summary>
public sealed class StandstillWalksTests
{
    // The report's spots: the crystal, where the character stood, and the ground the way ended on.
    private static readonly Vector3 Crystal = new(-63.98f, 11.15f, 43.99f);
    private static readonly Vector3 Stood = new(-64.88f, 8.11f, 50.07f);
    private const float Range = 6f, MaxRise = 5f;

    private static StandstillStep AfterWalks(StandstillWalks walks, int count, Vector3 me, Vector3 target)
    {
        for (var i = 0; i < count; i++)
        {
            var step = walks.Next(me, Crystal, target, Range, MaxRise);
            if (step != StandstillStep.Walk) return step;
            walks.Issued(me, Crystal, endedArrived: true);
        }
        return walks.Next(me, Crystal, target, Range, MaxRise);
    }

    [Fact]
    public void A_walk_that_keeps_ending_where_it_starts_just_outside_the_range_counts_as_there()
    {
        var walks = new StandstillWalks();

        Assert.Equal(StandstillStep.Arrive, AfterWalks(walks, 10, Stood, Crystal));
    }

    [Fact]
    public void It_decides_after_a_few_walks_not_after_seconds_of_them()
    {
        var walks = new StandstillWalks();
        var asked = 0;
        while (walks.Next(Stood, Crystal, Crystal, Range, MaxRise) == StandstillStep.Walk && asked < 50)
        {
            walks.Issued(Stood, Crystal, endedArrived: true);
            asked++;
        }

        Assert.InRange(asked, 1, StandstillWalks.Most + 1);
    }

    [Fact]
    public void Standing_still_well_outside_the_range_is_stuck_and_not_asked_again()
    {
        var walks = new StandstillWalks();
        var far = Crystal + new Vector3(0, -3f, 9f);

        Assert.Equal(StandstillStep.Stuck, AfterWalks(walks, 10, far, Crystal));
    }

    [Fact]
    public void A_walk_that_moves_the_character_keeps_walking()
    {
        var walks = new StandstillWalks();
        var me = Stood + new Vector3(0, 0, 8f);
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(StandstillStep.Walk, walks.Next(me, Crystal, Crystal, Range, MaxRise));
            walks.Issued(me, Crystal, endedArrived: true);
            me -= new Vector3(0, 0, 0.8f);
        }
    }

    [Fact]
    public void A_walk_that_ended_with_a_passing_failure_does_not_count_towards_the_decision()
    {
        // A map still being checked, a zone change: asked again, bounded by Travel's own watch, not decided here.
        var walks = new StandstillWalks();
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(StandstillStep.Walk, walks.Next(Stood, Crystal, Crystal, Range, MaxRise));
            walks.Issued(Stood, Crystal, endedArrived: false);
        }
    }

    [Fact]
    public void A_new_destination_starts_the_count_afresh()
    {
        var walks = new StandstillWalks();
        for (var i = 0; i < StandstillWalks.Most + 1; i++) walks.Issued(Stood, Crystal, endedArrived: true);
        var elsewhere = Crystal + new Vector3(20, 0, 0);

        Assert.Equal(StandstillStep.Walk, walks.Next(Stood, elsewhere, elsewhere, Range, MaxRise));
    }
}
