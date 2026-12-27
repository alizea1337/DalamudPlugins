namespace MitReminder.Tests;

public class TimelineTests
{
    internal static readonly Phase[] TwoPhases =
    [
        new("P1", "Confirmed pull", true,
            [new(10600, 0xB4D7, 0x4AFB, 5000), new(67000, 0xBEBD, 0x4AFB, 3000),
             new(102300, 0xB4D7, 0x4AFB, 5000)]),
        new("P2", "Start of phase two", true,
            [new(10200, 0xB528, 0x4B02, 5000)])
    ];
    internal static readonly BossCast Fixer = new(0xB4D7, 0x4AFB, 123, 0, 5000);
    internal static readonly BossCast Aflame = new(0xB528, 0x4B02, 124, 0, 5000);

    [Fact]
    public void Confirms_a_shifted_opening_from_the_actual_cast_then_bounds_prediction()
    {
        var clock = new Timeline(TwoPhases);
        clock.Begin(100000);
        Assert.Null(clock.Update(110600, []));
        var sync = clock.Update(111240, [Fixer with { ElapsedMs = 140 }]);
        Assert.Equal(new Position("P1", 10740, 123), sync);
        Assert.Equal(12600, clock.Update(113100, [])?.TimeMs);
        Assert.Equal(15600, clock.Update(116100, [])?.TimeMs);
        Assert.Null(clock.Update(160000, []));
        Assert.Equal(67000, clock.Update(167200, [new BossCast(0xBEBD, 0x4AFB, 123, 0, 3000)])?.TimeMs);
    }

    [Fact]
    public void A_wipe_restarts_at_the_checkpoint_without_replaying_phase_one()
    {
        var clock = new Timeline(TwoPhases);
        Assert.Null(clock.Update(10600, [Fixer]));
        clock.Begin(0);
        Assert.NotNull(clock.Update(10600, [Fixer]));
        clock.Stop();
        Assert.Null(clock.Update(12600, [Fixer]));
        clock.Begin(50000);
        Assert.Null(clock.Update(51000, []));
        Assert.Equal(new Position("P2", 10200, 124), clock.Update(60200, [Aflame]));
        Assert.Equal(12200, clock.Update(62200, [])?.TimeMs);
        Assert.Null(clock.Update(152300, [Fixer]));
    }

    [Fact]
    public void Missing_wrong_and_ambiguous_signals_cannot_start_a_timer()
    {
        var clock = new Timeline(TwoPhases);
        clock.Begin(0);
        Assert.Null(clock.Update(10600, [Fixer with { DataId = 123 }]));
        Assert.Null(clock.Update(10600, [Fixer with { DurationMs = 1000 }]));
        Assert.Null(clock.Update(10600, [Fixer with { ActorId = 0 }]));
        Assert.Null(clock.Update(10600, [Fixer, Aflame]));
        Assert.Null(clock.Update(12600, []));
        Assert.Null(clock.Update(50000, [Fixer]));
        Assert.Null(clock.Update(102300, [Fixer])); // No opening anchor and not unique.
    }

    [Fact]
    public void A_late_join_waits_for_a_unique_anchor_and_never_treats_a_repeat_as_the_opener()
    {
        var clock = new Timeline(TwoPhases);
        clock.Begin(0, late: true);
        Assert.Null(clock.Update(10600, [Fixer]));
        Assert.Null(clock.Update(20000, []));
        var one = new BossCast(0xBEBD, 0x4AFB, 123, 350, 3000);
        Assert.Equal(67350, clock.Update(40000, [one])?.TimeMs);
        Assert.Equal(102300, clock.Update(75000, [Fixer])?.TimeMs);
        clock.LoseSync();
        Assert.Null(clock.Update(75100, []));
        Assert.Null(clock.Update(75200, [Fixer with { ElapsedMs = 200 }]));
        Assert.Equal("P2", clock.Update(180000, [Aflame])?.Phase);
    }

    [Fact]
    public void A_known_cast_at_an_impossible_time_clears_the_prediction()
    {
        var clock = new Timeline(TwoPhases);
        clock.Begin(0);
        Assert.NotNull(clock.Update(10600, [Fixer]));
        Assert.Null(clock.Update(20000, [Fixer]));
        Assert.Null(clock.Update(20100, []));
        clock.Begin(30000);
        Assert.NotNull(clock.Update(40600, [Fixer]));
        Assert.Null(clock.Update(41200, [Fixer with { ActorId = 124, ElapsedMs = 600 }]));
    }

    [Fact]
    public void Only_the_expected_next_phase_can_advance_after_a_delayed_transition()
    {
        Phase[] three = [.. TwoPhases, new("P3", "Final phase", false, [new(0, 17, 18, 3000)])];
        var clock = new Timeline(three);
        clock.Begin(0);
        Assert.NotNull(clock.Update(10600, [Fixer]));
        Assert.Null(clock.Update(130000, [new BossCast(17, 18, 729, 0, 3000)]));
        Assert.Equal("P2", clock.Update(150000, [Aflame])?.Phase);
        Assert.Equal("P3", clock.Update(200000, [new BossCast(17, 18, 729, 0, 3000)])?.Phase);
    }

    [Fact]
    public void The_next_frame_of_a_rejected_cast_cannot_be_a_new_anchor()
    {
        var clock = new Timeline(TwoPhases);
        clock.Begin(0);
        Assert.NotNull(clock.Update(10600, [Fixer]));
        var impossible = new BossCast(0xBEBD, 0x4AFB, 123, 0, 3000);
        Assert.Null(clock.Update(18000, [impossible]));
        Assert.Null(clock.Update(18016, [impossible with { ElapsedMs = 16 }]));
        Assert.Null(clock.Update(18100, [impossible with { ElapsedMs = 90 }]));
        Assert.Null(clock.Update(22000, []));
        Assert.Equal(67000, clock.Update(67000, [impossible])?.TimeMs);
    }

    [Fact]
    public void A_new_actor_or_a_changed_action_during_an_observed_cast_clears_the_prediction()
    {
        var clock = new Timeline(TwoPhases);
        clock.Begin(0);
        Assert.NotNull(clock.Update(10600, [Fixer]));
        Assert.Null(clock.Update(12000, [Fixer with { ActionId = 999 }]));
        clock.Begin(0);
        Assert.NotNull(clock.Update(10600, [Fixer]));
        Assert.Null(clock.Update(67000, [new BossCast(0xBEBD, 0x4AFB, 125, 0, 3000)]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Two_known_bosses_can_cast_together_without_the_older_cast_rewinding_the_clock(bool reverse)
    {
        Phase[] phases = [new("P1", "Two bosses", true, [
            new(1000, 10, 1, 2000), new(6000, 11, 1, 4000), new(6300, 12, 2, 4000)])];
        var clock = new Timeline(phases);
        clock.Begin(0);
        Assert.NotNull(clock.Update(1000, [new BossCast(10, 1, 101, 0, 2000)]));
        var one = new BossCast(11, 1, 101, 0, 4000);
        var two = new BossCast(12, 2, 102, 0, 4000);
        Assert.NotNull(clock.Update(6000, [one]));
        for (int elapsed = 0; elapsed <= 3300; elapsed += 100)
        {
            var a = one with { ElapsedMs = elapsed + 300 };
            var b = two with { ElapsedMs = elapsed };
            var position = clock.Update(6300 + elapsed, reverse ? [b, a] : [a, b]);
            Assert.Equal(new Position("P1", 6300 + elapsed, 102), position);
        }
        Assert.Null(clock.Update(12000, [one]));
    }

    [Fact]
    public void Missing_the_opener_can_recover_at_a_later_measured_cast_in_the_same_checkpoint()
    {
        var clock = new Timeline(EncounterData.For("M9S").Phases);
        clock.Begin(2000);
        Assert.Null(clock.Update(16900, []));
        var hardcore = new BossCast(45914, 19167, 25, 300, 2700);
        Assert.Equal(new Position("P1", 15600, 25), clock.Update(17628, [hardcore]));
        Assert.Equal("Hardcore", clock.LastSignal);
        var stomp = new BossCast(45898, 19167, 25, 150, 3800);
        Assert.Equal(new Position("P1", 25650, 25), clock.Update(28150, [stomp]));
        Assert.Equal(30500, clock.Update(33000, [])?.TimeMs);
        clock.Begin(0);
        Assert.Null(clock.LastSignal);
        Assert.Null(clock.Update(22400, [hardcore]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ravensbeak_needs_a_phase_even_when_the_other_occurrences_are_only_known_hits(bool viaAct)
    {
        var data = EncounterData.For("UCOB");
        var clock = new Timeline(data.Phases, data.Hits);
        Position? Ravensbeak() => viaAct
            ? clock.Update(128500, [], [new ActSignal(9910, 8161, 42, 100, 4000)])
            : clock.Update(128500, [new BossCast(9910, 8161, 42, 100, 4000)]);

        clock.Begin(0, late: true);
        Assert.Null(Ravensbeak()); // Also listed in P4, with no reliable cast time there.
        clock.Begin(0, late: true);
        Assert.Equal("P2", clock.Update(27200, [new BossCast(9922, 8161, 42, 0, 3000)])?.Phase);
        Assert.Equal(new Position("P2", 128500, 42), Ravensbeak());
    }
}
