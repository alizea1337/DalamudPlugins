namespace MitReminder.Tests;

public sealed class ReviewTests
{
    private static Plan Top(params Question[] questions) => EncounterData.For("TOP").Template() with
    {
        TimelineVersion = "7.58h1 · 2 / LPDU TOP · Tank timings v1",
        Jobs = new() { ["MT"] = "PLD", ["OT"] = "GNB" },
        Review = [.. questions]
    };

    private static readonly Question Loop = new("P1/P2!C3", "Changes every pull.", "p1-7b04-4", "OT", "Heart of Corundum", -2400);
    private static readonly Question Meteor = new("P6!C7", "Short to ranged.", "p6-7fbb-1", "OT", "Heart of Corundum", -3100);

    [Fact]
    public void Dynamic_targets_and_manual_LB3_are_notes_that_never_add_a_fixed_use()
    {
        var plan = Top(Loop, new("P6!B2", "Manual LB3", "p6-7ba1-1", "MT", "Last Bastion", -4800),
            new("General tank D2", "Prepull", "p1-7b03-1-cast", "MT"), Meteor);
        var original = Exchange.Write(plan);
        var editor = new Editor(plan);
        Assert.Equal(ReviewKind.Loop, editor.Items[0].Kind);
        Assert.Equal(ReviewKind.LimitBreak, editor.Items[1].Kind);
        Assert.Equal(ReviewKind.Note, editor.Items[2].Kind);
        Assert.Equal(1, editor.Decisions);
        Assert.Equal(0, editor.Rows.Single(r => r.Hit.Id == Loop.Event).Pending);
        Assert.Equal(1, editor.Rows.Single(r => r.Hit.Id == Loop.Event).Notes);
        Assert.Null(editor.Items[0].Draft.Target);
        Assert.False(editor.Dirty);
        Assert.Equal(original, Exchange.Write(editor.Plan));
    }

    [Theory]
    [InlineData(null, null, "R1", "R2")]
    [InlineData("DNC", "RDM", "R1", "R2")]
    [InlineData("BLM", "MCH", "R2", "R1")]
    [InlineData("SMN", "PCT", null, null)]
    [InlineData("DNC", "BRD", null, null)]
    [InlineData("RDM", null, null, "R1")]
    public void Meteor_targets_follow_planned_jobs_and_do_not_guess_between_two_casters(
        string? r1, string? r2, string? phys, string? caster)
    {
        var plan = Top(Meteor with { Ref = "P6!B7", Slot = "MT", Action = "Intervention" }, Meteor);
        if (r1 != null) plan.Jobs!["R1"] = r1;
        if (r2 != null) plan.Jobs!["R2"] = r2;
        var editor = new Editor(plan);
        Assert.All(editor.Items, r => Assert.Equal(ReviewKind.Meteors, r.Kind));
        Assert.Equal(phys, editor.Items[0].Draft.Target);
        Assert.Equal(caster, editor.Items[1].Draft.Target);
        Assert.Empty(plan.Uses);
        Assert.All(plan.Review, q => Assert.Null(q.Target));
    }

    [Fact]
    public void Explicit_targets_and_other_strategies_are_preserved()
    {
        var custom = Top(Loop, Meteor) with { TimelineVersion = "Local static" };
        Assert.All(new Editor(custom).Items, q => Assert.Equal(ReviewKind.Use, q.Kind));
        var plan = Top(Loop with { Target = "H2" }, Meteor with { Target = "M1" });
        var editor = new Editor(plan);
        Assert.Equal("H2", editor.Items[0].Draft.Target);
        Assert.Equal("M1", editor.Items[1].Draft.Target);
        Assert.Equal(2, editor.Decisions);
    }

    [Fact]
    public void Only_the_confirmed_decision_is_applied_and_notes_round_trip()
    {
        var editor = new Editor(Top(Loop, Meteor));
        editor.Resolve(1, editor.Items[1].Draft);
        var saved = Exchange.Read(Exchange.Write(editor.Plan));
        Assert.Equal("R2", Assert.Single(saved.Uses).Target);
        Assert.Equal(Loop, Assert.Single(saved.Review));
        Assert.Equal(0, editor.Decisions);
        Assert.True(editor.Dirty);
    }

    [Fact]
    public void Checking_for_a_target_or_duplicate_does_not_change_the_draft()
    {
        var plan = Top(Meteor);
        var editor = new Editor(plan);
        var use = editor.Items[0].Draft;
        Assert.NotNull(editor.ReviewProblem(0, use with { Target = null }));
        Assert.Null(editor.ReviewProblem(0, use));
        Assert.False(editor.Dirty);
        Assert.Same(plan, editor.Plan);
        var duplicate = new Editor(plan with { Uses = [use] });
        Assert.NotNull(duplicate.ReviewProblem(0, use));
        Assert.Throws<InvalidDataException>(() => duplicate.Resolve(0, use));
        Assert.Single(duplicate.Items);
        Assert.False(duplicate.Dirty);
    }

    [Fact]
    public void Unknown_rows_are_still_editable_in_a_modified_profile()
    {
        var editor = new Editor(Top(new("Custom", "Missing action.", Loop.Event), new("Row 5", "Unknown event."),
            new("General tank!B3", "Missing action.", Loop.Event), Loop with { Ref = "P1/P2!B3" }));
        Assert.All(editor.Items, row => Assert.Equal(ReviewKind.Use, row.Kind));
        Assert.Equal(4, editor.Decisions);
    }

    [Fact]
    public void Optional_defensives_can_be_planned_but_manual_markers_cannot_become_uses()
    {
        var plan = Top(Loop, new("General tank!C6", "Check cooldown.", "p2-7b34-1", "OT", "Nebula", -3000));
        plan.Events.Add(new("p2-7b34-1", "P2", 95600, "Limitless", "tankbuster"));
        var editor = new Editor(plan);
        Assert.True(editor.Items[1].IsNote);
        Assert.Equal(ReviewKind.Optional, editor.Items[1].Kind);
        Assert.NotNull(editor.ReviewProblem(0, editor.Items[0].Draft with { Target = "OT" }));
        editor.Resolve(1, editor.Items[1].Draft);
        Assert.Equal("Nebula", Assert.Single(editor.Plan.Uses).Action);
        Assert.Equal(Loop, Assert.Single(editor.Plan.Review));
    }

    [Theory]
    [InlineData("OT", "R1", "R2")]
    [InlineData("OT", "R2", "R1")]
    [InlineData("MT", "R1", "R2")]
    [InlineData("MT", "R2", "R1")]
    public void The_second_tank_gets_the_other_ranged_slot_after_a_manual_choice(string firstTank, string chosen, string suggested)
    {
        var mt = Meteor with { Ref = "P6!B7", Slot = "MT", Action = "Intervention" };
        var editor = new Editor(Top(mt, Meteor));
        var first = editor.Items.Single(i => i.Draft.Slot == firstTank);
        editor.Resolve(first.Index, first.Draft with { Target = chosen });
        Assert.Equal(suggested, Assert.Single(editor.Items).Draft.Target);
        Assert.Equal(chosen, Assert.Single(editor.Plan.Uses).Target);
        Assert.Equal(suggested, new Editor(Exchange.Read(Exchange.Write(editor.Plan))).Items[0].Draft.Target);
    }

    [Fact]
    public void An_existing_assignment_that_conflicts_with_the_job_mapping_needs_a_manual_choice()
    {
        var plan = Top(Meteor);
        plan.Jobs!["R1"] = "DNC";
        plan.Jobs["R2"] = "BLM";
        plan.Uses.Add(new(Meteor.Event!, "MT", "Intervention", -3100, "R2"));
        Assert.Null(Assert.Single(new Editor(plan).Items).Draft.Target);
        plan.Uses[0] = plan.Uses[0] with { Enabled = false };
        Assert.Equal("R2", Assert.Single(new Editor(plan).Items).Draft.Target);
    }

    [Fact]
    public void Earlier_uses_require_the_same_action_caster_and_target()
    {
        var q = new Question("Row 4", "Continuation", "second", "OT", "Heart of Corundum", -2000, "R2");
        var plan = Top(q);
        plan.Events.Add(new("first", "P1", 15000, "First", "other"));
        plan.Events.Add(new("second", "P1", 17000, "Second", "other"));
        plan.Uses.Add(new("first", "OT", "Heart of Corundum", -2000, "R1"));
        var editor = new Editor(plan);
        var draft = editor.Items[0].Draft;
        foreach (var invalid in new[] { draft, draft with { Target = null },
            draft with { Target = "R1", Slot = "MT" }, draft with { Target = "R1", Action = "Intervention" } })
        {
            Assert.Throws<InvalidDataException>(() => editor.ResolveLink(0, 0, invalid));
            Assert.Single(editor.Plan.Review);
            Assert.Null(editor.Plan.Uses[0].Covers);
        }
        editor.ResolveLink(0, 0, draft with { Target = "R1" });
        Assert.Empty(editor.Plan.Review);
        Assert.Equal("second", Assert.Single(editor.Plan.Uses[0].Covers!));
    }

    [Fact]
    public void Mine_includes_notes_and_pending_targets_and_can_reveal_a_filtered_question_temporarily()
    {
        var editor = new Editor(Top(Loop, Meteor));
        Assert.Equal(2, editor.Filter("", "OT").Count());
        Assert.Empty(editor.Filter("", "MT"));
        var loop = Assert.Single(editor.Filter("Heart of Corundum", "OT"), r => r.Notes == 1);
        Assert.Same(loop, Assert.Single(editor.Filter("No matches", "MT", loop)));
        Assert.Empty(editor.Filter("No matches", "MT"));
    }

    [Fact]
    public void Swapping_jobs_updates_manual_LB3_calls_and_markers_without_rewriting_the_source()
    {
        var order = new[] { "WAR", "DRK", "PLD", "GNB" };
        var actions = new[] { "Land Waker", "Dark Force", "Last Bastion", "Gunmetal Soul" };
        var plan = Top(new("P6!B2", "Memory", "p6-7ba1-1", "MT", "Last Bastion", -4800),
            new("P6!B9", "Magic 1", "p6-7bb6-1", "MT", "Last Bastion", -4600),
            new("P6!C10", "Magic 2", "p6-7bb6-2", "OT", "Gunmetal Soul", -4600));
        plan.Events.Add(new("p6-lb3-1", "P6", 63000, "LB3 MT PLD · Cosmo Memory", "custom"));
        plan.Events.Add(new("p6-lb-order", "P6", 0, "LB3 order · PLD / PLD / GNB", "custom"));
        var editor = new Editor(plan);
        foreach (var mt in order)
        foreach (var ot in order.Where(job => job != mt))
        {
            editor.Change(plan with { Jobs = new() { ["MT"] = mt, ["OT"] = ot } });
            bool mtFirst = Array.IndexOf(order, mt) < Array.IndexOf(order, ot);
            string first = mtFirst ? "MT" : "OT", last = mtFirst ? "OT" : "MT";
            string firstJob = mtFirst ? mt : ot, lastJob = mtFirst ? ot : mt;
            Assert.Equal(new[] { first, first, last }, editor.Items.Select(i => i.Draft.Slot));
            Assert.Equal(actions[Array.IndexOf(order, firstJob)], editor.Items[0].Draft.Action);
            Assert.Equal(actions[Array.IndexOf(order, lastJob)], editor.Items[2].Draft.Action);
            Assert.Equal($"LB3 {first} {firstJob} · Cosmo Memory", editor.Rows.Single(r => r.Hit.Id == "p6-lb3-1").Name);
            Assert.Equal($"LB3 order · {firstJob} / {firstJob} / {lastJob}", editor.Rows.Single(r => r.Hit.Id == "p6-lb-order").Name);
            Assert.Equal("LB3 MT PLD · Cosmo Memory", editor.Plan.Events.Single(e => e.Id == "p6-lb3-1").Name);
            Assert.Equal("MT", editor.Plan.Review[0].Slot);
            Assert.Empty(editor.Plan.Uses);
        }
        editor.Change(plan with { Jobs = new() { ["MT"] = "DRK", ["OT"] = "DRK" } });
        Assert.All(editor.Items, i => Assert.Empty(i.Draft.Slot));
        Assert.DoesNotContain("PLD", editor.Rows.Single(r => r.Hit.Id == "p6-lb3-1").Name);
        editor.Change(plan with { Jobs = null, TimelineVersion = "Other strategy" });
        Assert.Equal("LB3 MT PLD · Cosmo Memory", editor.Rows.Single(r => r.Hit.Id == "p6-lb3-1").Name);
    }

    [Fact]
    public void Personalised_marker_text_is_kept_even_if_the_profile_retains_the_original_version()
    {
        var plan = Top();
        plan.Events.Add(new("p6-lb3-1", "P6", 63000, "LB3 after the first tick · Cosmo Memory", "custom"));
        plan.Events.Add(new("p6-lb-order", "P6", 0, "LB3 order · confirm in voice", "custom"));
        var editor = new Editor(plan);
        Assert.All(editor.Rows, row => Assert.Equal(row.Hit.Name, row.Name));
    }
}
