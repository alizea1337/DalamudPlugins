namespace MitReminder.Tests;

public class RaidTests
{
    [Fact]
    public void Helpers_do_not_crowd_out_an_anchor_or_hide_a_contradictory_cast()
    {
        var raid = new Raid();
        raid.Observe(1327, 1075, "DRG", 100);
        raid.Confirm(new Saved(Guid.NewGuid(), Exchange.Read(ExchangeTests.Example())), "M1", false, 2000);
        raid.Update(0, false, true, []);
        raid.Update(1000, true, true, []);
        Span<BossCast> casts = stackalloc BossCast[16];
        int count = 0;
        var fixer = TimelineTests.Fixer;
        for (uint i = 1; i <= 20; i++)
        {
            Assert.True(raid.TryCollectCast(fixer with { DataId = 9999, ActorId = i }, casts, ref count));
            Assert.True(raid.TryCollectCast(fixer with { ActionId = 1, ActorId = i }, casts, ref count));
        }
        Assert.True(raid.TryCollectCast(fixer, casts, ref count));
        Assert.Equal(1, count);
        Assert.NotNull(raid.Update(11200, true, true, casts[..count]));
        count = 0;
        Assert.True(raid.TryCollectCast(fixer with { ActionId = 1 }, casts, ref count));
        Assert.Equal(1, count);
        Assert.Null(raid.Update(11300, true, true, casts[..count]));
        Assert.Null(raid.Position);
        count = 0;
        Assert.True(raid.TryCollectCast(fixer with { ActionId = 1 }, casts, ref count));
        Assert.Equal(0, count);
    }

    [Fact]
    public void Too_many_relevant_casts_still_signal_overflow()
    {
        var raid = new Raid();
        raid.Observe(1327, 1075, "DRG", 100);
        Span<BossCast> casts = stackalloc BossCast[1];
        int count = 0;
        Assert.True(raid.TryCollectCast(TimelineTests.Fixer, casts, ref count));
        Assert.True(raid.TryCollectCast(new(1, 2, 3, 0, 1000), casts, ref count));
        Assert.False(raid.TryCollectCast(TimelineTests.Aflame, casts, ref count));
        Assert.Equal(1, count);
        Assert.Equal(TimelineTests.Fixer, casts[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dying_before_the_pull_still_allows_the_next_living_idle_frame_to_arm_the_opener(bool ready)
    {
        var raid = new Raid();
        raid.Observe(1327, 1075, "DRG", 100);
        raid.Confirm(new Saved(Guid.NewGuid(), Exchange.Read(ExchangeTests.Example())), "M1", false, 2000);
        if (ready)
            raid.Update(0, false, true, []);
        raid.Update(1000, false, false, []);
        raid.Update(5000, false, true, []);
        raid.Update(6000, true, true, []);
        var notice = raid.Update(16200, true, true, [TimelineTests.Fixer]);
        Assert.Equal("Feint", notice?.Skill.Name);
    }

    [Fact]
    public void Dying_while_idle_invalidates_a_ready_clock_until_a_living_idle_frame()
    {
        var raid = new Raid();
        raid.Observe(1327, 1075, "DRG", 100);
        raid.Confirm(new Saved(Guid.NewGuid(), Exchange.Read(ExchangeTests.Example())), "M1", false, 2000);
        raid.Update(0, false, true, []);
        raid.Update(500, false, false, []);
        raid.Update(1000, true, true, []);
        Assert.Null(raid.Update(11200, true, true, [TimelineTests.Fixer]));
        Assert.Null(raid.Position);
    }

    [Fact]
    public void Role_wipe_death_late_entry_and_departure_follow_separate_lifetimes()
    {
        var raid = new Raid();
        var plan = new Saved(Guid.NewGuid(), Exchange.Read(ExchangeTests.Example()));
        Assert.True(raid.Observe(1327, 1075, "DRG", 100));
        Assert.False(raid.Observe(1327, 1075, "DRG", 100));
        Assert.Null(raid.Update(0, false, true, []));
        Assert.Null(raid.Update(1000, true, true, []));
        Assert.Null(raid.Update(11600, true, true, [TimelineTests.Fixer]));
        raid.Confirm(plan, "M1", false, 2000);
        Assert.Null(raid.Update(11700, true, true, [TimelineTests.Fixer]));
        raid.Wipe();
        Assert.Null(raid.Update(12000, true, true, [TimelineTests.Fixer]));
        Assert.Null(raid.Update(13000, false, true, []));
        Assert.Null(raid.Update(14000, true, true, []));
        Assert.NotNull(raid.Update(24600, true, true, [TimelineTests.Fixer]));
        Assert.Null(raid.Update(24700, true, false, []));
        Assert.Null(raid.Update(24800, true, true, [TimelineTests.Fixer]));
        Assert.False(raid.Visit.AwaitingRole);
        Assert.Equal("M1", raid.Visit.Slot);
        raid.Leave();
        Assert.True(raid.Observe(1327, 1075, "RDM", 100));
        Assert.True(raid.Visit.AwaitingRole);
        raid.Confirm(plan, "M1", false, 2000);
        Assert.True(raid.Visit.FakeMelee);
        raid.Update(30000, false, true, []);
        raid.Update(31000, true, true, []);
        Assert.Null(raid.Update(41600, true, true, [TimelineTests.Fixer]));
        Assert.True(raid.Observe(1327, 1075, "DRG", 100));
        Assert.Null(raid.Visit.Slot);
        Assert.False(raid.Observe(1326, 1074, "DRG", 100));
        Assert.Null(raid.Visit.Fight);
    }

    [Fact]
    public void Changing_slot_or_skipping_stops_the_current_notice()
    {
        var raid = new Raid();
        var plan = new Saved(Guid.NewGuid(), Exchange.Read(ExchangeTests.Example()));
        raid.Observe(1327, 1075, "DRG", 100);
        raid.Confirm(plan, "M1", false, 2000);
        raid.Update(0, false, true, []);
        raid.Update(1000, true, true, []);
        Assert.NotNull(raid.Update(11600, true, true, [TimelineTests.Fixer]));
        raid.Confirm(plan, "M2", false, 2000);
        Assert.Null(raid.Update(11700, true, true, []));
        raid.Skip();
        Assert.Null(raid.Update(11800, true, true, []));
        Assert.Null(raid.Visit.Slot);
    }

    [Fact]
    public void No_scan_for_an_empty_position_and_the_confirmed_actor_matches_the_anchor()
    {
        var raid = new Raid();
        var group = new Saved(Guid.NewGuid(), Exchange.Read(ExchangeTests.Example()));
        raid.Observe(1327, 1075, "DRG", 100);
        raid.Confirm(group, "H1", false, 2000);
        Assert.False(raid.Tracking);
        raid.Confirm(group, "M1", false, 2000);
        Assert.True(raid.Tracking);
        Assert.False(raid.MatchesActor(123, 0x4AFB));
        raid.Update(0, false, true, []);
        raid.Update(1000, true, true, []);
        Assert.NotNull(raid.Update(11600, true, true, [TimelineTests.Fixer]));
        Assert.True(raid.MatchesActor(123, 0x4AFB));
        Assert.False(raid.MatchesActor(123, 0x4B02));
        Assert.False(raid.MatchesActor(124, 0x4AFB));
        raid.Suspend();
        Assert.False(raid.MatchesActor(123, 0x4AFB));
    }

    [Fact]
    public void No_enemy_notice_for_unknown_helper_source_even_if_the_time_is_known()
    {
        var raid = new Raid();
        raid.Observe(1327, 1075, "SAM", 100);
        var plan = Exchange.Read(ExchangeTests.Example());
        raid.Confirm(new Saved(Guid.NewGuid(), plan), "M2", false, 2000);
        Assert.False(raid.Tracking);
        Assert.True(Planner.Check(plan)[1].Active);
    }

    [Fact]
    public void Following_an_empty_role_shows_the_clock_without_enabling_a_reminder()
    {
        var raid = new Raid();
        raid.Observe(1321, 1069, "MCH", 100);
        raid.WatchTimeline = true;
        Assert.False(raid.Tracking);
        raid.Confirm(new Saved(Guid.NewGuid(), EncounterData.For("M9S").Template()), "R2", false, 2000);
        Assert.True(raid.Tracking);
        raid.Update(1000, false, true, []);
        raid.Update(2000, true, true, []);
        Assert.Null(raid.Update(7200, true, true, [new BossCast(45956, 19167, 11, 0, 4700)]));
        Assert.Equal("Killer Voice", raid.LastSignal);
        Assert.Equal(new Position("P1", 5200, 11), raid.Position);
        Assert.Null(raid.Update(43000, true, true, []));
        Assert.Null(raid.Position);
        Assert.NotNull(raid.LastSignal);
        raid.Wipe();
        Assert.Null(raid.LastSignal);
        Assert.False(raid.Tracking);
        raid.Update(50000, false, true, []);
        Assert.True(raid.Tracking);
        raid.WatchTimeline = false;
        Assert.False(raid.Tracking);
        raid.Skip();
        raid.WatchTimeline = true;
        Assert.False(raid.Tracking);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Losing_combat_without_a_duty_reset_never_rearms_the_first_Fixer(bool alive, bool viaAct)
    {
        var raid = new Raid { WatchTimeline = true };
        raid.Observe(1327, 1075, "DRG", 100);
        raid.Confirm(new Saved(Guid.NewGuid(), Exchange.Read(ExchangeTests.Example())), "M1", false, 2000);
        raid.Update(0, false, true, []);
        raid.Update(1000, true, true, []);
        Assert.NotNull(raid.Update(11200, true, true, [TimelineTests.Fixer]));
        Assert.Null(raid.Update(16500, true, true, []));
        raid.WatchTimeline = false;
        Assert.False(raid.Tracking);

        raid.Update(90000, false, alive, []);
        raid.Update(92000, false, true, []);
        Assert.False(raid.Tracking);
        raid.WatchTimeline = true;
        raid.Update(92900, true, true, []);
        if (viaAct)
            Assert.Null(raid.Update(103300, true, true, [], [new ActSignal(46295, 19195, 123, 200, 5000)]));
        else
            Assert.Null(raid.Update(103100, true, true, [TimelineTests.Fixer]));
        Assert.Null(raid.Position);
        // A distinct cast can recover the same pull. Only a duty reset may reopen its first use.
        raid.Update(117500, true, true, [new BossCast(48830, 19195, 123, 0, 3000)]);
        Assert.Equal(116500, raid.Position?.TimeMs);
        raid.Wipe();
        raid.Update(118000, false, true, []);
        raid.Update(120000, true, true, []);
        Assert.NotNull(raid.Update(130200, true, true, [TimelineTests.Fixer]));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void Missing_the_pull_cannot_relabel_the_second_Slipstream_as_the_opener(bool viaAct, bool suspended)
    {
        var raid = new Raid();
        raid.Observe(777, 539, "MCH", 70);
        var plan = EncounterData.For("UWU").Template() with
        {
            Uses = [new Assignment("p1-2b42-1", "R2", "Tactician", -4400)]
        };
        raid.Confirm(new Saved(Guid.NewGuid(), plan), "R2", false, 2000);
        Notice? Slipstream(long at) => viaAct
            ? raid.Update(at + 200, true, true, [], [new ActSignal(11091, 8722, 123, 200, 2500)])
            : raid.Update(at, true, true, [new BossCast(11091, 8722, 123, 0, 2500)]);

        // Either a reported suspension or a long gap with no framework callbacks.
        raid.Update(suspended ? 16900 : 0, false, true, []);
        if (suspended)
            raid.Suspend();
        raid.Update(17000, true, true, []);
        Assert.Null(Slipstream(22200));
        Assert.Null(raid.Position);
        Assert.Null(raid.Update(38800, true, true, [new BossCast(11092, 8722, 123, 0, 3000)]));
        Assert.Equal(38800, raid.Position?.TimeMs);

        raid.Wipe();
        raid.Suspend();
        Assert.Null(Slipstream(42500));
        Assert.False(raid.Tracking);
        raid.Update(45000, false, true, []);
        raid.Suspend();
        raid.Update(47500, false, true, []);
        raid.Update(50000, true, true, []);
        Assert.Equal("Tactician", Slipstream(55200)?.Skill.Name);

        raid.Wipe();
        raid.Update(60000, false, true, []);
        raid.Update(62501, true, true, []);
        Assert.Null(Slipstream(67701));
        Assert.Null(raid.Position);
    }
}
