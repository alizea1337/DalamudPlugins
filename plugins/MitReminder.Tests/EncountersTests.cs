namespace MitReminder.Tests;

public class EncountersTests
{
    [Theory]
    [InlineData("M9S", 1, 0xB384, 5400)]
    [InlineData("M10S", 1, 0xB5B6, 9600)]
    [InlineData("M11S", 1, 0xB406, 5600)]
    [InlineData("M12S", 2, 0xB4D7, 10600)]
    [InlineData("UCOB", 5, 9898, 10600)]
    [InlineData("UWU", 5, 0x2B53, 6300)]
    [InlineData("TEA", 4, 18470, 15500)]
    [InlineData("DSR", 7, 0x62D4, 6000)]
    [InlineData("TOP", 6, 0x7B03, 11000)]
    [InlineData("FRU", 5, 0x9CD0, 7400)]
    [InlineData("DMU", 5, 0xC403, 10600)]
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

                start += phase.Anchors[^1].AtMs + 45000;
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
        var marker = Assert.Single(rows, r => r.Hit.Name == "Half Moon · Cast" && r.Hit.AtMs == 70000);
        Assert.Equal(DamageIcon.None, marker.Icon);
        foreach (var time in new[] { 75100, 78100, 92500, 95500, 109800, 112800, 119900, 122900 })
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
}
