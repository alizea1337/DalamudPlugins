namespace MitReminder.Tests;

public class FruTests
{
    [Theory]
    [InlineData("00:50.4", "Utopian Sky · Light parties / spread", "p1-9cdf-1")]
    [InlineData("01:26.7", "burnished glory", "p1-9cea-1")]
    [InlineData("02:02.1", "Burnished Glory", "p1-9cea-2")]
    [InlineData("01:26", "Burnished Glory", null)]
    [InlineData("01:26.7", "Burnished Glory 1", null)]
    [InlineData("", "Burnished Glory", null)]
    public void Sheet_rows_need_one_matching_event_in_the_selected_phase(string time, string name, string? expected)
    {
        var plan = Import.Read($"Phase,Time,Event,H2,Offset\nP1,{time},{name},Expedient,-3", "FRU", "P1").Plan;
        if (expected == null)
        {
            Assert.Empty(plan.Uses);
            Assert.Single(plan.Review);
            return;
        }
        Assert.Empty(plan.Review);
        Assert.Equal(expected, Assert.Single(plan.Uses).Event);
    }

    [Fact]
    public void The_recorded_FRU_timeline_keeps_the_tower_and_burn_separate_and_preserves_imported_times()
    {
        var template = EncounterData.For("FRU").Template();
        var rows = template.Events.Where(e => e.Phase == "P1").ToArray();
        Assert.Equal([14600, 56700], rows.Where(e => e.Name == "Cyclonic Break").Select(e => e.AtMs));
        Assert.Equal([16700, 58800], rows.Where(e => e.Name == "Sinsmoke / Sinsmite").Select(e => e.AtMs));
        Assert.Equal([40600, 146700], rows.Where(e => e.Name == "Burn Mark").Select(e => e.AtMs));
        Assert.Contains(rows, e => e.Name == "Explosion" && e.AtMs == 146300);
        var second = Assert.Single(rows, e => e.Id == "p1-9ce8-2");
        Assert.Equal(130600, second.AtMs);
        var saved = template with { TimelineVersion = "7.58h1 · 2", Events = [second with { AtMs = 129900 }] };
        var copy = Import.Read(Exchange.Write(saved), "FRU", "P1").Plan;
        Assert.NotEqual(template.TimelineVersion, copy.TimelineVersion);
        Assert.Equal(saved.TimelineVersion, copy.TimelineVersion);
        Assert.Equal(129900, Assert.Single(copy.Events).AtMs);
    }

    [Fact]
    public void Imported_FRU_template_separates_the_four_Fall_hits_from_the_cast_and_both_raidwides()
    {
        var plan = EncounterData.For("FRU").Template();
        var preview = Import.Read(Exchange.Write(plan), "FRU", "P1");
        var first = preview.Plan.Events.Where(e => e.Phase == "P1").ToArray();
        Assert.Contains(first, e => e.AtMs == 50400 && e.Name.Contains("Utopian Sky") && e.DamageType == "magical");
        var fall = first.Where(e => e.Name.StartsWith("Fall of Faith", StringComparison.Ordinal)).ToArray();
        Assert.Equal(93300, Assert.Single(fall, e => e.Kind == "cast").AtMs);
        Assert.Equal([106300, 109400, 111900, 114400], fall.Where(e => e.Kind != "cast").Select(e => e.AtMs));
        Assert.All(fall.Skip(1), e => Assert.Equal("magical", e.DamageType));
        Assert.Equal([86700, 122100], first.Where(e => e.Kind == "raidwide" && e.Name == "Burnished Glory").Select(e => e.AtMs));
    }

    [Theory]
    [InlineData(0x9CC9)]
    [InlineData(0x9CCC)]
    public void Fall_of_Faith_keeps_the_clock_on_Fatebreaker_through_the_second_Burnished_Glory(uint element)
    {
        var data = EncounterData.For("FRU");
        var clock = new Timeline(data.Phases, data.Hits);
        clock.Begin(0);
        clock.Update(7500, [new BossCast(0x9CD0, 17819, 1, 0, 6500)]);
        clock.Update(81700, [new BossCast(0x9CEA, 17819, 1, 0, 5000)]);
        clock.Update(93300, [new BossCast(element, 17819, 1, 0, 9000)]);
        clock.Update(96400, [new BossCast(element, 17820, 2, 0, 9000)]);

        Assert.Equal(new Position("P1", 117050, 1), clock.Update(117050, []));
        Assert.Equal(new Position("P1", 117100, 1),
            clock.Update(117100, [new BossCast(0x9CEA, 17819, 1, 0, 5000)]));
        Assert.Equal(new Position("P1", 122100, 1), clock.Update(122100, []));
    }

    [Fact]
    public void ACT_can_correct_Fall_of_Faith_only_from_the_boss_and_Burnished_Glory_is_ambiguous_on_late_entry()
    {
        var data = EncounterData.For("FRU");
        var clock = new Timeline(data.Phases, data.Hits);
        clock.Begin(0, late: true);
        var glory = new BossCast(0x9CEA, 17819, 1, 0, 5000);
        Assert.Null(clock.Update(5000, [glory]));
        clock.Begin(0);
        clock.Update(7500, [new BossCast(0x9CD4, 17819, 1, 0, 6500)]);
        clock.Update(81700, [glory]);
        clock.Update(93400, [], [new ActSignal(0x9CCC, 17820, 2, 100, 8700)]);
        Assert.False(clock.FromAct);
        clock.Update(93500, [], [new ActSignal(0x9CCC, 17819, 1, 200, 8700)]);
        Assert.True(clock.FromAct);
        Assert.Equal(new Position("P1", 117050, 1), clock.Update(117050, []));
    }
}
