namespace MitReminder.Tests;

public class EncountersTests
{
    [Fact]
    public void Losing_sync_in_Garuda_can_recover_at_Titan_only_on_a_unique_live_cast()
    {
        var data = EncounterData.For("UWU");
        var clock = new Timeline(data.Phases, data.Hits);
        clock.Begin(0);
        Assert.Equal("P1", clock.Update(5200, [new BossCast(11091, 8722, 41, 0, 2500)])?.Phase);
        clock.LoseSync();
        Assert.Null(clock.Update(165000, [new BossCast(11103, 8730, 55, 0, 3000)]));
        Assert.Null(clock.Update(249900, [], [new ActSignal(11517, 8727, 42, 0, 3000)]));
        Assert.Equal(new Position("P3", 0, 42), clock.Update(250000, [new BossCast(11517, 8727, 42, 0, 3000)]));
        clock.LoseSync();
        Assert.Null(clock.Update(270000, [new BossCast(11091, 8722, 41, 0, 2500)]));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void The_final_DSR_knights_casts_share_a_clock_but_keep_their_own_events(bool faithFirst, bool stagger)
    {
        var data = EncounterData.For("DSR");
        var clock = new Timeline(data.Phases, data.Hits);
        var holy = new BossCast(25300, 12601, 11, 0, 4000);
        var faith = new BossCast(25308, 12602, 12, 0, 4000);
        clock.Begin(0);
        Assert.NotNull(clock.Update(5500, [holy]));
        var first = faithFirst ? faith : holy;
        var second = faithFirst ? holy : faith;
        if (stagger)
        {
            clock.Update(129584, [first]);
            first = first with { ElapsedMs = 16 };
        }
        var position = clock.Update(129600, [first, second]);
        Assert.Equal(new Position("P1", stagger && !faithFirst ? 129616 : 129600, 11), position);
        Assert.Equal(12601u, clock.ActorBase);
        Assert.Equal("P1", clock.Update(129700, [faith with { ElapsedMs = 100 }])?.Phase);
        var template = data.Template();
        Assert.Equal(2, template.Events.Count(e => e.Phase == "P1" && e.AtMs == 129600 && e.Kind == "cast"));
        Assert.Equal(2, template.Events.Count(e => e.Phase == "P1" && e.AtMs == 133600 && e.Kind != "cast"));
    }

    [Theory]
    [InlineData("M9S", 1, 0xB384, 5200)]
    [InlineData("M10S", 1, 0xB5B6, 9200)]
    [InlineData("M11S", 1, 0xB406, 5200)]
    [InlineData("M12S", 2, 0xB4D7, 10200)]
    [InlineData("UCOB", 5, 9898, 11200)]
    [InlineData("UWU", 5, 0x2B53, 5200)]
    [InlineData("TEA", 4, 18470, 15500)]
    [InlineData("DSR", 7, 0x62D4, 5500)]
    [InlineData("TOP", 6, 0x7B03, 10500)]
    [InlineData("FRU", 5, 0x9CD0, 7500)]
    [InlineData("DMU", 5, 0xC403, 10200)]
    public void The_catalogue_has_distinct_editable_events_and_a_cast_entry_for_each_phase(
        string fight, int count, uint action, int at)
    {
        var data = EncounterData.For(fight);
        Assert.Equal(count, data.Phases.Length);
        var plan = data.Template();
        var copy = Exchange.Read(Exchange.Write(plan));
        Assert.Equal(fight, copy.Fight);
        Assert.Empty(copy.Uses);
        Assert.Equal(action, data.Phases[0].Anchors[0].ActionId);
        Assert.Equal(at, data.Phases[0].Anchors[0].AtMs);
        Assert.Equal(data.Hits.Select(h => h.Branch).OfType<string>().Distinct().Order(),
            (data.BranchGroups ?? []).SelectMany(group => group).Order());
        Assert.All(copy.Events.Where(e => e.Branch != null), e => Assert.NotEmpty(data.Choice(e.Branch!)));
        foreach (var phase in data.Phases)
        {
            Assert.NotEmpty(phase.Anchors);
            Assert.Contains(copy.Events, e => e.Phase == phase.Id && e.Kind == "cast");
            Assert.Contains(copy.Events, e => e.Phase == phase.Id && e.Kind != "cast");
            Assert.All(phase.Anchors, a => Assert.True(a.DurationMs > 0 && a.DataId != 0 && a.ActionId != 0));
        }

        copy.Events.Clear();
        Assert.NotEmpty(data.Template().Events);
    }

    [Fact]
    public void Magic_aoe_buster_is_separate_from_physical_stomp_and_simultaneous_events_are_not_merged()
    {
        var m9 = EncounterData.For("M9S").Template();
        Assert.Contains(m9.Events, h => h.Name == "Hardcore" && h.DamageType == "magical" && h.Kind == "tankbuster" && h.Area == "aoe");
        Assert.Contains(m9.Events, h => h.Name == "Vamp Stomp" && h.DamageType == "physical");
        var m12 = EncounterData.For("M12S").Template();
        foreach (var hit in Exchange.Read(ExchangeTests.Example()).Events)
            Assert.Contains(hit, m12.Events);
    }

    [Fact]
    public void Replays_each_ordered_transition_and_all_opener_variants_in_the_eleven_duties()
    {
        foreach (var fight in Encounter.All)
        {
            var data = EncounterData.For(fight.Code);
            var timeline = new Timeline(data.Phases);
            long start = 123456;
            timeline.Begin(start);
            foreach (var phase in data.Phases)
            {
                foreach (var time in phase.Anchors.GroupBy(a => a.AtMs))
                {
                    var anchor = time.First();
                    var cast = new BossCast(anchor.ActionId, anchor.DataId, anchor.DataId + 567, 150, anchor.DurationMs);
                    var current = timeline.Update(start + anchor.AtMs + 150, [cast]);
                    Assert.True(current == new Position(phase.Id, anchor.AtMs + 150, cast.ActorId),
                        $"{fight.Code} {phase.Id} {anchor.Id} at {anchor.AtMs}, got {current}");
                }

                // Leave less than the shortest repeat interval. A missed opener is tested separately.
                start += phase.Anchors[^1].AtMs + 30000;
            }

            foreach (var phase in data.Phases.Where(p => p.Checkpoint))
                foreach (var anchor in phase.Anchors.Where(a => a.AtMs == phase.Anchors[0].AtMs))
                {
                    timeline.Stop();
                    timeline.Begin(start);
                    Assert.Null(timeline.Update(start, []));
                    var cast = new BossCast(anchor.ActionId, anchor.DataId, 987, 0, anchor.DurationMs);
                    Assert.Equal(phase.Id, timeline.Update(start + anchor.AtMs, [cast])?.Phase);
                }
        }
    }

    [Fact]
    public void P2_opening_cannot_override_a_live_P1_or_rewind_from_late_join()
    {
        var clock = new Timeline(EncounterData.For("M12S").Phases);
        clock.Begin(0);
        Assert.NotNull(clock.Update(10600, [TimelineTests.Fixer]));
        Assert.Null(clock.Update(20500, [TimelineTests.Aflame]));
        clock.Begin(0, late: true);
        Assert.Null(clock.Update(10200, [TimelineTests.Aflame]));
    }

    [Fact]
    public void The_M9S_pair_keeps_both_damage_symbols_separate_from_the_cast()
    {
        var rows = new Editor(EncounterData.For("M9S").Template()).Rows;
        var marker = Assert.Single(rows, r => r.Hit.Name == "Half Moon · Cast" && r.Hit.AtMs == 70500);
        Assert.Equal(DamageIcon.None, marker.Icon);
        var end = Assert.Single(rows, r => r.Hit.Name == "Half Moon · End" && r.Hit.AtMs == 74800);
        Assert.Equal(DamageIcon.None, end.Icon);
        foreach (var time in new[] { 75500, 78500, 92800, 95800, 110200, 113200, 120400, 123400 })
        {
            var pair = rows.Where(r => r.Hit.AtMs == time).ToArray();
            Assert.Collection(pair,
                sword =>
                {
                    Assert.Equal("Coffinfiller", sword.Hit.Name);
                    Assert.Equal(DamageIcon.Sword, sword.Icon);
                    Assert.NotNull(sword.Hit.Branch);
                },
                wand =>
                {
                    Assert.Equal("Half Moon", wand.Hit.Name);
                    Assert.Equal(DamageIcon.Wand, wand.Icon);
                });
        }
    }

    [Fact]
    public void M9S_measured_cast_sequence_keeps_sync_through_the_first_two_Half_Moons()
    {
        var data = EncounterData.For("M9S");
        var clock = new Timeline(data.Phases);
        clock.Begin(0);
        // Observed channel lengths exclude the short delay before the action resolves.
        (int Start, uint Action, int Duration, int Expected)[] sequence =
        [
            (5187, 45956, 4700, 5200), (15328, 45914, 2700, 15300), (25485, 45898, 3800, 25500),
            (41735, 45917, 3500, 41700), (55094, 45875, 4700, 55000),
            (70469, 45904, 4000, 70500), (87907, 45904, 4000, 87900)
        ];
        foreach (var step in sequence)
        {
            var sync = clock.Update(step.Start + 125, [new BossCast(step.Action, 19167, 45, 125, step.Duration)]);
            Assert.Equal(new Position("P1", step.Expected + 125, 45), sync);
        }
        Assert.InRange(clock.Update(92829, [])!.Value.TimeMs, 92700, 92900);
        Assert.Contains(data.Hits, h => h.Name == "Hardcore" && h.ActionId == 45951 && h.AtMs == 20300);
        Assert.Contains(data.Hits, h => h.Name == "Vamp Stomp" && h.ActionId == 45940 && h.AtMs == 30500);
    }

    [Fact]
    public void Individual_gaps_are_measured_without_shifting_the_rest_of_a_phase()
    {
        var garuda = EncounterData.For("UWU").Phases[0];
        Assert.Equal(22200, garuda.Anchors[1].AtMs);
        Assert.Contains(garuda.Anchors, a => a.AtMs == 73800 && a.ActionId == 11093);
        var shockwaves = EncounterData.For("M11S").Hits.Where(h => h.ActionId == 46141);
        Assert.Equal([342700, 344300, 345800], shockwaves.Select(h => h.AtMs));
        var m12 = EncounterData.For("M12S");
        Assert.Equal([40500, 43500, 46500, 49500], m12.Hits.Where(h => h.ActionId == 46230).Select(h => h.AtMs));
        Assert.Equal(2, m12.Hits.Count(h => h.Phase == "P1" && h.AtMs == 97100));
    }

    [Fact]
    public void The_repeat_in_Strength_of_the_Ward_cannot_be_mistaken_for_the_checkpoint()
    {
        var clock = new Timeline(EncounterData.For("DSR").Phases);
        var mercy = new BossCast(25544, 12604, 55, 0, 2700);
        clock.Begin(0, late: true);
        Assert.Null(clock.Update(44576, [mercy]));
        clock.Begin(0);
        Assert.Equal("P2", clock.Update(8918, [mercy])?.Phase);
        Assert.NotNull(clock.Update(25850, [new BossCast(25555, 12604, 55, 0, 3700)]));
        Assert.Equal(new Position("P2", 44400, 55), clock.Update(44576, [mercy]));
        Assert.NotNull(clock.Update(52894, [new BossCast(25550, 12604, 55, 0, 4400)]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Paired_Divers_Dare_stays_on_the_primary_boss_in_either_object_order(bool reverse)
    {
        var data = EncounterData.For("M10S");
        var clock = new Timeline(data.Phases);
        var red = new BossCast(46520, 19287, 30, 0, 4700);
        var blue = new BossCast(46521, 19288, 31, 0, 4700);
        clock.Begin(0, late: true);
        Assert.Null(clock.Update(224400, [blue]));
        clock.Begin(0);
        clock.Update(9200, [new BossCast(46518, 19287, 30, 0, 4700)]);
        Assert.Equal(138600, clock.Update(138620, [blue])?.TimeMs);
        foreach (int time in new[] { 224400, 316200, 395100, 448300 })
        {
            if (reverse)
                clock.Update(time - 63, [blue]);
            var second = blue with { ElapsedMs = reverse ? 63 : 0 };
            var position = clock.Update(time, reverse ? [second, red] : [red, second]);
            Assert.Equal(new Position("P1", time, 30), position);
            Assert.Equal(19287u, clock.ActorBase);
            Assert.Single(data.Template().Events, e => e.AtMs == time && e.Name == "Divers' Dare · Cast");
        }
    }

    [Theory]
    [InlineData("M10S", 46518, 19287, 9200, 46528, 419950, 4000, 419900)]
    [InlineData("M11S", 46086, 19180, 5200, 46103, 85998, 5700, 85900)]
    public void Late_repeated_casts_follow_the_same_phase(string fight, uint first, uint source, int start,
        uint next, int time, int duration, int expected)
    {
        var clock = new Timeline(EncounterData.For(fight).Phases);
        clock.Begin(0);
        clock.Update(start, [new BossCast(first, source, 30, 0, 4700)]);
        Assert.Equal(new Position("P1", expected, 30), clock.Update(time, [new BossCast(next, source, 30, 0, duration)]));
    }

    [Fact]
    public void Missing_a_phase_opener_never_turns_a_later_repeat_into_the_first_cast()
    {
        static Timeline BeforeThordan()
        {
            var clock = new Timeline(EncounterData.For("DSR").Phases);
            clock.Begin(0);
            clock.Update(5500, [new BossCast(25300, 12601, 12, 0, 3700)]);
            Assert.Equal(129600, clock.Update(129600, [new BossCast(25300, 12601, 12, 0, 3700)])?.TimeMs);
            return clock;
        }

        const int phaseTwo = 129600 + 20000;
        var clock = BeforeThordan();
        var mercy = new BossCast(25544, 12604, 55, 0, 2700);
        Assert.Null(clock.Update(phaseTwo + 44400, [mercy]));
        Assert.Null(clock.Update(phaseTwo + 44416, [mercy with { ElapsedMs = 16 }]));
        var strength = new BossCast(25555, 12604, 55, 0, 3700);
        Assert.Equal(new Position("P2", 25700, 55), BeforeThordan().Update(phaseTwo + 25700, [strength]));
        var suspended = BeforeThordan();
        suspended.LoseSync();
        Assert.Equal(new Position("P2", 25700, 55), suspended.Update(phaseTwo + 25700, [strength]));
        Assert.Equal(new Position("P2", 8500, 55), BeforeThordan().Update(phaseTwo + 8500, [mercy]));
    }
}
