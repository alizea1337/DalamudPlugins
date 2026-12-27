namespace MitReminder.Tests;

public class EditorTests
{
    [Fact]
    public void M9S_uses_a_wand_or_sword_beside_the_event_and_keeps_damage_searchable()
    {
        var editor = new Editor(EncounterData.For("M9S").Template());
        var buster = editor.Rows.First(r => r.Hit.Name == "Hardcore");
        Assert.Equal("Magic", buster.Damage);
        Assert.Equal(DamageIcon.Wand, buster.Icon);
        Assert.Equal("AoE + TB", buster.Type);
        var stomp = editor.Rows.First(r => r.Hit.Name == "Vamp Stomp");
        Assert.Equal("Physical", stomp.Damage);
        Assert.Equal(DamageIcon.Sword, stomp.Icon);
        Assert.Equal("AoE", stomp.Type);
        var cast = editor.Rows.First(r => r.Hit.Kind == "cast");
        Assert.Equal("—", cast.Damage);
        Assert.Equal(DamageIcon.None, cast.Icon);
        Assert.Equal(DamageIcon.Both, new EventRow(stomp.Hit with { DamageType = "mixed" }).Icon);
        Assert.Equal(DamageIcon.Unknown, new EventRow(stomp.Hit with { DamageType = null }).Icon);
        Assert.Equal(DamageIcon.Untyped, new EventRow(stomp.Hit with { DamageType = "untyped" }).Icon);
        Assert.Equal("—", cast.Type);
        Assert.Contains("Cast", cast.Hit.Name);
        Assert.Contains(stomp, editor.Filter("physical", null));
        Assert.DoesNotContain(stomp, editor.Filter("Magic", null));
    }

    [Fact]
    public void One_click_selects_the_right_use_and_filtering_preserves_the_group_total()
    {
        var editor = new Editor(Exchange.Read(ExchangeTests.Example()));
        editor.Assign(new Assignment("p1-fixer-1", "MT", "Rampart", -3000));
        editor.Assign(new Assignment("p1-fixer-1", "MT", "Reprisal", -4000));
        var row = Assert.Single(editor.Filter("Reprisal", "M1"));
        Assert.Equal(3, row.Count);
        Assert.Equal(2, row.ForSlot("MT").Length);
        editor.Select(row.Hit.Id, "MT");
        Assert.Equal("Rampart", editor.SelectedUse?.Action);
        editor.Select(row.Hit.Id, "M1");
        Assert.Equal("Feint", editor.SelectedUse?.Action);
        editor.Assign(editor.SelectedUse! with { Enabled = false }, editor.UseIndex);
        Assert.Equal(2, editor.Selected!.Count);
        var covered = editor.Rows.Single(r => r.Hit.Id == "p1-fixer-2");
        Assert.Equal(0, covered.Count);
        Assert.Contains("M2", covered.Covered);
        editor.Edit(covered.Hit with { AtMs = 107100, Name = "Later" });
        Assert.Equal("p1-fixer-2", Assert.Single(editor.Plan.Uses[1].Covers!));
        Assert.Throws<InvalidDataException>(() => editor.RemoveEvent(covered.Hit.Id));
    }

    [Fact]
    public void Confirming_one_question_changes_only_the_copy_and_invalid_edits_are_atomic()
    {
        var group = Exchange.Read(ExchangeTests.Example("fake-melee"));
        var editor = new Editor(group);
        var use = new Assignment("p1-fixer-1", "M1", "Feint", -3000);
        Assert.Throws<InvalidDataException>(() => editor.Resolve(0, use));
        Assert.Single(editor.Plan.Review);
        editor.Resolve(0, use with { Action = "Addle" });
        Assert.Empty(editor.Plan.Review);
        Assert.Equal("Addle", Assert.Single(editor.Plan.Uses).Action);
        Assert.Empty(group.Uses);
        Assert.Single(group.Review);
        var saved = Exchange.Write(editor.Plan);
        Assert.Throws<InvalidDataException>(() => editor.Assign(editor.Plan.Uses[0]));
        Assert.Equal(saved, Exchange.Write(editor.Plan));
        editor.Edit(new Mechanic("extra", "P1", 59999, "Another hit", "other", "physical"));
        Assert.Equal("01:00.0", editor.Selected!.Time);
        Assert.Equal(59999, editor.Selected.Hit.AtMs);
        editor.RemoveEvent("extra");
        Assert.Equal(saved, Exchange.Write(editor.Plan));
    }

    [Fact]
    public void Fake_melee_copy_rechecks_the_replacement_and_preserves_every_other_use()
    {
        var group = Exchange.Read(ExchangeTests.Example());
        var editor = new Editor(group);
        var copy = editor.Adapt(0, "RDM", 100);
        Assert.Equal("RDM", copy.Jobs!["M1"]);
        Assert.Equal(group.Uses[0] with { Action = "Addle" }, copy.Uses[0]);
        Assert.Equal(group.Uses.Skip(1), copy.Uses.Skip(1));
        Assert.Equal("DRG", group.Jobs!["M1"]);
        Assert.Equal("Feint", group.Uses[0].Action);
        Assert.False(editor.Dirty);
        Assert.Throws<InvalidDataException>(() => editor.Adapt(0, "DRG", 100));
        Assert.Throws<InvalidDataException>(() => editor.Adapt(0, "RDM", 1));
    }

    [Fact]
    public void Linked_cells_go_to_the_originating_use_without_duplicating_it()
    {
        var editor = new Editor(Exchange.Read(ExchangeTests.Example()));
        editor.Select("p1-fixer-2", "M2");
        Assert.Equal(1, editor.UseIndex);
        Assert.Equal("p1-stack-1", editor.Selected?.Hit.Id);
        Assert.False(editor.Dirty);
    }

    [Fact]
    public void Confirming_a_continuation_checks_its_duration_and_does_not_add_a_press()
    {
        const string sheet = "Phase|Time|Event|M2|Offset\nP1|1:37.1|Fourth-wall Fusion|Feint|-2.3\nP1|1:47.1|The Fixer|➔ Feint|";
        var parsed = Import.Read(sheet, "M12S", "P1");
        var editor = new Editor(parsed.Plan);
        var question = Assert.Single(parsed.Plan.Review);
        Assert.Equal("Feint", question.Action);
        Assert.Throws<InvalidDataException>(() => editor.ResolveLink(0, 0, editor.Items[0].Draft with { Event = "p1-fixer-3" }));
        Assert.Single(editor.Plan.Review);
        editor.ResolveLink(0, 0, editor.Items[0].Draft);
        Assert.Empty(editor.Plan.Review);
        Assert.Equal("p1-fixer-2", Assert.Single(Assert.Single(editor.Plan.Uses).Covers!));
        Assert.Single(parsed.Plan.Review);
        Assert.Null(parsed.Plan.Uses[0].Covers);
        Assert.True(editor.Checks[0].Active);
    }

    [Fact]
    public void Follow_uses_the_current_phase_and_visible_events_without_changing_the_edit()
    {
        var e = new Editor(EncounterData.For("M9S").Template());
        var selected = e.Selected;
        var now = new Position("P1", 74900, 67);
        Assert.Equal(75500, e.Upcoming(now, "", null)?.Hit.AtMs);
        Assert.Equal("Half Moon", e.Upcoming(now, "Magic", null)?.Hit.Name);
        Assert.Equal(78500, e.Upcoming(now with { TimeMs = 75501 }, "", null)?.Hit.AtMs);
        Assert.Null(e.Upcoming(now, "", "R1"));
        Assert.Null(e.Upcoming(now with { Phase = "P2" }, "", null));
        Assert.Same(selected, e.Selected);
    }

    [Fact]
    public void Live_follow_and_filters_find_the_same_rows_with_German_or_English_search_terms()
    {
        var editor = new Editor(EncounterData.For("M9S").Template());
        var hit = editor.Rows.First(r => r.Hit.Name == "Hardcore");
        editor.Assign(new Assignment(hit.Hit.Id, "R2", "Tactician", -2000));
        Assert.Equal(editor.Filter("Magic", null), editor.Filter("magisch", null));
        Assert.Equal(editor.Filter("Physical", null), editor.Filter("physisch", null));
        var row = Assert.Single(editor.Filter("Taktiker", "R2"));
        Assert.Same(row, Assert.Single(editor.Filter("Tactician", "R2")));
        Assert.Same(row, editor.Upcoming(new("P1", 0, 1), "Taktiker", "R2"));
        Assert.Equal("Tactician", editor.Plan.Uses.Single().Action);
    }
}
