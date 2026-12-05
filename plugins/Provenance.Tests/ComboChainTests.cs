using System;
using Provenance.Core.Logic.Combat;
using Xunit;

namespace Provenance.Tests;

public class ComboChainTests
{
    // Machinist at 100: Split Shot -> Heated Split Shot, Slug Shot -> Heated Slug Shot, Clean Shot -> Heated Clean Shot.
    private static ComboStep[] Machinist(bool ready = true) =>
    [
        new(2866, 7411, 0, ready),
        new(2868, 7412, 7411, ready),
        new(2873, 7413, 7412, ready),
    ];

    [Fact]
    public void With_no_combo_the_opener_comes_first() => Assert.Equal(7411u, ComboChain.Next(Machinist(), 0));

    [Fact]
    public void Each_step_continues_the_one_before()
    {
        Assert.Equal(7412u, ComboChain.Next(Machinist(), 7411));
        Assert.Equal(7413u, ComboChain.Next(Machinist(), 7412));
    }

    [Fact]
    public void After_the_last_step_the_combo_starts_again() => Assert.Equal(7411u, ComboChain.Next(Machinist(), 7413));

    [Fact]
    public void A_combo_named_by_its_base_id_still_continues()
    {
        // The game reports the base action while the sheet names the upgrade (or the other way round).
        Assert.Equal(7412u, ComboChain.Next(Machinist(), 2866));
        ComboStep[] baseNamed = [new(2866, 7411, 0, true), new(2868, 7412, 2866, true)];
        Assert.Equal(7412u, ComboChain.Next(baseNamed, 7411));
    }

    [Fact]
    public void While_the_next_step_waits_for_the_cooldown_nothing_is_pressed()
    {
        ComboStep[] steps = [new(2866, 7411, 0, true), new(2868, 7412, 7411, false), new(2873, 7413, 7412, true)];
        Assert.Equal(0u, ComboChain.Next(steps, 7411));
    }

    [Fact]
    public void A_low_level_character_uses_the_steps_it_has()
    {
        ComboStep[] steps = [new(2866, 2866, 0, true), new(2868, 2868, 2866, true)];
        Assert.Equal(2868u, ComboChain.Next(steps, 2866));
        Assert.Equal(2866u, ComboChain.Next(steps, 2868));
    }

    [Theory]
    [InlineData(7411u, true, 0u, 99, 7411u)]
    [InlineData(0u, false, 7411u, 5, 7411u)]
    [InlineData(0u, false, 7411u, 40, 0u)]
    [InlineData(7412u, false, 7411u, 5, 7411u)]
    public void The_plugin_remembers_its_own_last_weaponskill_when_the_games_combo_doesnt_read(
        uint game, bool timer, uint own, int secondsSince, uint expected)
        => Assert.Equal(expected, ComboChain.Last(game, timer, own, TimeSpan.FromSeconds(secondsSince), TimeSpan.FromSeconds(30)));

    private static readonly DateTime T0 = new(2026, 12, 5, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_job_changes_only_after_five_seconds_out_of_combat()
    {
        var calm = new CombatCalm(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60));
        calm.Begin(T0);
        Assert.False(calm.Settled(true, T0.AddSeconds(1)));
        Assert.False(calm.Settled(false, T0.AddSeconds(2)));
        Assert.False(calm.Settled(false, T0.AddSeconds(6)));
        Assert.True(calm.Settled(false, T0.AddSeconds(7)));
    }

    [Fact]
    public void Combat_again_restarts_the_calm_time()
    {
        var calm = new CombatCalm(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60));
        calm.Begin(T0);
        Assert.False(calm.Settled(false, T0.AddSeconds(1)));
        Assert.False(calm.Settled(true, T0.AddSeconds(4)));
        Assert.False(calm.Settled(false, T0.AddSeconds(5)));
        Assert.False(calm.Settled(false, T0.AddSeconds(9)));
        Assert.True(calm.Settled(false, T0.AddSeconds(10)));
    }

    [Fact]
    public void The_wait_has_a_limit()
    {
        var calm = new CombatCalm(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60));
        calm.Begin(T0);
        Assert.False(calm.Settled(true, T0.AddSeconds(59)));
        Assert.True(calm.Settled(true, T0.AddSeconds(60)));
    }
}

public class MobPickTests
{
    [Fact]
    public void A_monster_near_the_character_counts_even_outside_the_saved_area()
    {
        var m = new MobSeen(true, false, false, FromSpot: 200, FromMe: 30);
        Assert.True(MobPick.Takes(m, radius: 10));
    }

    [Fact]
    public void A_monster_in_the_area_counts_even_far_from_the_character()
        => Assert.True(MobPick.Takes(new MobSeen(true, false, false, FromSpot: 40, FromMe: 90), radius: 10));

    [Fact]
    public void Busy_given_up_or_unattackable_monsters_dont_count()
    {
        Assert.False(MobPick.Takes(new MobSeen(true, true, false, 5, 5), 10));
        Assert.False(MobPick.Takes(new MobSeen(true, false, true, 5, 5), 10));
        Assert.False(MobPick.Takes(new MobSeen(false, false, false, 5, 5), 10));
    }

    [Fact]
    public void The_reason_counts_every_monster_seen()
    {
        MobSeen[] seen = [new(true, true, false, 5, 5), new(true, false, false, 300, 100), new(true, false, false, 300, 100), new(false, false, false, 5, 5)];
        Assert.Equal("4 seen: 1 in a fight, 2 too far from the spawn area, 1 not attackable", MobPick.Why(seen, 10));
        Assert.Equal("", MobPick.Why([], 10));
    }
}
