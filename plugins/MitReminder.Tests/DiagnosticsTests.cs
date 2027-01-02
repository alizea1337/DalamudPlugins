namespace MitReminder.Tests;

public class DiagnosticsTests
{
    private static Plan Fru => EncounterData.For("FRU").Template() with
    {
        Jobs = new() { ["OT"] = "DRK" },
        Uses = [new("p1-9cea-1", "OT", "Reprisal", -3000)]
    };

    private static Raid Confirm(Plan plan)
    {
        var raid = new Raid();
        raid.Observe(1238, 1006, "GNB", 100);
        raid.Confirm(new Saved(Guid.NewGuid(), plan), "OT", false, 2000);
        return raid;
    }

    [Fact]
    public void Confirmed_role_explains_eligible_and_excluded_actions_without_exporting_imported_text()
    {
        var plan = Fru with
        {
            Profile = "Private player",
            TimelineVersion = "Private timeline",
            Review = [new("Private cell", "Private reason", Slot: "OT", Action: "Reprisal")],
            Uses = [
                new("p1-9cea-1", "OT", "Reprisal", -3000),
                new("p1-9cce-1", "OT", "Arm's Length", -2500, Enabled: false),
                new("p1-9cea-2", "OT", "Private skill", -3000),
                new("p1-9cea-1", "H1", "Expedient", -3000)]
        };
        int i = plan.Events.FindIndex(e => e.Id == "p1-9cea-1");
        plan.Events[i] = plan.Events[i] with { Name = "Private mechanic" };
        var raid = Confirm(plan);
        var report = raid.Log.Report();
        Assert.Contains("FRU OT GNB", report);
        Assert.Contains("planned job=DRK", report);
        Assert.Contains("assigned=3 eligible=1 review=1", report);
        Assert.Contains("Reprisal", report);
        Assert.Contains("press=83700", report);
        Assert.Contains("disabled", report);
        Assert.Contains("unknown action", report);
        Assert.DoesNotContain("Private", report);
        Assert.DoesNotContain("Expedient", report);
        Assert.DoesNotContain(raid.ProfileId!.Value.ToString(), report);
    }

    private static Raid AtGlory()
    {
        var raid = Confirm(Fru);
        raid.Update(-1, false, true, []);
        raid.Update(0, true, true, []);
        raid.Update(7500, true, true, [new BossCast(0x9CD0, 17819, 928611, 0, 6500)]);
        return raid;
    }

    [Fact]
    public void The_last_pull_keeps_why_Reprisal_was_blocked_and_which_clock_and_role_were_active()
    {
        var raid = AtGlory();
        var glory = new BossCast(0x9CEA, 17819, 928611, 0, 5000);
        static Availability Far(Notice _) => new(Gate.OutOfRange, 83, 75);
        Assert.Null(raid.Update(81700, true, true, [glory], check: Far));
        for (int i = 81701; i <= 83700; i++)
            Assert.Null(raid.Update(i, true, true, [], check: Far));
        raid.Wipe();
        raid.Update(90000, false, true, []);
        raid.Update(91000, true, true, []);
        raid.Leave();
        var report = raid.Log.Report();
        Assert.Contains("pull 1", report);
        Assert.Contains("pull 2", report);
        Assert.Contains("wipe", report);
        Assert.Contains("FRU OT GNB", report);
        Assert.Contains("cast 9CEA", report);
        Assert.Contains("P1 81700ms", report);
        Assert.Contains("Reprisal", report);
        Assert.Contains("out of range 8.3y (limit 7.5y)", report);
        Assert.Contains("skipped", report);
        Assert.DoesNotContain("928611", report);
        Assert.InRange(report.Split("out of range").Length - 1, 1, 2);
    }

    [Fact]
    public void Reprisal_before_the_boss_cast_reports_the_source_mismatch_at_press_time()
    {
        var raid = Confirm(Fru with { Uses = [new("p1-9cea-1", "OT", "Reprisal", -6000)] });
        raid.Update(-1, false, true, []);
        raid.Update(0, true, true, []);
        raid.Update(7500, true, true, [new BossCast(0x9CD4, 17819, 1, 0, 6500)]);
        raid.Update(57200, true, true, [new BossCast(0x9CD6, 17820, 2, 0, 7000)]);
        Availability Check(Notice n) => raid.Data!.CanBind(n.Row, 17820)
            ? Availability.Ready : new(Gate.SourceMismatch);
        Assert.Null(raid.Update(78700, true, true, [], check: Check));
        Assert.Null(raid.Update(80700, true, true, [], check: Check));
        Assert.Null(raid.Update(81700, true, true, [new BossCast(0x9CEA, 17819, 1, 0, 5000)], check: Check));
        var report = raid.Log.Report();
        Assert.Contains("base=17820", report);
        Assert.Contains("skipped | different damage source", report);
        Assert.Contains("press=80700", report);
    }

    [Fact]
    public void A_queued_notice_is_distinct_from_a_frame_or_pop_up_actually_drawn()
    {
        var raid = AtGlory();
        var notice = raid.Update(81700, true, true, [new BossCast(0x9CEA, 17819, 928611, 0, 5000)])!.Value;
        Assert.Contains("countdown", raid.Log.Report());
        Assert.DoesNotContain("drawn", raid.Log.Report());
        var popup = new Display(Frame: false, Popup: true);
        for (int i = 0; i < 200; i++)
            raid.Log.Drawn(notice, popup, 0);
        raid.Log.Drawn(notice with { RemainingMs = 0 }, new(), 2);
        var report = raid.Log.Report();
        Assert.Contains("drawn countdown | pop-up", report);
        Assert.Contains("drawn press now | frame buttons=2", report);
        Assert.Equal(2, report.Split("drawn").Length - 1);
    }

    [Theory]
    [InlineData(false, false, 0, Gate.DisplayOff)]
    [InlineData(true, false, 0, Gate.NoButton)]
    [InlineData(true, false, 1, Gate.OutsideViewport)]
    [InlineData(true, false, 2, Gate.Ready)]
    [InlineData(false, true, 0, Gate.Ready)]
    public void Hotbar_diagnosis_agrees_with_what_can_be_displayed(bool frame, bool popup, int count, object gate)
    {
        Rect[] icons = [new(new(900), new(920)), new(new(10), new(52))];
        var settings = new Display(Frame: frame, Popup: popup);
        var result = Hotbar.Check(settings, icons.AsSpan(0, count), new(800));
        Assert.Equal(Assert.IsType<Gate>(gate), result.Reason);
        Assert.Equal((Gate)gate == Gate.Ready, Hotbar.CanShow(settings, icons.AsSpan(0, count), new(800)));
    }

    [Fact]
    public void The_report_distinguishes_no_confirmation_clock_rejection_and_loss_of_combat()
    {
        var raid = new Raid();
        raid.Observe(1238, 1006, "PLD", 100);
        Assert.Contains("role=not confirmed", raid.Log.Report());
        raid.Confirm(new Saved(Guid.NewGuid(), Fru), "OT", false, 2000);
        raid.Update(4000, true, true, [new BossCast(0x9CEA, 17819, 938713, 0, 5000)]);
        Assert.Contains("late entry", raid.Log.Report());
        Assert.Contains("rejected 9CEA", raid.Log.Report());
        for (int i = 0; i < 500; i++)
            raid.Update(4100 + i, true, false, []);
        Assert.Equal(1, raid.Log.Report().Split("player dead").Length - 1);
        raid.Update(5000, false, true, []);
        Assert.Contains("out of combat", raid.Log.Report());
        Assert.DoesNotContain("938713", raid.Log.Report());
    }

    [Fact]
    public void WebSocket_status_and_sync_changes_do_not_repeat_or_export_entity_ids()
    {
        var raid = AtGlory();
        raid.ActStatus = ActState.Connected;
        for (int i = 0; i < 100; i++)
            raid.ActStatus = ActState.Received;
        raid.Update(81800, true, true, [], [new ActSignal(0x9CEA, 17819, 928611, 100, 5000)]);
        var report = raid.Log.Report();
        Assert.Equal(1, report.Split("WebSocket state=Received").Length - 1);
        Assert.Contains("WebSocket 9CEA", report);
        Assert.DoesNotContain("928611", report);
    }

    [Fact]
    public void The_plan_identifies_a_wrong_slot_and_explains_why_a_marker_or_helper_is_plan_only()
    {
        var raid = Confirm(Fru with { Uses = [
            new("p1-9cea-1", "MT", "Reprisal", -3000),
            new("p1-9cce-1", "OT", "Reprisal", -3000)] });
        var report = raid.Log.Report();
        Assert.Contains("Reprisal | MT=1 OT=1", report);
        Assert.Contains("Fall of Faith 1", report);
        Assert.Contains("unverified damage source", report);
        Assert.Contains("assigned=1 eligible=0", report);
        var marker = Confirm(Fru with { Uses = [new("p1-9cea-1-cast", "OT", "Reprisal", -3000)] });
        Assert.Contains("no verified source for marker", marker.Log.Report());
        var shortLead = Confirm(Fru with { Uses = [new("p1-9cea-1", "OT", "Reprisal", -1000)] });
        Assert.Contains("press outside safe window", shortLead.Log.Report());
    }

    [Fact]
    public async Task Private_input_never_reaches_disk_or_returns_from_old_logs_to_the_clipboard()
    {
        var dir = Directory.CreateTempSubdirectory("MitReminder-");
        try
        {
            var logs = dir.CreateSubdirectory("logs");
            var path = Path.Combine(logs.FullName, "MitReminder.log");
            await File.WriteAllTextAsync(path, "Previous private content".PadRight(DiagnosticFile.MaxBytes, 'x'));
            var file = new DiagnosticFile(dir.FullName);
            var raid = new Raid();
            raid.Log.Start(file);
            raid.Observe(1238, 1006, "GNB", 100);
            raid.Confirm(new Saved(Guid.NewGuid(), Fru with { Profile = "Hidden profile" }), "OT", false, 2000);
            raid.Wipe();
            raid.Log.Stop();
            await file.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(file.Failed);
            Assert.Equal(0, file.Dropped);
            Assert.Equal(2, logs.GetFiles().Length);
            var written = await File.ReadAllTextAsync(path);
            Assert.Contains("FRU OT GNB", written);
            Assert.Contains("Reprisal", written);
            Assert.Contains("wipe", written);
            Assert.DoesNotContain("Hidden profile", written);
            Assert.DoesNotContain("Previous private content", raid.Log.Report());
            Assert.DoesNotContain(dir.FullName, raid.Log.Report());
            Assert.All(logs.GetFiles(), f => Assert.InRange(f.Length, 1, DiagnosticFile.MaxBytes));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task No_log_directory_still_leaves_a_bounded_in_memory_report()
    {
        var dir = Directory.CreateTempSubdirectory("MitReminder-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir.FullName, "logs"), "not a directory");
            var file = new DiagnosticFile(dir.FullName);
            var raid = new Raid();
            raid.Log.Start(file);
            await file.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(file.Failed);
            raid.Observe(1238, 1006, "GNB", 100);
            for (var i = 0; i < 5000; i++)
                raid.ActStatus = (i & 1) == 1 ? ActState.Received : ActState.Retrying;
            raid.Log.Stop();
            var report = raid.Log.Report();
            Assert.Contains("file logging unavailable", report);
            Assert.Contains("older events omitted", report);
            Assert.Contains("WebSocket state=Received", report);
            Assert.DoesNotContain(dir.FullName, report);
            Assert.InRange(report.Split('\n').Length, 1, RaidLog.MaxEvents + 20);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void The_report_tracks_output_settings_and_editor_state_without_locations_or_unsaved_text()
    {
        var raid = Confirm(Fru);
        var display = new Display(false, true, true, X: .6725f, UseAct: true);
        for (int i = 0; i < 2000; i++)
            raid.Log.Settings(display, EditorView.OtherProfile, dirty: true, readOnly: false);
        raid.Log.Settings(display with { Frame = true }, EditorView.Confirmed, dirty: false, readOnly: false);
        var report = raid.Log.Report();
        Assert.Contains("frame=False buttonTime=True popup=True WebSocket=True", report);
        Assert.Contains("editor=OtherProfile unsaved=True", report);
        Assert.Contains("editor=Confirmed unsaved=False", report);
        Assert.DoesNotContain("6725", report);
        Assert.DoesNotContain("older events omitted", report);
    }

    [Fact]
    public void A_cue_can_be_queued_but_never_drawn_due_to_a_stale_frame_or_display_error()
    {
        var raid = AtGlory();
        var cue = raid.Update(81700, true, true, [new BossCast(0x9CEA, 17819, 928611, 0, 5000)])!.Value;
        for (int i = 0; i < 200; i++)
            raid.Log.Hidden(cue, HiddenReason.StaleFrame);
        raid.Log.Fault(display: true);
        var report = raid.Log.Report();
        Assert.Contains("Reprisal press=83700 hit=86700 | hidden: StaleFrame", report);
        Assert.Equal(1, report.Split("hidden:").Length - 1);
        Assert.Contains("display error", report);
        Assert.DoesNotContain("drawn", report);
    }

    [Fact]
    public void Scans_separate_standard_cross_and_double_cross_without_recording_the_rest_of_the_bar()
    {
        var raid = AtGlory();
        var cue = raid.Update(81700, true, true, [new BossCast(0x9CEA, 17819, 928611, 0, 5000)])!.Value;
        var scan = new ButtonScan { Ready = true };
        uint id = cue.Skill.Id;
        Assert.False(scan.Check(Bar.Normal, new(true, true, true, 998877, 998877, 998877), id));
        Assert.False(scan.Check(Bar.Cross, new(true, true, false, 998877, id, (int)id), id));
        Assert.False(scan.Check(Bar.DoubleLeft, new(false, true, true, id, id, (int)id), id));
        Assert.True(scan.Check(Bar.DoubleRight, new(true, true, true, id, id, (int)id), id));
        for (int i = 0; i < 500; i++)
            raid.Log.Buttons(cue.Skill, scan, 0);
        raid.Log.Buttons(cue.Skill, scan, 1);
        raid.Log.Buttons(cue.Skill, default, 0);
        var report = raid.Log.Report();
        Assert.Equal(2, report.Split("slots normal=1 XHB=1 WXHB=2").Length - 1);
        Assert.Contains("rejected=2 direct=1 icons=0", report);
        Assert.Contains("rejected=2 direct=1 icons=1 | matched on WXHB", report);
        Assert.Contains("hotbars unavailable", report);
        Assert.DoesNotContain("998877", report);
    }

    [Fact]
    public void A_disconnect_storm_or_a_wipe_preserves_the_missed_press_for_the_next_pull_only()
    {
        var raid = AtGlory();
        raid.Update(83700, true, true, [new BossCast(0x9CEA, 17819, 928611, 2000, 5000)],
            check: _ => new(Gate.OtherEffect, 7500));
        Assert.Contains("skipped | another player's effect active 7500ms", raid.Log.Report());
        for (int i = 0; i < 5000; i++)
            raid.ActStatus = (i & 1) == 1 ? ActState.Received : ActState.Retrying;
        raid.Wipe();
        raid.Update(100000, false, true, []);
        raid.Update(100010, true, true, []);
        var report = raid.Log.Report();
        Assert.Contains("Previous pull", report);
        Assert.Contains("older events omitted", report);
        Assert.Contains("Reprisal press=83700 hit=86700 | skipped | another player's effect active 7500ms", report);
        raid.Wipe();
        raid.Update(200000, false, true, []);
        raid.Update(200010, true, true, []);
        Assert.DoesNotContain("effect active 7500ms", raid.Log.Report());
    }

    [Fact]
    public void Jumping_past_a_large_plan_bounds_skipped_details_and_still_reaches_the_due_cue()
    {
        var log = new RaidLog();
        var action = Actions.Find("Reprisal", 100)!;
        var rows = Enumerable.Range(1, 1500).Select(n => new Planned(
            new Assignment("hit", "OT", action.Name, -3000),
            new Mechanic("hit", "P1", 3000 + 1000 * n, "Private hit", "raidwide"), action, "PLD")).ToArray();
        var queue = new ReminderQueue(rows, "OT", 2000, log);
        Assert.NotNull(queue.Next(new Position("P1", 1500000, 567891)));
        var report = log.Report();
        Assert.Contains("further expired assignments", report);
        Assert.Contains("press=1500000", report);
        Assert.DoesNotContain("Private hit", report);
        Assert.InRange(report.Split('\n').Length, 1, 24);
    }

    [Fact]
    public void The_build_timing_and_profile_diagnosis_use_only_trusted_labels()
    {
        var raid = Confirm(Fru with { Uses = [
            new("p1-9cea-1", "OT", "Reprisal", -3000),
            new("p1-9cea-2", "OT", "Feint", -3000)
        ] });
        var report = raid.Log.Report();
        Assert.Contains("Burnished Glory", report);
        Assert.Contains("base=17819", report);
        Assert.Contains("unavailable for job or level", report);
        Assert.Contains("build=", report);
        var conflict = Confirm(Fru with { Uses = [
            new("p1-9cea-1", "OT", "Reprisal", -3000),
            new("p1-9cea-1", "MT", "Reprisal", -2000)
        ] });
        Assert.Contains("overlapping effects", conflict.Log.Report());
        var early = Confirm(Fru with { Uses = [new("p1-9cea-1", "OT", "Reprisal", -16000)] });
        Assert.Contains("effect ends too soon", early.Log.Report());
    }

    [Fact]
    public void A_websocket_effect_variant_reports_its_real_signal_and_the_boss_still_bound_for_actions()
    {
        var clock = new Timeline([new Phase("P1", "pull", true, [new Anchor(1000, 0x22, 10001, 5000)])],
            [new Hit("item", "P1", 6000, "test", "raidwide", "magical", "aoe", 0x44, 10002, 0, Variants: [0x45])]);
        clock.Begin(0);
        var log = new RaidLog();
        log.Sync(clock, clock.Update(1000, [new BossCast(0x22, 10001, 882211, 0, 5000)]));
        var position = clock.Update(6100, [], [new ActSignal(0x45, 10002, 882212, 100)]);
        log.Sync(clock, position);
        Assert.Equal(882211u, position?.ActorId);
        Assert.Contains("WebSocket 45 base=10002", log.Report());
        Assert.Contains("tracked base=10001", log.Report());
        Assert.DoesNotContain("88221", log.Report());
    }

    [Fact]
    public void Repeated_game_errors_do_not_bury_the_last_use_and_rearming_allows_a_new_error()
    {
        var raid = Confirm(Fru);
        for (int i = 0; i < 2000; i++)
        {
            raid.Log.Fault(display: false);
            raid.Suspend();
            raid.Skip();
        }
        var report = raid.Log.Report();
        Assert.Equal(1, report.Split("game state error").Length - 1);
        Assert.Equal(1, report.Split("reminders off").Length - 1);
        Assert.DoesNotContain("older events omitted", report);
        raid.Confirm(new Saved(Guid.NewGuid(), Fru), "OT", false, 2000);
        raid.Log.Fault(display: false);
        Assert.Equal(2, raid.Log.Report().Split("game state error").Length - 1);
    }

    [Fact]
    public void Changes_in_discrete_action_checks_are_preserved_while_continuous_values_are_coalesced()
    {
        var raid = AtGlory();
        var cue = raid.Update(81700, true, true, [new BossCast(0x9CEA, 17819, 928611, 0, 5000)])!.Value;
        foreach (var gate in new[] { Gate.ActionStatus, Gate.ConflictingEffect, Gate.Replaced })
            foreach (int id in new[] { 811, 812, 812 })
                raid.Log.Decision(cue.Row, raid.Position, "waiting", new(gate, id));
        for (int i = 0; i < 200; i++)
            raid.Log.Decision(cue.Row, raid.Position, "waiting", new(Gate.OtherEffect, 3000 - i));
        var report = raid.Log.Report();
        Assert.Equal(1, report.Split("action status=812").Length - 1);
        Assert.Equal(1, report.Split("conflicting status=812").Length - 1);
        Assert.Equal(1, report.Split("replaced by action=812").Length - 1);
        Assert.Equal(1, report.Split("another player's effect active").Length - 1);
    }

    [Fact]
    public void Correcting_an_excluded_press_after_a_wipe_preserves_the_old_reason_for_one_pull()
    {
        var raid = Confirm(Fru with { Uses = [new("p1-9cea-1", "OT", "Reprisal", -1000)] });
        raid.Update(0, false, true, []);
        raid.Update(10, true, true, []);
        raid.Wipe();
        raid.Confirm(new Saved(Guid.NewGuid(), Fru), "OT", false, 2000);
        Assert.Contains("press outside safe window", raid.Log.Report());
        raid.Update(5000, false, true, []);
        raid.Update(5010, true, true, []);
        var report = raid.Log.Report();
        Assert.Contains("press=83700", report);
        Assert.Contains("press=85700", report);
        Assert.Equal(1, report.Split("press outside safe window").Length - 1);
        raid.Wipe();
        raid.Update(10000, false, true, []);
        raid.Update(10010, true, true, []);
        Assert.DoesNotContain("press outside safe window", raid.Log.Report());
    }

    [Fact]
    public void The_report_distinguishes_an_invalid_target_from_a_pre_pull_assignment()
    {
        var target = Fru with { Uses = [new("p1-9cea-1", "OT", "Reprisal", -3000, Target: "MT")] };
        var before = Fru with { Uses = [new("p1-9cd0-1-cast", "OT", "Reprisal", -12000)] };
        Assert.Contains("invalid target", Confirm(target).Log.Report());
        Assert.Contains("pre-pull", Confirm(before).Log.Report());
    }

    [Fact]
    public void The_profile_boundary_rejects_free_text_in_the_codes_used_in_reports()
    {
        var plan = Fru;
        const string label = "Private player";
        Assert.Throws<InvalidDataException>(() => Exchange.Write(plan with { Fight = label }));
        Assert.Throws<InvalidDataException>(() => Exchange.Write(plan with { Uses = [plan.Uses[0] with { Slot = label }] }));
        plan.Events[0] = plan.Events[0] with { Phase = label };
        Assert.Throws<InvalidDataException>(() => Exchange.Write(plan));
        var raid = Confirm(Fru);
        Assert.Throws<InvalidOperationException>(() => raid.Confirm(new Saved(Guid.NewGuid(), Fru), label, false, 2000));
        Assert.DoesNotContain(label, raid.Log.Report());
    }

    [Fact]
    public void Large_confirmed_plans_keep_totals_but_cap_both_detail_sections()
    {
        var large = Fru with
        {
            Uses = Enumerable.Range(1, 150).Select(i =>
                new Assignment("p1-9cea-1", "OT", "Reprisal", -3000 - i, Enabled: false)).ToList(),
            Review = Enumerable.Range(1, 100).Select(i =>
                new Question("Private cell", "Private note", Slot: "OT", Action: "Reprisal")).ToList()
        };
        var report = Confirm(Exchange.Read(Exchange.Write(large))).Log.Report();
        Assert.Contains("assigned=150 eligible=0 review=100", report);
        Assert.Contains("58 more rows omitted", report);
        Assert.Equal(96, report.Split("Review only").Length - 1);
        Assert.Equal(96, report.Split("disabled").Length - 1);
        Assert.DoesNotContain("Private", report);
    }
}
