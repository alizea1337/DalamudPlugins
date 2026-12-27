namespace MitReminder.Tests;

public class ImportTests
{
    [Fact]
    public void An_incomplete_row_cannot_replace_the_active_phase_and_slot_columns()
    {
        const string sheet = "Phase|Time|Slot|Action|Offset\nP2||M1||\nP2|0:15.2|M1|Feint|-3";
        var plan = Import.Read(sheet, "M12S", "P1").Plan;
        Assert.Empty(plan.Review);
        var use = Assert.Single(plan.Uses);
        Assert.Equal("p2-aflame-1", use.Event);
        Assert.Equal("Feint", use.Action);
        Assert.Equal("M1", use.Slot);
    }

    [Fact]
    public void A_padded_phase_row_keeps_the_columns_and_changes_the_clock()
    {
        const string sheet = "Time\tM1\tR2\tOffset\n00:15.200\tFeint\t\t-3\nP2\t\t\t\n00:15.200\t\tAddle\t-3";
        var plan = Import.Read(sheet, "M12S", "P1").Plan;
        Assert.Empty(plan.Review);
        Assert.Equal(["p1-fixer-1", "p2-aflame-1"], plan.Uses.Select(u => u.Event));

        var markers = Import.Read("Press|M1\nP2| \n0:12.0|Feint", "M12S", "P1").Plan;
        Assert.Equal("P2", markers.Events.Single(e => e.Id == Assert.Single(markers.Uses).Event).Phase);
    }

    [Theory]
    [InlineData("Time|Event|M1|Offset||\n0:15.2|The Fixer|Feint|-3||")]
    [InlineData("Time,,Event,M1,,Offset\n0:15.2,,The Fixer,Feint,,-3")]
    [InlineData("Time,Event,M1,Offset,Notes\n0:15.2,The Fixer,Feint,-3,\"Hold position; watch cast\"")]
    [InlineData("\"Time\",\"M1\",\"Offset\",\"Notes\"\n0:15.2,Feint,-3,\"north|south\"")]
    [InlineData("Time;M1;Offset;Notes\n0:15,2;Feint;-3,0;\"north, then east|south\"")]
    [InlineData("Time|M1|Offset|Notes\n0:15.2|Feint|-3|\"Hold\tposition\"")]
    public void Spacer_columns_and_quoted_notes_do_not_change_table_columns(string source)
    {
        var plan = Import.Read(source, "M12S", "P1").Plan;
        Assert.Empty(plan.Review);
        Assert.Equal("p1-fixer-1", Assert.Single(plan.Uses).Event);
    }

    [Theory]
    [InlineData("Time|M1|Offset||\n0:15.2|Feint|-3||only if red")]
    [InlineData("Time|M1|Offset|\n0:15.2|Feint|-3|only if red")]
    [InlineData("Time|M1|Offset|Notes|Notes\n0:15.2|Feint|-3||")]
    [InlineData("Time,M1,Offset,Notes\n0:15.2,Feint,-3,\"left; only if red\"")]
    public void Unlabelled_advice_and_duplicate_headings_still_go_to_review(string source)
    {
        var plan = Import.Read(source, "M12S", "P1").Plan;
        Assert.Empty(plan.Uses);
        Assert.Equal("Feint", Assert.Single(plan.Review).Action);
    }

    [Theory]
    [InlineData("Phase\tTime\tEvent\tM1\tM2\tOffset\nP1\t00:15.200\tThe Fixer\t\tZermürben\t-3s")]
    [InlineData("Phase,Time,Event,M1,M2,Offset\nP1,0:15.2,The Fixer,,Feint,-3")]
    [InlineData("Phase;Time;Event;M1;M2;Offset\nP1;0:15,2;The Fixer;;Feint;-3,0")]
    [InlineData("Phase|Time|Event|M1|M2|Offset\nP1|0:15.2|The Fixer||Feint|-3")]
    public void Empty_columns_keep_their_position_and_names_are_normalised(string sheet)
    {
        var preview = Import.Read(sheet, "M12S", "P1");
        var use = Assert.Single(preview.Plan.Uses);
        Assert.Equal("M2", use.Slot);
        Assert.Equal("Feint", use.Action);
        Assert.Equal("p1-fixer-1", use.Event);
        Assert.Equal(-3000, use.OffsetMs);
        Assert.Empty(preview.Plan.Review);
        Assert.Contains(preview.Lines, l => l.Original.Contains("The Fixer") && l.Result.Contains("M2"));
    }

    [Fact]
    public void JSON_is_strict_and_conflicts_are_moved_to_individual_questions()
    {
        var preview = Import.Read(ExchangeTests.Example().Replace("\"slot\": \"M2\"", "\"slot\": \"M1\""), "M12S", "P1");
        Assert.Equal("Addle", Assert.Single(preview.Plan.Uses).Action);
        Assert.Equal(2, preview.Plan.Review.Count);
        Assert.All(preview.Plan.Review, q => Assert.Contains("recast", q.Reason));
        Assert.Throws<InvalidDataException>(() => Import.Read("{ broken M1 Feint", "M12S", "P1"));
        Assert.Throws<InvalidDataException>(() => Import.Read(ExchangeTests.Example(), "M11S", "P1"));
        Assert.Single(Import.Read(ExchangeTests.Example("fake-melee"), "M12S", "P1").Plan.Review);
    }

    [Fact]
    public void Repeated_headers_quoted_line_breaks_and_arrows_do_not_create_extra_presses()
    {
        const string input = "Phase,Time,Event,M1,M2,Offset,Notes\n" +
            "P1,1:37.1,Fourth-wall Fusion,,Feint,-2.3,\"Line one\nLine two\"\n" +
            "Phase,Time,Event,M1,M2,Offset,Notes\n" +
            "P1,1:47.1,The Fixer,Feint not needed,➔ Feint,,";
        var preview = Import.Read(input, "M12S", "P1");
        Assert.Equal("M2", Assert.Single(preview.Plan.Uses).Slot);
        Assert.Contains(preview.Lines, line => line.Original.Contains("Line one\nLine two"));
        var question = Assert.Single(preview.Plan.Review);
        Assert.Equal("M2", question.Slot);
        Assert.Contains("continuation", question.Reason);
        Assert.Equal("p1-fixer-2", question.Event);
    }

    [Theory]
    [InlineData("Phase|Time|Event|D1|Offset\nP1|0:15.2|The Fixer|Feint|-3")]
    [InlineData("Phase|Time|Event|M1\nP1|0:15.2|The Fixer|Feint")]
    [InlineData("Phase|Time|Event|M1|Offset\nP2|0:15.2|The Fixer|Feint|-3")]
    [InlineData("Phase|Time|Event|M1|Offset\nP1|0:15.2|The Fixer|Feint or Addle|-3")]
    [InlineData("Phase|Time|Event|M1|Offset\nP1|0:15.2|The Fixer|Feint*|-3")]
    [InlineData("Phase|Time|Event|M1|Offset\nP1|0:15.2|The Fixer|Feint|+3s")]
    [InlineData("P2 | 01:22 | Test | D1 | ➔ Feint")]
    [InlineData("M1 Feint before pull")]
    [InlineData("Tower 3 – CU two GCDs earlier if both tanks are marked")]
    public void Incomplete_rows_remain_visible_and_off(string text)
    {
        var preview = Import.Read(text, "M12S", "P1");
        Assert.Empty(preview.Plan.Uses);
        Assert.NotEmpty(preview.Plan.Review);
        Assert.NotEmpty(preview.Lines);
        Exchange.Write(preview.Plan);
    }

    [Theory]
    [InlineData("https://example.invalid/mit\nP2 Home https://example.invalid/link")]
    [InlineData("/echo M1 Feint\n/ac Feint <t>")]
    [InlineData("=OPEN(\"url\")")]
    [InlineData("M1 Feint not needed")]
    [InlineData("Phase|Time|Event|M1\nP1|00:15.2|The Fixer|=FORMULA()")]
    [InlineData("   ")]
    public void Non_plans_cannot_replace_the_active_profile(string text)
    {
        Assert.Throws<InvalidDataException>(() => Import.Read(text, "M12S", "P1"));
    }

    [Fact]
    public void Explicit_press_times_make_custom_markers_only_for_unambiguous_lines()
    {
        var preview = Import.Read("P1 00:12.600 M1 Feint\nP2 0:12.2 R2 Stumpfsinn", "M12S", "P1");
        Assert.Equal(2, preview.Plan.Uses.Count);
        var second = preview.Plan.Uses[1];
        Assert.Equal("Addle", second.Action);
        Assert.Equal(0, second.OffsetMs);
        var hit = preview.Plan.Events.Single(h => h.Id == second.Event);
        Assert.Equal("P2", hit.Phase);
        Assert.Equal("custom", hit.Kind);
        Assert.Equal(12200, hit.AtMs);
    }

    [Fact]
    public void Accepts_an_explicit_alias_and_matches_a_unique_named_hit_but_never_guesses_a_repeated_one()
    {
        var preview = Import.Read("D1=M1\nPhase|Event|D1|Offset\nP1|Visceral Burst|Feint|-3\nP1|The Fixer|Feint|-3", "M12S", "P1");
        Assert.Equal("M1", Assert.Single(preview.Plan.Uses).Slot);
        Assert.Equal("p1-buster-1", preview.Plan.Uses[0].Event);
        Assert.Single(preview.Plan.Review);
    }

    [Fact]
    public void One_negated_cell_does_not_hide_the_use_on_the_other_side_of_the_sheet()
    {
        var preview = Import.Read("Time|Event|M1|Offset|M2\n0:15.2|The Fixer|Feint|-3|Feint not needed", "M12S", "P1");
        Assert.Equal("M1", Assert.Single(preview.Plan.Uses).Slot);
        Assert.Empty(preview.Plan.Review);
    }

    [Theory]
    [InlineData("Phase|Time|Event|M1|Offset\nP1|0:15.2|The Fixer|Feint|-3ss")]
    [InlineData("Phase|Time|Event|M1|Offset\nP1|0:15.2|The Fixer|Feint|-3:00")]
    [InlineData("Phase|Time|Event|M1|Offset|Condition\nP1|0:15.2|The Fixer|Feint|-3|only if red")]
    [InlineData("Phase|Time|Press|Event|M1|Offset\nP1|0:15.2|0:08|The Fixer|Feint|-3")]
    [InlineData("Phase|Time|Event|M1|Offset\nP1|0:15.2|The Fixer|Feint|-3\nP1|0:15.2|The Fixer|Feint|-3")]
    public void Unclear_timing_conditions_and_duplicates_cannot_silently_activate(string text)
    {
        var preview = Import.Read(text, "M12S", "P1");
        Assert.Empty(preview.Plan.Uses);
        Assert.NotEmpty(preview.Plan.Review);
    }

    [Fact]
    public void A_confirmed_legend_changes_only_subsequent_rows()
    {
        var preview = Import.Read("Time|Event|ST|Offset\n0:15.2|The Fixer|Reprisal|-3\nST=OT\n0:15.2|The Fixer|Reprisal|-3", "M12S", "P1");
        Assert.Equal("OT", Assert.Single(preview.Plan.Uses).Slot);
        Assert.Null(Assert.Single(preview.Plan.Review).Slot);
    }

    [Theory]
    [InlineData("if the tanks are marked")]
    [InlineData("Nur wenn blau")]
    [InlineData("not needed")]
    [InlineData("unless shielded")]
    public void Notes_cannot_hide_a_condition_on_an_otherwise_certain_use(string note)
    {
        var preview = Import.Read("Event|Time|M1|Offset|Notes\nThe Fixer|0:15.2|Feint|-3|" + note, "M12S", "P1");
        Assert.Empty(preview.Plan.Uses);
        Assert.Equal("M1", Assert.Single(preview.Plan.Review).Slot);
    }

    [Fact]
    public void Optional_assignments_survive_sharing_as_decisions_without_personal_notes()
    {
        var source = "Time,Event,M1,Offset,Notes\n0:15.2,The Fixer,Feint,-3,Optional for Player Name";
        var plan = Import.Read(source, "M12S", "P1").Plan;
        var json = Exchange.Write(plan);
        Assert.DoesNotContain("Player Name", json);
        var copy = Exchange.Read(json);
        Assert.Empty(copy.Uses);
        var question = Assert.Single(copy.Review);
        Assert.Equal("Feint", question.Action);
        Assert.Equal(-3000, question.OffsetMs);
        Assert.Contains("optional", question.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("never use")]
    [InlineData("don't use here")]
    [InlineData("Don’t use Feint")]
    [InlineData("do not use")]
    [InlineData("skip this one")]
    [InlineData("not on this stack")]
    [InlineData("avoid this")]
    [InlineData("No Feint")]
    [InlineData("No need to use")]
    [InlineData("Skipped")]
    [InlineData("Feint isn't needed")]
    [InlineData("Feint isn’t needed")]
    [InlineData("Feint unnecessary")]
    [InlineData("omit this")]
    [InlineData("Omitted")]
    [InlineData("Without Feint")]
    [InlineData("Cannot use Feint")]
    [InlineData("can't use Feint")]
    [InlineData("can’t use Feint")]
    [InlineData("Can't")]
    [InlineData("Unable to use Feint")]
    [InlineData("Feint unavailable")]
    [InlineData("Feint forbidden")]
    [InlineData("Feint not available")]
    [InlineData("Do NOT Feint")]
    [InlineData("Never Feint")]
    [InlineData("No longer needed")]
    [InlineData("Don't Feint")]
    [InlineData("Not required")]
    [InlineData("Skip it")]
    [InlineData("Feint disabled")]
    [InlineData("Feint cancelled")]
    [InlineData("Kein Feint")]
    [InlineData("Keine Finte")]
    public void Negative_instructions_in_a_note_cannot_enable_an_assignment(string note)
    {
        var source = "Time,Event,M1,Offset,Notes\n0:15.2,The Fixer,Feint,-3," + note + " (Player Name)";
        var json = Exchange.Write(Import.Read(source, "M12S", "P1").Plan);
        Assert.DoesNotContain("Player Name", json);
        var plan = Exchange.Read(json);
        Assert.Empty(plan.Uses);
        var review = Assert.Single(plan.Review);
        Assert.Equal("Feint", review.Action);
        Assert.Equal("M1", review.Slot);
        Assert.Contains("skip", review.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("north side")]
    [InlineData("note the timing")]
    [InlineData("after knockback")]
    public void Ordinary_location_notes_do_not_match_a_negative_prefix(string note)
    {
        var source = "Time,Event,M1,Offset,Notes\n0:15.2,The Fixer,Feint,-3," + note;
        var plan = Import.Read(source, "M12S", "P1").Plan;
        Assert.Empty(plan.Review);
        Assert.Equal("Feint", Assert.Single(plan.Uses).Action);
    }

    [Fact]
    public void A_different_phase_origin_is_for_review_only()
    {
        var plan = Exchange.Read(ExchangeTests.Example());
        plan.PhaseStarts!["P2"] = "At the first hit";
        var preview = Import.Read(Exchange.Write(plan), "M12S", "P1");
        Assert.DoesNotContain(preview.Plan.Uses, use => use.Event == "p2-aflame-1");
        Assert.Contains("origin", Assert.Single(preview.Plan.Review).Reason);
    }

    [Theory]
    [InlineData("Condition|Variant", "|only if red")]
    [InlineData("Note|Comments", "|only if red")]
    [InlineData("Branch|Bedingung", "|nur wenn rot")]
    [InlineData("Note|Comments", "team|unless shielded")]
    public void Empty_or_duplicate_alias_columns_cannot_hide_a_condition(string columns, string cells)
    {
        var preview = Import.Read($"Time|Event|M1|Offset|{columns}\n0:15.2|The Fixer|Feint|-3|{cells}", "M12S", "P1");
        Assert.Empty(preview.Plan.Uses);
        Assert.Equal("M1", Assert.Single(preview.Plan.Review).Slot);
    }

    [Fact]
    public void Unknown_position_beside_a_valid_assignment_is_retained_for_review()
    {
        var preview = Import.Read("Time|Event|M1|Offset|D5\n0:15.2|The Fixer|Feint|-3|Addle", "M12S", "P1");
        Assert.Equal("M1", Assert.Single(preview.Plan.Uses).Slot);
        var review = Assert.Single(preview.Plan.Review);
        Assert.Null(review.Slot);
        Assert.Equal("Addle", review.Action);
        Assert.Contains("column 5", review.Ref);
    }
}
