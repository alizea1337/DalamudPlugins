namespace MitReminder.Tests;

public class ActSyncTests
{
    private static readonly EncounterData Data = EncounterData.For("M9S");
    private static readonly BossCast Voice = new(45956, 19167, 25, 0, 4700);
    private static readonly ActSignal Start = new(45956, 19167, 25, 400, 4700);
    private static readonly ActSignal Hit = new(45956, 19167, 25, 500);
    private static Timeline Opening()
    {
        var clock = new Timeline(Data.Phases, Data.Hits);
        clock.Begin(0);
        return clock;
    }

    [Fact]
    public void Fresh_ACT_start_accounts_for_delivery_lag_and_never_replaces_a_direct_observation()
    {
        var clock = Opening();
        Assert.Equal(new Position("P1", 5600, 25), clock.Update(5700, [], [Start]));
        Assert.True(clock.FromAct);
        Assert.Equal(5700, clock.Update(5800, [], [Start])?.TimeMs);
        Assert.Equal(5800, clock.Update(5900, [Voice with { ElapsedMs = 600 }])?.TimeMs);
        Assert.False(clock.FromAct);
        clock.Begin(0);
        Assert.Equal(5400, clock.Update(5700, [Voice with { ElapsedMs = 200 }], [Start])?.TimeMs);
        Assert.False(clock.FromAct);
        Assert.Equal(5500, clock.Update(5800, [], [Start])?.TimeMs);
        Assert.False(clock.FromAct);
    }

    [Fact]
    public void Invalid_ACT_cannot_set_an_origin_override_a_contradiction_or_resume_a_wipe()
    {
        foreach (var signal in new[] { Start with { AgeMs = 1501 }, Start with { AgeMs = -1 },
                     Start with { DurationMs = 1400 }, Start with { ActorId = 0 }, Start with { DataId = 9020 },
                     Start with { ActionId = 1 }, Start with { DurationMs = 0 }, Start with { DurationMs = -1 } })
            Assert.Null(Opening().Update(5700, [], [signal]));

        var clock = Opening();
        Assert.Null(clock.Update(5700, [], [Start, Start with { ActorId = 26 }]));
        Assert.Null(clock.Update(5700, [Voice with { DurationMs = 500 }], [Start]));
        Assert.Null(clock.Update(5800, [], [Start with { AgeMs = 500 }]));
        clock.Stop();
        Assert.Null(clock.Update(6000, [], [Start]));
        clock.Begin(10000);
        Assert.Null(clock.Update(15400, [], [Hit]));
        clock.Begin(0, late: true);
        Assert.Null(clock.Update(5700, [], [Start]));
    }

    [Fact]
    public void Action_effect_refines_only_a_known_phase_without_replaying_per_target_lines()
    {
        var clock = Opening();
        Assert.Null(clock.Update(10600, [], [Hit]));
        Assert.NotNull(clock.Update(5200, [Voice]));
        Assert.Equal(10700, clock.Update(11000, [], [Hit, Hit])?.TimeMs);
        Assert.True(clock.FromAct);
        Assert.Equal(10800, clock.Update(11100, [], [Hit])?.TimeMs);
        Assert.Equal("Killer Voice", clock.LastSignal);
        Assert.Equal(19167u, clock.ActorBase);
        Assert.Null(clock.Update(47000, [], [Hit]));
    }

    [Fact]
    public void Out_of_window_effects_a_different_actor_or_a_late_batch_do_not_move_the_clock()
    {
        foreach (var signal in new[] { Hit with { DataId = 9020 }, Hit with { AgeMs = 1501 },
                     Hit with { AgeMs = -1 }, Hit with { ActionId = 45940 }, Hit with { ActorId = 26 } })
        {
            var clock = Opening();
            clock.Update(5200, [Voice]);
            Assert.Equal(11000, clock.Update(11000, [], [signal])?.TimeMs);
            Assert.False(clock.FromAct);
        }
        var late = Opening();
        late.Update(5200, [Voice]);
        Assert.Equal(12400, late.Update(12400, [], [Hit])?.TimeMs);
        Assert.Null(late.Update(45000, [], [Hit]));
    }

    [Fact]
    public void Confirmed_helper_attacks_can_refine_phase_time_but_never_select_a_new_actor()
    {
        var clock = Opening();
        clock.Update(5200, [Voice]);
        clock.Update(70500, [new BossCast(45904, 19167, 25, 0, 4000)]);
        Assert.Equal(75900, clock.Update(75900, [], [new ActSignal(45928, 9020, 99, 600)])?.TimeMs);
        Assert.False(clock.FromAct); // Conditional Coffinfiller.
        var position = clock.Update(76000, [], [new ActSignal(45947, 9020, 99, 700)]);
        Assert.Equal(new Position("P1", 76200, 25), position);
        Assert.True(clock.FromAct);
        Assert.Equal(19167u, clock.ActorBase);
        Assert.Equal("Half Moon", clock.LastSignal);
        Assert.Equal(87900, clock.Update(88000, [new BossCast(45902, 19167, 25, 0, 4000)])?.TimeMs);
        Assert.False(clock.FromAct);
    }

    [Fact]
    public void A_confirmed_cast_cannot_be_advanced_by_a_contradictory_log_start()
    {
        var clock = Opening();
        clock.Update(5200, [Voice]);
        Assert.Equal(15500, clock.Update(15500, [], [new ActSignal(45914, 19167, 98, 350, 2700)])?.TimeMs);
        Assert.Equal(15650, clock.Update(16000, [], [new ActSignal(45914, 19167, 25, 350, 2700)])?.TimeMs);
        Assert.True(clock.FromAct);
        Assert.Null(clock.Update(16100, [new BossCast(45914, 19167, 27, 450, 2700)]));
    }

    [Fact]
    public void Reopening_an_unwatched_empty_plan_needs_new_evidence()
    {
        var raid = new Raid { WatchTimeline = true };
        raid.Observe(1321, 1069, "MCH", 100);
        raid.Confirm(new Saved(Guid.NewGuid(), Data.Template()), "R2", false, 2000);
        raid.Update(0, false, true, []);
        raid.Update(1000, true, true, []);
        raid.Update(6200, true, true, [Voice]);
        Assert.NotNull(raid.Position);
        raid.WatchTimeline = false;
        raid.Update(7300, true, true, []);
        Assert.Null(raid.Position);
        raid.WatchTimeline = true;
        raid.Update(10000, true, true, []);
        Assert.Null(raid.Position);
        raid.Update(11000, true, true, [], [Hit]);
        Assert.Null(raid.Position);
    }

    [Fact]
    public void An_ACT_event_can_never_arm_a_cue_when_skipped_dead_wiped_or_in_another_duty()
    {
        var raid = new Raid();
        raid.Observe(1321, 1069, "MCH", 100);
        var plan = new Saved(Guid.NewGuid(), Data.Template() with
        {
            Uses = [new Assignment("p1-b384-1", "R2", "Tactician", -3000)]
        });
        raid.Confirm(plan, "R2", false, 2000);
        raid.Update(0, false, true, []);
        raid.Update(1000, true, true, []);
        Assert.NotNull(raid.Update(6600, true, true, [], [Start]));
        Assert.True(raid.FromAct);
        Assert.Null(raid.Update(6700, true, false, [], [Start]));
        Assert.Null(raid.Update(6800, true, true, [], [Start]));
        raid.Wipe();
        Assert.Null(raid.Update(6900, true, true, [], [Start]));
        raid.Skip();
        Assert.Null(raid.Update(7000, true, true, [], [Start]));
        raid.Observe(1327, 1075, "MCH", 100);
        Assert.Null(raid.Update(7100, true, true, [], [Start]));
    }
}
