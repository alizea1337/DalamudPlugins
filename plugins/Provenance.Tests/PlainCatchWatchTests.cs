using Provenance.Core.Logic.Fishing;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Fish caught for aetherial reduction must come in as collectables: a normal one can't be reduced and never counts
/// towards the order. The fisher watches the bags for them coming in as normal fish anyway: the first time it checks
/// Collector's Glove before casting again, the second time in a row it gives that fish up rather than fish on for nothing,
/// and every normal one this run caught is handed to the by-catch clean-up. A normal fish counts once it is still there a
/// look later, so one the game turns into a collectable at its question is no normal catch.
/// </summary>
public class PlainCatchWatchTests
{
    private const uint Palate = 46249;

    [Fact]
    public void A_collectable_catch_is_fine()
    {
        var w = new PlainCatchWatch();
        w.Watch(Palate, plain: 0, collectables: 0);
        Assert.Equal(new PlainCatchObservation(0, 1, PlainCatchStep.None), w.Observe(Palate, plain: 0, collectables: 1));
        Assert.False(w.GaveUp(Palate));
    }

    [Fact]
    public void The_first_normal_catch_checks_the_glove_and_the_second_gives_the_fish_up()
    {
        var w = new PlainCatchWatch();
        w.Watch(Palate, plain: 3, collectables: 0); // the player's own normal ones stay out of it
        Assert.Equal(PlainCatchStep.None, w.Observe(Palate, 3, 0).Step);
        Assert.Equal(new PlainCatchObservation(0, 0, PlainCatchStep.None), w.Observe(Palate, 4, 0)); // seen, not yet sure
        Assert.Equal(new PlainCatchObservation(1, 0, PlainCatchStep.CheckGlove), w.Observe(Palate, 4, 0));
        Assert.False(w.GaveUp(Palate));
        w.Observe(Palate, 5, 0);
        Assert.Equal(new PlainCatchObservation(1, 0, PlainCatchStep.GiveUp), w.Observe(Palate, 5, 0));
        Assert.True(w.GaveUp(Palate));
        Assert.Equal(2, w.Plain(Palate));
        // Given up once: more normal ones are counted for the clean-up, nothing more to decide.
        w.Observe(Palate, 6, 0);
        Assert.Equal(new PlainCatchObservation(1, 0, PlainCatchStep.None), w.Observe(Palate, 6, 0));
        Assert.Equal(3, w.Plain(Palate));
    }

    [Fact]
    public void A_normal_fish_turned_into_a_collectable_at_the_question_is_no_normal_catch()
    {
        var w = new PlainCatchWatch();
        w.Watch(Palate, 0, 0);
        w.Observe(Palate, 1, 0);
        Assert.Equal(new PlainCatchObservation(0, 1, PlainCatchStep.None), w.Observe(Palate, 0, 1));
        Assert.Equal(0, w.Plain(Palate));
    }

    [Fact]
    public void Two_normal_ones_landing_together_give_the_fish_up_at_once()
    {
        var w = new PlainCatchWatch();
        w.Watch(Palate, 0, 0);
        w.Observe(Palate, 2, 0);
        Assert.Equal(new PlainCatchObservation(2, 0, PlainCatchStep.GiveUp), w.Observe(Palate, 2, 0));
    }

    [Fact]
    public void A_collectable_after_a_normal_one_shows_the_glove_works_and_starts_the_count_again()
    {
        var w = new PlainCatchWatch();
        w.Watch(Palate, 0, 0);
        w.Observe(Palate, 1, 0);
        Assert.Equal(PlainCatchStep.CheckGlove, w.Observe(Palate, 1, 0).Step);
        Assert.Equal(PlainCatchStep.None, w.Observe(Palate, 1, 1).Step);
        w.Observe(Palate, 2, 1);
        Assert.Equal(PlainCatchStep.CheckGlove, w.Observe(Palate, 2, 1).Step);
        Assert.False(w.GaveUp(Palate));
        Assert.Equal(2, w.Plain(Palate));
    }

    [Fact]
    public void Fish_leaving_the_bags_are_not_catches_and_the_count_goes_on_from_there()
    {
        var w = new PlainCatchWatch();
        w.Watch(Palate, plain: 5, collectables: 4);
        // Reduced (collectables gone) and thrown away (normal ones gone): nothing came in.
        Assert.Equal(new PlainCatchObservation(0, 0, PlainCatchStep.None), w.Observe(Palate, 2, 0));
        w.Observe(Palate, 3, 0);
        Assert.Equal(new PlainCatchObservation(1, 0, PlainCatchStep.CheckGlove), w.Observe(Palate, 3, 0));
    }

    [Fact]
    public void A_normal_fish_used_as_bait_right_away_was_still_a_normal_catch()
    {
        var w = new PlainCatchWatch();
        w.Watch(Palate, 0, 0);
        w.Observe(Palate, 1, 0);
        Assert.Equal(new PlainCatchObservation(1, 0, PlainCatchStep.CheckGlove), w.Observe(Palate, 0, 0));
    }

    [Fact]
    public void A_fish_not_watched_is_left_alone_and_watching_again_keeps_the_count()
    {
        var w = new PlainCatchWatch();
        Assert.Equal(new PlainCatchObservation(0, 0, PlainCatchStep.None), w.Observe(Palate, 9, 9));
        w.Watch(Palate, 0, 0);
        w.Observe(Palate, 1, 0);
        w.Observe(Palate, 1, 0);
        w.Watch(Palate, 1, 0); // the next session for the same fish
        w.Observe(Palate, 2, 0);
        Assert.Equal(PlainCatchStep.GiveUp, w.Observe(Palate, 2, 0).Step);
        Assert.Contains(Palate, w.Watched);
        w.Clear();
        Assert.Empty(w.Watched);
        Assert.False(w.GaveUp(Palate));
    }
}
