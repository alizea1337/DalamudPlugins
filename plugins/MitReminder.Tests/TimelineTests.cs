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
}
