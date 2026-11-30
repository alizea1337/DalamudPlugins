using System;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public class CosmicSideActivityTests
{
    [Theory]
    [InlineData(true, 0, 0, 0, ArtifactWork.Retrieve)]
    [InlineData(false, 2, 1, 200, ArtifactWork.Appraise)]
    [InlineData(false, 0, 1, 0, ArtifactWork.Deploy)]
    [InlineData(false, 0, 0, 199, ArtifactWork.None)]
    [InlineData(false, 0, 0, 200, ArtifactWork.Buy)]
    public void Artifact_actions_follow_the_current_planets_inventory_and_mark(bool marked, int records, int modules, int bits, ArtifactWork expected)
        => Assert.Equal(expected, CosmicSideRules.Artifact(marked, records, modules, bits, 200));

    private static readonly MechEvent Event = new(7, 100, 160, 120, 450, true, true, false, false, false, false);
    [Fact]
    public void Only_the_pilot_option_can_spend_or_submit_a_licence()
    {
        Assert.Equal(MechWork.Ground, CosmicSideRules.Mech(Event, 130, false, false));
        Assert.Equal(MechWork.Apply, CosmicSideRules.Mech(Event, 130, true, false));
        Assert.Equal(MechWork.WaitSelection, CosmicSideRules.Mech(Event with { Submitted = true }, 150, true, false));
        Assert.Equal(MechWork.WaitSelection, CosmicSideRules.Mech(Event with { Submitted = true }, 165, true, false));
        Assert.Equal(MechWork.Ground, CosmicSideRules.Mech(Event with { Submitted = true }, 165, true, true));
        Assert.Equal(MechWork.Board, CosmicSideRules.Mech(Event with { Accepted = true }, 165, true, false));
        Assert.Equal(MechWork.Pilot, CosmicSideRules.Mech(Event with { Accepted = true, Joined = true }, 180, true, false));
        Assert.Equal(MechWork.None, CosmicSideRules.Mech(Event with { Accepted = true, Joined = true }, 180, false, false));
    }

    [Fact]
    public void The_server_registration_window_and_result_grace_apply_equally_to_new_and_restored_pilot_applications()
    {
        var op = Event with { AppliesFrom = 1000, AppliesUntil = 1450, Ends = 2050, Submitted = true };
        Assert.Equal(MechWork.WaitSelection, MechObjectives.PilotSelection(op, 1000, false, false));
        Assert.Equal(MechWork.WaitSelection, MechObjectives.PilotSelection(op, 1181, false, false));
        Assert.Equal(MechWork.WaitSelection, MechObjectives.PilotSelection(op, 1450, false, false));
        Assert.Equal(MechWork.WaitSelection, MechObjectives.PilotSelection(op, 1479, false, false));
        Assert.Equal(MechWork.None, MechObjectives.PilotSelection(op, 1480, false, false));
        Assert.Equal(MechWork.None, MechObjectives.PilotSelection(op, 1490, false, false));
        Assert.Equal(MechWork.Board, MechObjectives.PilotSelection(op, 1480, true, false));
        Assert.Equal(MechWork.Ground, MechObjectives.PilotSelection(op, 1480, false, true));
    }

    [Fact]
    public void The_pilot_result_wait_is_bounded_even_when_the_server_omits_registration_time()
    {
        var op = Event with { AppliesUntil = 440, Ends = 450, Submitted = true };
        Assert.Equal(MechWork.WaitSelection, MechObjectives.PilotSelection(op, 449, false, false));
        Assert.Equal(MechWork.None, MechObjectives.PilotSelection(op, 450, true, false));
        Assert.Equal(MechWork.WaitSelection, MechObjectives.PilotSelection(op with { AppliesUntil = 0 }, 449, false, false));
        Assert.Equal(MechWork.None, MechObjectives.PilotSelection(op with { AppliesUntil = 0 }, 450, false, false));
    }

    [Fact]
    public void Expired_flags_or_an_unrelated_announcement_cannot_join_a_mech_op()
    {
        Assert.Equal(MechWork.None, CosmicSideRules.Mech(Event with { Id = 0 }, 130, true, false));
        Assert.Equal(MechWork.None, CosmicSideRules.Mech(Event, 450, true, false));
        Assert.Equal(MechWork.None, CosmicSideRules.Mech(Event, 90, true, false));
        Assert.Equal(MechWork.Ground, CosmicSideRules.Mech(Event, 161, true, false));
        Assert.Equal(MechWork.Support, CosmicSideRules.Mech(Event with { Joined = true }, 175, false, false));
    }

    [Fact]
    public void Shopping_protects_existing_modules_and_dronebits_except_for_a_confirmed_extra_module()
    {
        Assert.Equal(ArtifactWork.None, CosmicSideRules.Artifact(false, 0, 3, 399, 200, true, 200));
        Assert.Equal(ArtifactWork.Buy, CosmicSideRules.Artifact(false, 0, 3, 400, 200, true, 200));
        Assert.Equal(ArtifactWork.Deploy, CosmicSideRules.Artifact(false, 0, 3, 0, 200));
        Assert.Equal(ArtifactWork.Appraise, CosmicSideRules.Artifact(false, 1, 3, 0, 200, true, 200));
    }

    [Theory]
    [InlineData(true, false, 1200, 1000, false)]
    [InlineData(false, true, 1200, 1000, false)]
    [InlineData(true, true, 999, 1000, false)]
    [InlineData(true, true, 1500, 1001, false)]
    [InlineData(true, true, 1000, 1000, true)]
    public void Buying_a_licence_needs_two_permissions_and_an_affordable_quote_within_the_limit(
        bool pilot, bool buy, int balance, int price, bool allowed)
        => Assert.Equal(allowed, CosmicSideRules.CanBuyLicence(pilot, buy, balance, price));

    [Fact]
    public void The_persons_active_application_or_operation_precedes_other_activities()
    {
        Assert.False(CosmicSideRules.PlayerOwns(Event, 130, false, false));
        Assert.True(CosmicSideRules.PlayerOwns(Event with { Joined = true }, 130, false, false));
        Assert.True(CosmicSideRules.PlayerOwns(Event with { Submitted = true }, 130, true, false));
        Assert.True(CosmicSideRules.PlayerOwns(Event with { Accepted = true }, 130, true, false));
        Assert.False(CosmicSideRules.PlayerOwns(Event with { Joined = true }, 130, true, false));
        Assert.False(CosmicSideRules.PlayerOwns(Event with { Accepted = true }, 130, true, true));
        Assert.False(CosmicSideRules.PlayerOwns(Event with { Accepted = true }, 451, false, false));
    }

    [Fact]
    public void A_saved_paid_attempt_cannot_be_repeated_after_an_interruption_or_character_switch()
    {
        PilotLicencePurchase[] issued = [new(3, Event.Id, Event.Ends), new(7, Event.Id, Event.Ends)];
        Assert.False(CosmicSideRules.MayIssueLicence(issued, 3, Event, 130));
        Assert.False(CosmicSideRules.MayIssueLicence(issued, 7, Event, 130));
        Assert.False(CosmicSideRules.MayIssueLicence(issued, 0, Event, 130));
        Assert.False(CosmicSideRules.MayIssueLicence(issued, 8, Event, 160));
        Assert.True(CosmicSideRules.MayIssueLicence(issued, 8, Event, 130));
        Assert.True(CosmicSideRules.MayIssueLicence(issued, 3, Event with { Id = 8 }, 130));
        Assert.True(CosmicSideRules.MayIssueLicence(issued, 3, Event with { Ends = 900, AppliesFrom = 500, AppliesUntil = 600 }, 550));
    }

    [Fact]
    public void Reviewing_an_unconfirmed_launch_can_only_rearm_the_same_characters_one_remaining_module()
    {
        var saved = new ArtifactModule(4, 50414, 3, Issued: true, NeedsReview: true);
        Assert.Equal(saved, saved.AfterReview(7, 50414, 4, false));
        Assert.Equal(saved, saved.AfterReview(4, 50415, 4, false));
        var waiting = saved with { NeedsReview = false };
        Assert.Equal(waiting, waiting.AfterReview(4, 50414, 4, false));
        Assert.Equal(saved with { Issued = false, NeedsReview = false }, saved.AfterReview(4, 50414, 4, false));
        Assert.Null(saved.AfterReview(4, 50414, 3, false));
        Assert.Null(saved.AfterReview(4, 50414, 4, true));
        Assert.Null(saved.AfterReview(4, 50414, 5, false));
    }

    [Fact]
    public void A_bought_modules_receipt_grants_only_its_one_unit_and_an_issued_launch_is_not_repeated()
    {
        var saved = new ArtifactModule(4, 50414, 3);
        Assert.False(saved.CanLaunch(7, 50414, 4));
        Assert.False(saved.CanLaunch(4, 50415, 4));
        Assert.False(saved.CanLaunch(4, 50414, 3));
        Assert.False(saved.CanLaunch(4, 50414, 5));
        Assert.True(saved.CanLaunch(4, 50414, 4));
        Assert.False((saved with { Issued = true }).CanLaunch(4, 50414, 4));
        Assert.False(saved.Consumed(4, 50414, 3, true));
        Assert.False((saved with { Issued = true }).Consumed(4, 50414, 4, true));
        Assert.False((saved with { Issued = true }).Consumed(4, 50414, 3, false));
        Assert.True((saved with { Issued = true }).Consumed(4, 50414, 3, true));
    }

    [Fact]
    public void Continued_contribution_can_outlast_the_original_step_timeout()
    {
        var start = DateTime.UnixEpoch;
        var now = start.AddSeconds(82);
        Assert.False(MechObjectives.TimedOut(now, start.AddSeconds(80), start.AddSeconds(115), true));
        Assert.True(MechObjectives.TimedOut(now, start.AddSeconds(80), start.AddSeconds(115), false));
        Assert.True(MechObjectives.TimedOut(now, start.AddMinutes(10), start.AddSeconds(75), true));
    }

    [Fact]
    public void A_formula_tank_refills_empty_sprayers_and_a_field_scanner_accepts_gathered_materials()
    {
        var tank = new MechObjectives([new(99, 2014596, 10)]);
        var crystal = new MechObjectives([new(88, 2014717, 7)]);
        Assert.Equal(MechStation.Tank, tank.Station(false, false, 0));
        Assert.Equal(MechStation.None, tank.Station(false, true, 3));
        Assert.Equal(MechStation.None, tank.Station(true, false, 2));
        Assert.Equal(MechStation.None, crystal.Station(false, false, 0));
        Assert.Equal(MechStation.Scanner, crystal.Station(false, false, 2));
        Assert.False(MechObjectives.Supplied(MechStation.Tank, true, false));
        Assert.True(MechObjectives.Supplied(MechStation.Tank, false, true));
        Assert.False(MechObjectives.Supplied(MechStation.Scanner, false, true));
        Assert.True(MechObjectives.Supplied(MechStation.Scanner, true, false));
    }

    [Fact]
    public void Personal_resources_with_no_fixed_layout_are_resolved_by_their_own_event_object_and_live_slot()
    {
        var targets = new MechObjectives([new(0, 2014721, 4), new(0, 2014721, 4), new(18, 2014720, 3)]);
        Assert.Single(targets.Spawned[2014721]);
        Assert.Empty(targets.Spawned[2014720]);
        Assert.Single(targets.Placed[18]);
        Assert.Empty(targets.Placed[0]);
        Assert.NotEqual(MechObjectives.LiveKey(3), MechObjectives.LiveKey(4));
        Assert.NotEqual(18u, MechObjectives.LiveKey(18));
    }

    [Fact]
    public void A_late_no_licence_message_belongs_to_the_requested_unreceived_application()
    {
        Assert.True(MechObjectives.LicenceMissing(10894, true, false));
        Assert.False(MechObjectives.LicenceMissing(10894, false, false));
        Assert.False(MechObjectives.LicenceMissing(10894, true, true));
        Assert.False(MechObjectives.LicenceMissing(10838, true, false));
    }

    [Theory]
    [InlineData("Select Join Event to proceed.", "JOIN EVENT", true)]
    [InlineData("Select Join Event to proceed.", "Join FATE", false)]
    [InlineData("Select Join Event to proceed.", "Select", false)]
    [InlineData("Wähle „TEILNEHMEN“, um am Einsatz teilzunehmen.", "Teilnehmen", true)]
    [InlineData("Sélectionnez “Participer” pour y prendre part.", "Participer", true)]
    [InlineData("「JOIN EVENT」を押してください。", "JOIN EVENT", true)]
    [InlineData("Select Join Event to proceed.", "Participer", false)]
    [InlineData("", "JOIN EVENT", false)]
    public void The_ground_control_must_equal_the_exact_label_in_the_current_game_instruction(string instruction, string button, bool accepted)
        => Assert.Equal(accepted, MechObjectives.JoinButton(instruction, button));
}
