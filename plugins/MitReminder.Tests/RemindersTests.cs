namespace MitReminder.Tests;

public class RemindersTests
{
    private static ReminderQueue Queue(string job = "DRG", string slot = "M1") =>
        new(Planner.Check(Exchange.Read(ExchangeTests.Example()), slot, job, 100), slot, 2000);

    [Fact]
    public void The_fixer_has_a_single_bounded_warning_and_cannot_reappear_after_expiry()
    {
        var clock = new Timeline(EncounterData.For("M12S").Phases);
        var queue = Queue();
        clock.Begin(0);
        Assert.Null(queue.Next(clock.Update(10200, [])));
        var warning = queue.Next(clock.Update(10200, [TimelineTests.Fixer]))!.Value;
        Assert.Equal(7549u, warning.Skill.Id);
        Assert.Equal(123u, warning.Actor);
        Assert.Equal(2000, warning.RemainingMs);
        Assert.Equal(0, queue.Next(clock.Update(12200, []))?.RemainingMs);
        Assert.NotNull(queue.Next(clock.Update(14199, [])));
        Assert.Null(queue.Next(clock.Update(14200, [])));
        Assert.Null(queue.Next(new Position("P1", 14000, 123)));
    }

    [Fact]
    public void Own_use_loss_of_sync_and_late_join_cannot_replay_a_warning()
    {
        var queue = Queue();
        var now = new Position("P1", 10700, 123);
        Assert.NotNull(queue.Next(now));
        static Availability Use(Notice n, uint ownAction) =>
            n.Skill.Id == ownAction ? Availability.Used : Availability.Ready;
        Assert.NotNull(queue.Next(now, cue => Use(cue, 7560)));
        Assert.Null(queue.Next(now, cue => Use(cue, 7549)));
        Assert.Null(queue.Next(now));
        queue.Reset();
        Assert.NotNull(queue.Next(now));
        Assert.Null(queue.Next(null));
        Assert.Null(queue.Next(now));
        queue.Reset();
        Assert.Null(queue.Next(now with { TimeMs = 13000 }));
        Assert.Null(queue.Next(now));
        Assert.Null(Queue("RDM").Next(now));
        Assert.Null(Queue("RDM", "R2").Next(now));
        Assert.Equal(7560u, Queue("RDM", "R2").Next(new Position("P2", 10200, 124))?.Skill.Id);
    }

    [Fact]
    public void The_pull_uses_its_own_snapshot_and_a_covered_hit_never_cues_a_second_press()
    {
        var plan = Exchange.Read(ExchangeTests.Example());
        var queue = new ReminderQueue(Planner.Check(plan, "M2", "SAM", 100), "M2", 2000);
        plan.Uses.Clear();
        Assert.NotNull(queue.Next(new Position("P1", 94000, 123)));
        Assert.Null(queue.Next(new Position("P1", 105300, 123)));
    }

    [Theory]
    [InlineData("preparation", "Rampart", "WAR", -4000, 0)]
    [InlineData("custom", "Rampart", "WAR", 0, 1)]
    [InlineData("custom", "Feint", "DRG", 0, 1)]
    [InlineData("raidwide", "Feint", "DRG", -500, 0)]
    [InlineData("raidwide", "Hallowed Ground", "PLD", -3000, 0)]
    public void Unknown_preparations_and_unchecked_actions_never_show(string kind, string action, string job, int offset, int count)
    {
        var plan = Exchange.Read(ExchangeTests.Example()) with
        {
            Events = [new("a", "P1", kind == "preparation" ? 0 : 5000, "A", kind)],
            Uses = [new("a", "MT", action, offset)]
        };
        var queue = new ReminderQueue(Planner.Check(plan, "MT", job, 100), "MT", 2000);
        Assert.Equal(count == 1, queue.Next(new Position("P1", 3000, 123)) != null);
        Assert.Null(queue.Next(new Position("P1", 6000, 123)));
    }

    [Fact]
    public void Enemy_cues_require_the_expected_damage_source_and_never_promote_uncertain_helpers()
    {
        var data = EncounterData.For("M12S");
        var plan = Exchange.Read(ExchangeTests.Example());
        var first = Planner.Check(plan)[0];
        Assert.True(data.CanBind(first, 0x4AFB));
        Assert.False(data.CanBind(first, 0x4B02));
        Assert.False(data.CanBind(Planner.Check(plan)[1], 0x4AFB));
        Assert.False(data.CanBind(first with { Hit = first.Hit with { Id = "missing", Name = "Unknown" } }, 0x4AFB));
        Assert.True(data.CanBind(first with { Hit = first.Hit with { Id = "different-id" } }, 0x4AFB));
        Assert.Equal(1195u, first.Skill!.StatusId);
        Assert.Equal("RDM", Actions.Job(35));
        Assert.Null(Actions.Job(1));
    }

    [Fact]
    public void Same_action_must_be_an_own_fresh_effect_to_consume_the_reminder()
    {
        var observer = new EffectObserver();
        Assert.False(observer.Applied(123, 7549, 1195, 1, 123, 14f));
        Assert.False(observer.Applied(123, 7549, 1195, 1, 123, 13f));
        Assert.False(observer.Applied(123, 7549, 1195, 1, 999, 15f));
        Assert.True(observer.Applied(123, 7549, 1195, 1, 123, 14.8f));
        Assert.False(observer.Applied(123, 7549, 1195, 2, 123, 14f));
        observer.Reset();
        Assert.False(observer.Applied(123, 7549, 1195, 2, 123, 14f));
    }

    [Fact]
    public void Zero_lead_uses_the_first_frame_across_the_press_but_never_catches_up_a_missed_press()
    {
        var plan = Planner.Check(Exchange.Read(ExchangeTests.Example()), "M1", "DRG", 100);
        var queue = new ReminderQueue(plan, "M1", 0);
        var now = new Position("P1", 12192, 123);
        Assert.Null(queue.Next(now));
        Assert.Equal(0, queue.Next(now with { TimeMs = 12209 })?.RemainingMs);
        queue.Reset();
        Assert.Null(queue.Next(now with { TimeMs = 12209 }));
        queue.Reset();
        Assert.Null(queue.Next(now));
        Assert.Null(queue.Next(now with { TimeMs = 13600 }));
        queue.Reset();
        Assert.Null(queue.Next(now));
        Assert.Null(queue.Next(null));
        Assert.Null(queue.Next(now with { TimeMs = 12209 }));
    }

    [Fact]
    public void Editing_a_known_id_cannot_turn_an_unrelated_or_uncertain_hit_into_a_live_enemy_target()
    {
        var plan = Exchange.Read(ExchangeTests.Example());
        var row = Planner.Check(plan)[0];
        var data = EncounterData.For("M12S");
        Assert.False(data.CanBind(row with { Hit = row.Hit with { AtMs = 120000 } }, 0x4AFB));
        Assert.False(data.CanBind(row with { Hit = row.Hit with { Kind = "custom" } }, 0x4AFB));
        plan.Uses[0] = row.Use with { Covers = ["p1-stack-1"] };
        Assert.False(data.CanBind(Planner.Check(plan)[0], 0x4AFB));
    }

    private static ReminderQueue RedMageQueue()
    {
        var plan = Exchange.Read(ExchangeTests.Example()) with
        {
            Uses = [new("p1-fixer-1", "R2", "Addle", -4000), new("p1-fixer-1", "R2", "Magick Barrier", -2000)]
        };
        return new ReminderQueue(Planner.Check(plan, "R2", "RDM", 100), "R2", 2000);
    }

    [Fact]
    public void Missing_Addle_target_does_not_hide_Magick_Barrier_for_the_same_hit()
    {
        var queue = RedMageQueue();
        static Availability Ready(Notice n) => n.Skill.Name == "Addle" ? Availability.Unavailable : Availability.Ready;
        Assert.Null(queue.Next(new Position("P1", 10200, 12), Ready));
        var next = queue.Next(new Position("P1", 11300, 12), Ready);
        Assert.Equal("Magick Barrier", next?.Skill.Name);
        Assert.Equal(1900, next?.RemainingMs);
        Assert.Equal("Magick Barrier", queue.Next(new Position("P1", 11400, 12))?.Skill.Name);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_hidden_button_cannot_claim_a_cue_or_reappear_after_the_press(bool frame, bool buttonTime)
    {
        var queue = RedMageQueue();
        var settings = new Display(frame, buttonTime);
        Rect[] visible = [new(new(10, 10), new(50, 50))];
        Rect[] addle = [];
        Availability Check(Notice cue) =>
            Hotbar.CanShow(settings, cue.Skill.Name == "Addle" ? addle : visible, new(1920, 1080))
                ? Availability.Ready : Availability.Unavailable;

        Assert.Null(queue.Next(new Position("P1", 10200, 12), Check));
        addle = [new(new(-10, 10), new(30, 50))];
        Assert.Null(queue.Next(new Position("P1", 11190, 12), Check));
        Assert.Equal("Magick Barrier", queue.Next(new Position("P1", 11210, 12), Check)?.Skill.Name);
        addle = visible;
        Assert.Equal("Magick Barrier", queue.Next(new Position("P1", 13000, 12), Check)?.Skill.Name);

        queue.Reset();
        addle = [];
        settings = new Display(false, false, Popup: true);
        Assert.Equal("Addle", queue.Next(new Position("P1", 10200, 12), Check)?.Skill.Name);
        Assert.False(Hotbar.CanShow(new Display(false, false), visible, new(1920, 1080)));
    }

    [Fact]
    public void An_unavailable_target_can_recover_before_display_but_cannot_replay_a_finished_cue()
    {
        var queue = Queue();
        var now = new Position("P1", 10500, 12);
        Assert.Null(queue.Next(now, _ => Availability.Unavailable));
        Assert.NotNull(queue.Next(now with { TimeMs = 10800 }, _ => Availability.Ready));
        Assert.Null(queue.Next(now with { TimeMs = 10900 }, _ => Availability.Unavailable));
        Assert.Null(queue.Next(now with { TimeMs = 11000 }));
    }

    [Fact]
    public void Casting_keeps_the_countdown_but_defers_press_now_until_the_cast_finishes()
    {
        var queue = Queue();
        var start = new Position("P1", 10500, 12);
        Assert.NotNull(queue.Next(start));
        Assert.Equal(1200, queue.Next(start with { TimeMs = 11000 }, _ => Availability.Casting)?.RemainingMs);
        Assert.Null(queue.Next(start with { TimeMs = 12200 }, _ => Availability.Casting));
        Assert.Equal(0, queue.Next(start with { TimeMs = 12500 }, _ => Availability.Ready)?.RemainingMs);
        Assert.Null(queue.Next(start with { TimeMs = 12600 }, _ => Availability.Used));
        Assert.Null(queue.Next(start with { TimeMs = 12700 }));
    }

    [Fact]
    public void Casting_across_the_deadline_cannot_replay_an_expired_cue_or_hide_a_later_one()
    {
        var queue = RedMageQueue();
        var start = new Position("P1", 10200, 12);
        Assert.Equal("Addle", queue.Next(start, _ => Availability.Casting)?.Skill.Name);
        Assert.Equal("Magick Barrier", queue.Next(start with { TimeMs = 11300 }, _ => Availability.Casting)?.Skill.Name);
        Assert.Null(queue.Next(start with { TimeMs = 13300 }, _ => Availability.Casting));
        Assert.Null(queue.Next(start with { TimeMs = 14200 }));
        queue.Reset();
        Assert.Null(queue.Next(start with { TimeMs = 13300 }, _ => Availability.Casting));
        Assert.Null(queue.Next(start with { TimeMs = 13500 }));
    }

    [Fact]
    public void Readiness_lookups_are_bounded_per_update_even_with_many_due_rows()
    {
        var row = Planner.Check(Exchange.Read(ExchangeTests.Example()), "M1", "DRG", 100)[0];
        var queue = new ReminderQueue(Enumerable.Repeat(row, 30).ToArray(), "M1", 2000);
        int checks = 0;
        Assert.Null(queue.Next(new Position("P1", 11000, 50), _ =>
        {
            checks++;
            return Availability.Unavailable;
        }));
        Assert.Equal(8, checks);
        Assert.NotNull(queue.Next(new Position("P1", 11020, 50)));
    }
}
