using System;
using System.Linq;
using System.Numerics;
using Provenance.Modules.Sightseeing.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The jump controller's decisions, ported case for case from grindless autosightseeinglog's console tests (with its author's
/// written permission). Dropped: its teleport-destination, map-marker and emote-pause cases (Provenance doesn't teleport to
/// reset a climb and has no emote pause).
/// </summary>
public class JumpControllerTests
{
    [Fact]
    public void Kugane_leg_44_the_lower_lip_is_not_the_previous_takeoff_without_a_supported_path()
    {
        Assert(Route(168, out var route));
        var lowerLip = new Vector3(-54.31f, 54.29f, -64.25f); // 13:06:06, after the failed startup.
        Equal(42, JumpPosition.NearestLeg(route, lowerLip, false, 43)); // Proximity alone is misleading.
        Assert(!JumpLanding.CanCorrect(lowerLip, route[42].Point, true, JumpFloorPath.Unavailable));
        Assert(!JumpLanding.RetainedFoothold(route, lowerLip, 43));
        Assert(JumpLanding.CanCorrect(lowerLip, route[42].Point, true, JumpFloorPath.Supported));
        Assert(!JumpLanding.CanCorrect(new(-54.28f, 53.66f, -64.28f), route[42].Point, true, JumpFloorPath.Unavailable));
    }

    [Fact]
    public void Kugane_leg_44_a_jump_flag_without_ascent_cannot_supply_a_usable_flight_arc()
    {
        var launch = new Vector3(-54.21f, 54.51f, -64.35f);
        var flight = new JumpFlight(launch, new(-55.5f, 55.13f, -62.6f), 0);
        JumpSample[] samples =
        [
            new(new(-54.23f, 54.51f, -64.33f), true, 0.017),
            new(new(-54.25f, 54.51f, -64.31f), true, 0.032),
            new(new(-54.27f, 54.51f, -64.29f), true, 0.048),
            new(new(-54.29f, 54.51f, -64.27f), true, 0.062),
            new(new(-54.31f, 54.29f, -64.25f), true, 0.077),
        ];
        foreach (var sample in samples.SkipLast(1))
            Equal(FlightDecision.Flying, flight.Check(sample));
        Equal(FlightDecision.Missed, flight.Check(samples[^1]));
        Assert(flight.Takeoff.HasValue && !flight.RoseFromLaunch);
        var trajectory = new JumpTrajectory();
        Assert(!trajectory.Observe(samples, new(launch, false, 0), 0.031f, out _));
        Equal(0, trajectory.Count);
    }

    [Fact]
    public void The_ornament_takeoff_aligns_the_observed_6cm_offset_before_a_short_preserved_run_up()
    {
        Assert(Route(168, out var route));
        var contact = new Vector3(-54.19f, 54.51f, -64.37f);
        var step = route[42];
        Assert(JumpPosition.OnPoint(contact, step.Point, JumpPosition.AlignMeters));
        Assert(JumpPosition.NeedsLandingAlignment(contact, step.Point, true, route[43], step.LandingTolerance));
        Assert(JumpLanding.CanCorrect(contact, step.Point, true, JumpFloorPath.Unavailable));
        Assert(!JumpPosition.NeedsLandingAlignment(step.Point, step.Point, true, route[43], step.LandingTolerance));
        Near(0.027f, JumpPhysics.LaunchDistance(route[43].RunUpSeconds), 0.001f);
        Assert(route[43].PreserveRunUp);
    }

    [Fact]
    public void The_upper_roof_route_follows_seven_successful_recorded_landings_and_excludes_the_final_fall()
    {
        Assert(Route(168, out var route));
        var flights = KuganeBalconyRecording.Flights(KuganeBalconyRecording.Read("kugane-upper-roof-20261018.csv"));
        Equal(9, flights.Count);
        var legs = new[] { 60, 61, 62, 64, 65, 68, 69 };
        for (var index = 0; index < legs.Length; index++)
        {
            var flight = flights[index + 1];
            var step = route[legs[index]];
            Assert(step.Jumps);
            Assert(Vector3.Distance(step.Point, flight[^1].Position) < 0.001f);
            var observer = new JumpFlight(flight[0].Position, step.Point, flight[0].Seconds,
                allowDescendingStartup: step.RunUpSlope < 0f);
            foreach (var sample in flight.Skip(1).SkipLast(1))
                Equal(FlightDecision.Flying, observer.Check(sample));
            Equal(FlightDecision.Touchdown, observer.Check(flight[^1]));
        }
        Assert(flights[^1][^1].Position.Y < flights[^1][0].Position.Y - 9f);
        Assert(route.Steps.All(step => Vector3.Distance(step.Point, flights[^1][^1].Position) > 0.1f));
        Equal(JumpStep.Walk(-44.24f, 77.25f, -65.65f), route[70]);
        Equal(JumpStep.Jump(-42.81f, 79.05f, -64.55f, 0.07f), route[71]);
        Assert(route[65].RunUpSeconds > 0f); // The 75.11m post needs a moving jump.
    }

    [Fact]
    public void The_recorded_downhill_roof_run_up_can_launch_while_still_detecting_real_falls()
    {
        Assert(Route(168, out var route));
        var frames = KuganeBalconyRecording.Read("kugane-upper-roof-20261018.csv");
        var launch = KuganeBalconyRecording.Flights(frames)[1][0];
        var from = route[59].Point;
        var step = route[60];
        var distance = JumpPhysics.LaunchDistance(step.RunUpSeconds);
        var runUp = new JumpRunUp(from, step.Point, distance, launch.Seconds - 0.12, step.RunUpSlope);
        Assert(step.PreserveRunUp && step.RunUpSlope < 0f);
        Equal(RunUpDecision.Fell, new JumpRunUp(from, step.Point, distance, launch.Seconds - 0.12).Check(launch));
        Equal(RunUpDecision.Jump, runUp.Check(launch));
        Equal(RunUpDecision.Fell, runUp.Check(launch with { Airborne = true }));
        Equal(RunUpDecision.Fell, runUp.Check(launch with { Position = launch.Position - Vector3.UnitY * 0.2f }));
    }

    [Fact]
    public void The_upper_roof_turn_back_has_its_actual_run_up_start_instead_of_net_displacement()
    {
        Assert(Route(168, out var route));
        var frames = KuganeBalconyRecording.Read("kugane-upper-roof-20261018.csv");
        var reversal = frames.Where(sample => sample.Seconds is >= 6.80 and <= 7.03).ToArray();
        Assert(reversal.All(sample => !sample.Airborne && Vector3.Distance(sample.Position, route[63].Point) < 0.001f));
        var takeoff = KuganeBalconyRecording.Flights(frames)[4][0];
        var runUp = Vector2.Distance(new(route[63].Point.X, route[63].Point.Z), new(takeoff.Position.X, takeoff.Position.Z));
        Near(runUp, JumpPhysics.LaunchDistance(route[64].RunUpSeconds), 0.002f);
        Assert(runUp > 0.5f); // The recorder's net displacement was only 0.214m.
    }

    [Fact]
    public void Downhill_jump_startup_cannot_hide_a_fall_or_a_later_descending_miss()
    {
        var flight = new JumpFlight(Vector3.Zero, new(3f, 1.46f, 0f), 0, allowDescendingStartup: true);
        Equal(FlightDecision.Flying, flight.Check(Sample(0.3f, -0.2f, 0.07, true)));
        Equal(FlightDecision.Missed, flight.Check(Sample(0.8f, -0.2f, 0.26, true)));
        var fall = new JumpFlight(Vector3.Zero, new(3f, 1.46f, 0f), 0, allowDescendingStartup: true);
        Equal(FlightDecision.Missed, fall.Check(Sample(0.5f, -0.5f, 0.1, true)));
        var arc = new JumpFlight(Vector3.Zero, new(3f, 1.46f, 0f), 0, allowDescendingStartup: true);
        Equal(FlightDecision.Flying, arc.Check(Sample(1f, 1.6f, 0.4, true)));
        Equal(FlightDecision.Missed, arc.Check(Sample(2f, 0.8f, 0.7, true)));
        var ordinary = new JumpFlight(Vector3.Zero, new(3f, 1.46f, 0f), 0);
        Equal(FlightDecision.Missed, ordinary.Check(Sample(0.3f, -0.2f, 0.07, true)));
    }

    [Fact]
    public void Kugane_leg_54_uses_the_recorded_two_hop_roof_entrance_with_reachable_landing_heights()
    {
        Assert(Route(168, out var route));
        var frames = KuganeBalconyRecording.Read("kugane-roof-entrance-20261018.csv");
        var flights = KuganeBalconyRecording.Flights(frames);
        Equal(2, flights.Count);
        var measured = new JumpArc(10.35f, 29.75f, 2.1f, 0.016f); // Preceding jump, 12:52:44.
        Assert(!measured.TryFlightSeconds(66.48f - frames[0].Position.Y, out _));
        for (var index = 0; index < flights.Count; index++)
        {
            var step = route[53 + index];
            var flight = flights[index];
            Assert(step.Jumps && step.PreserveRunUp && step.RunUpSeconds == 0f);
            Assert(Vector3.Distance(step.Point, flight[^1].Position) < 0.001f);
            Assert(measured.TryFlightSeconds(step.Point.Y - flight[0].Position.Y, out _));
            var observer = new JumpFlight(flight[0].Position, step.Point, flight[0].Seconds);
            foreach (var sample in flight.Skip(1).SkipLast(1))
                Equal(FlightDecision.Flying, observer.Check(sample));
            Equal(FlightDecision.Touchdown, observer.Check(flight[^1]));
            Assert(JumpPosition.OnPoint(flight[^1].Position, step.Point, JumpPosition.AlignMeters));
        }
        Equal(JumpStep.Walk(-54.75f, 67.27f, -63.7f), route[55]); // Rejoins the existing roof walk.
    }

    [Fact]
    public void Kugane_leg_40_settles_on_the_following_recorded_stair_foothold()
    {
        Assert(Route(168, out var route));
        var contact = new Vector3(-53.34f, 53.65f, -65.49f); // 12:48:25 live run.
        Assert(!JumpPosition.OnPoint(contact, route[39].Point, 1f));
        Equal(41, JumpPosition.FollowingWalkLeg(route, 39, contact, false));
        Assert(JumpLanding.CanCorrect(contact, route[41].Point, true, JumpFloorPath.Unavailable));
        Equal(-1, JumpPosition.FollowingWalkLeg(route, 39, contact, true));
        Equal(-1, JumpPosition.FollowingWalkLeg(route, 39, contact - Vector3.UnitY, false));
        Equal(-1, JumpPosition.FollowingWalkLeg(route, 39, route[44].Point, false)); // Beyond another jump.
        Equal(-1, JumpPosition.FollowingWalkLeg(route, 38, contact, false)); // Failed walk, not a hop.
    }

    [Fact]
    public void Roof_recovery_follows_a_pitched_surface_including_a_ridge_above_both_endpoints()
    {
        Vector3? Floor(Vector3 point)
        {
            var height = point.X <= 5f ? point.X * 1.1f : 5.5f - (point.X - 5f) * 0.7f;
            return MathF.Abs(point.Y - height) <= 0.4f ? new(point.X, height, point.Z) : null;
        }
        Assert(JumpRecoveryPath.TryCreate(Vector3.Zero, new(10f, 2f, 0f), Floor, (_, _) => true,
            out var path, out var failure));
        Equal(JumpRecoveryFailure.None, failure);
        Assert(path!.Points.Max(point => point.Y) > 5f);
        Assert(path.Contains(new(5f, 5.5f, 0f)));
        Assert(!path.Contains(new(5f, 4.5f, 0f))); // Falling below the roof stops recovery.
        Assert(!path.Contains(new(5f, 5.5f, 0.5f))); // So does leaving its supported corridor.
    }

    [Fact]
    public void Roof_recovery_rejects_missing_floor_gaps_obstacles_and_a_different_roof_under_the_target()
    {
        Vector3? Floor(Vector3 point) => new(point.X, 0f, point.Z);
        Assert(!JumpRecoveryPath.TryCreate(Vector3.Zero, new(10f, 0f, 0f), _ => null,
            (_, _) => true, out _, out var missing));
        Equal(JumpRecoveryFailure.FloorUnavailable, missing);
        Assert(!JumpRecoveryPath.TryCreate(Vector3.Zero, new(10f, 0f, 0f),
            point => point.X is > 4f and < 6f ? null : Floor(point), (_, _) => true, out _, out var gap));
        Equal(JumpRecoveryFailure.GapOrSlope, gap);
        Assert(!JumpRecoveryPath.TryCreate(Vector3.Zero, new(10f, 0f, 0f), Floor,
            (from, to) => !(from.X < 5f && to.X >= 5f), out _, out var wall));
        Equal(JumpRecoveryFailure.Obstacle, wall);
        Assert(!JumpRecoveryPath.TryCreate(Vector3.Zero, new(10f, 3f, 0f), Floor,
            (_, _) => true, out _, out var level));
        Equal(JumpRecoveryFailure.WrongLevel, level);
    }

    [Fact]
    public void Roof_recovery_requires_floor_beside_the_centre_line_and_rejects_cliffs()
    {
        Assert(!JumpRecoveryPath.TryCreate(Vector3.Zero, new(10f, 0f, 0f),
            point => MathF.Abs(point.Z) > 0.05f ? null : new(point.X, 0f, point.Z),
            (_, _) => true, out _, out var narrow));
        Equal(JumpRecoveryFailure.GapOrSlope, narrow);
        Assert(!JumpRecoveryPath.TryCreate(Vector3.Zero, new(10f, 3f, 0f),
            point => new(point.X, point.X < 5f ? 0f : 3f, point.Z),
            (_, _) => true, out _, out var cliff));
        Equal(JumpRecoveryFailure.GapOrSlope, cliff);
    }

    [Fact]
    public void Kugane_roof_recovery_selects_the_first_roof_takeoff_without_skipping_to_unvisited_jumps()
    {
        Assert(Route(168, out var route));
        var from = new Vector3(-56.83f, 38.70f, -70.07f);
        var target = route[25].Point;
        // A hypothetical connected roof tests the selection logic, not the game's collision mesh.
        Vector3? Floor(Vector3 point)
        {
            var height = float.Lerp(from.Y, target.Y, (point.X - from.X) / (target.X - from.X));
            return MathF.Abs(point.Y - height) <= 0.4f ? new(point.X, height, point.Z) : null;
        }
        var candidates = JumpRecoveryPath.Checkpoints(route, 29).ToArray();
        Assert(candidates.All(leg => leg <= 29 && !route[leg].Jumps && !route[leg].Drops));
        var selected = candidates.First(leg => JumpRecoveryPath.TryCreate(from, route[leg].Point,
            Floor, (_, _) => true, out _, out _));
        Equal(25, selected);
        Assert(!JumpRecoveryPath.Checkpoints(route, 24).Contains(25));
    }

    [Fact]
    public void Kugane_roof_miss_capped_speed_calibration_must_not_underestimate_the_intermediate_jump()
    {
        var model = new JumpLaunchModel(KuganeRoofRegression.Prior);
        Assert(model.TryPredict(0.360f, out var speed, out var startup));
        Assert(JumpArc.TryFit(KuganeRoofRegression.Miss, KuganeRoofRegression.Launch.Y, out var actual));
        Assert(actual.TryFlightSeconds(1.5f, out var seconds));
        var actualStartup = Vector2.Distance(new(KuganeRoofRegression.Launch.X, KuganeRoofRegression.Launch.Z), actual.TakeoffPosition);
        var range = speed * seconds + startup;
        var actualRange = actual.HorizontalSpeed * seconds + actualStartup;
        Near(actualRange, range, 0.10f);
        Assert(range > 3.412f + 0.15f); // The old prediction missed the ledge on this attempt.
    }

    [Fact]
    public void A_speed_ceiling_bounds_long_run_ups_without_flattening_acceleration_below_it()
    {
        var model = new JumpLaunchModel(KuganeRoofRegression.Prior);
        Assert(model.TryPredict(0.7f, out var capped, out _));
        Near(7.04f, capped, 0.01f);
        Assert(model.TryPredict(0.36f, out var accelerating, out _));
        Assert(accelerating > 6.4f && accelerating < capped);
        Assert(!model.TryPredict(1f, out _, out _));
    }

    [Fact]
    public void Manual_balcony_recording_contains_five_jumps_and_one_walk_off_drop()
    {
        var flights = KuganeBalconyRecording.Flights(KuganeBalconyRecording.Read());
        Equal(6, flights.Count);
        for (var index = 0; index < flights.Count; index++)
        {
            var flight = flights[index];
            Equal(index == 2, RecordedAirMotion.IsDrop(flight[0].Position.Y,
                flight.Max(sample => sample.Position.Y), flight[^1].Position.Y));
        }
    }

    [Fact]
    public void A_jump_to_a_lower_platform_still_records_a_jump_when_it_rises_first()
    {
        Assert(!RecordedAirMotion.IsDrop(28.1f, 29.57f, 26.6f));
        Assert(RecordedAirMotion.IsDrop(27.76f, 27.76f, 26.6f));
        Assert(!RecordedAirMotion.IsDrop(27.76f, 27.76f, 27.76f));
    }

    [Fact]
    public void The_balcony_route_uses_the_successful_recording_s_landings_and_drop_action()
    {
        Assert(Route(168, out var route));
        var recording = KuganeBalconyRecording.Read();
        var flights = KuganeBalconyRecording.Flights(recording);
        var legs = new[] { 15, 16, 17, 19, 20, 21 };
        Assert(Vector3.Distance(route[14].Point, recording[0].Position) < 0.001f);
        for (var index = 0; index < legs.Length; index++)
        {
            var step = route[legs[index]];
            Assert(Vector3.Distance(step.Point, flights[index][^1].Position) < 0.001f);
            Equal(index == 2, step.Drops);
            Equal(index != 2, step.Jumps);
            Equal(index != 2, step.PreserveRunUp);
        }

        Near(1.934f, JumpPhysics.LaunchDistance(route[15].RunUpSeconds), 0.001f);
        Near(0.047f, JumpPhysics.LaunchDistance(route[20].RunUpSeconds), 0.001f);
        Assert(route[24].Point.Y > route[23].Point.Y); // Rejoins the existing roof ascent.
    }

    [Fact]
    public void The_recorded_drop_is_followed_through_contact_without_an_upward_arc()
    {
        Assert(Route(168, out var route));
        var samples = KuganeBalconyRecording.Flights(KuganeBalconyRecording.Read())[2];
        var flight = new JumpFlight(samples[0].Position, route[17].Point, samples[0].Seconds);
        foreach (var sample in samples.Skip(1).SkipLast(1))
            Equal(FlightDecision.Flying, flight.Check(sample));
        Equal(FlightDecision.Touchdown, flight.Check(samples[^1]));
        Assert(JumpPosition.OnPoint(samples[^1].Position, route[17].Point, 0.01f));
    }

    [Fact]
    public void A_following_drop_does_not_bypass_alignment_at_its_starting_ledge()
    {
        Assert(Route(168, out var route));
        Assert(JumpPosition.NeedsLandingAlignment(route[16].Point + Vector3.UnitX * 0.25f,
            route[16].Point, true, route[17]));
    }

    [Fact]
    public void Kugane_balcony_miss_does_not_enter_ground_navigation_recovery()
    {
        Assert(Route(168, out var route));
        var actualContact = new Vector3(-45.14f, 26.60f, -79.51f);
        Assert(!JumpLanding.IsAtRouteGroundLevel(actualContact, route[0].Point));
        Assert(JumpLanding.IsAtRouteGroundLevel(new(-45.2f, 14.4f, -34.7f), route[0].Point));
        Assert(!JumpLanding.IsAtRouteGroundLevel(new(-45.2f, 5f, -34.7f), route[0].Point));
    }

    [Fact]
    public void Kugane_second_jump_stationary_landing_animation_frames_do_not_poison_the_arc()
    {
        Assert(JumpArc.TryFit(KuganeLaunchRegression.SecondJump, 15.48f, out var arc));
        Near(10.35f, arc.VerticalSpeed, 0.2f);
        Near(30f, arc.Gravity, 1f);
        Near(4.6f, arc.HorizontalSpeed, 0.15f);
        Assert(arc.TakeoffSeconds is > 0.06 and < 0.10);
        Assert(arc.Error < 0.04f);
    }

    [Fact]
    public void Kugane_high_landing_the_end_of_the_animation_is_not_part_of_the_flight()
    {
        Assert(JumpArc.TryFit(KuganeLaunchRegression.HighLanding, 19.21f, out var arc));
        Near(7.2f, arc.HorizontalSpeed, 0.15f);
        Near(30f, arc.Gravity, 1f);
    }

    [Fact]
    public void A_grounded_animation_tail_is_excluded_even_when_the_character_keeps_walking()
    {
        var flight = Arc(60);
        var contact = flight[^1];
        var tail = Enumerable.Range(1, 6).Select(index => new JumpSample(
            contact.Position + Vector3.UnitX * index * 0.05f, true, contact.Seconds + index / 60d));
        Assert(JumpArc.TryFit(flight.Concat(tail).ToArray(), 0f, out var arc));
        Near(10f, arc.VerticalSpeed, 0.01f);
        Near(20f, arc.Gravity, 0.01f);
        Near(4f, arc.HorizontalSpeed, 0.01f);
    }

    [Fact]
    public void Kugane_overshoot_earlier_arcs_predict_the_excessive_range_including_startup()
    {
        var trajectory = KuganeTrajectory();
        Assert(trajectory.TryRange(0.159f, 0.2f, out var predicted));
        Assert(JumpArc.TryFit(KuganeLaunchRegression.Overshoot, 17.21f, out var measured));
        Assert(measured.TryFlightSeconds(0.2f, out var duration));
        var startup = Vector2.Distance(new(-39.36f, -37.82f), measured.TakeoffPosition);
        Assert(startup is > 0.25f and < 0.4f);
        var actualRange = startup + measured.HorizontalSpeed * duration;
        Near(actualRange, predicted, 0.15f);
        var remaining = Vector2.Distance(new(-39.36f, -37.82f), new(-36.19f, -38.90f));
        Assert(predicted > remaining + 0.3f);
    }

    [Fact]
    public void An_apex_landing_tolerates_recorded_height_rounding()
    {
        Assert(new JumpArc(10.38f, 30f, 4f, 0f).TryFlightSeconds(1.8f, out _));
        Assert(!new JumpArc(10.38f, 30f, 4f, 0f).TryFlightSeconds(1.9f, out _));
    }

    [Fact]
    public void The_launch_model_does_not_extrapolate_far_outside_measured_run_ups()
    {
        Assert(!KuganeTrajectory().TryRange(1f, 0.2f, out _));
    }

    [Fact]
    public void Kugane_leg_4_actual_chained_landings_align_despite_an_unavailable_floor_ray()
    {
        Assert(Route(168, out var route));
        foreach (var actual in new[] { new Vector3(-39.47f, 17.21f, -37.82f), new(-39.45f, 17.21f, -37.85f), new(-39.46f, 17.21f, -37.83f) })
        {
            Assert(JumpPosition.NeedsLandingAlignment(actual, route[3].Point, true, route[4]));
            Assert(JumpLanding.CanCorrect(actual, route[3].Point, true, JumpFloorPath.Unavailable));
            Assert(JumpLanding.RetainedFoothold(route, actual, 3));
            Equal(3, JumpPosition.NearestLeg(route, actual, false, 3));
        }
    }

    [Fact]
    public void Kugane_leg_8_a_wide_supported_landing_gets_a_guarded_correction()
    {
        Assert(Route(168, out var route));
        var actual = new Vector3(-29.97f, 20.91f, -38.81f);
        Assert(JumpPosition.NeedsLandingAlignment(actual, route[7].Point, true, route[8]));
        Assert(JumpLanding.CanCorrect(actual, route[7].Point, true, JumpFloorPath.Unavailable));
        Assert(JumpLanding.RetainedFoothold(route, actual, 7));
    }

    [Fact]
    public void A_visible_gap_still_vetoes_landing_correction()
    {
        Assert(!JumpLanding.CanCorrect(new(0.2f, 0f, 0f), Vector3.Zero, true, JumpFloorPath.Blocked));
        Assert(!JumpLanding.CanCorrect(new(0.2f, 0f, 0f), Vector3.Zero, false, JumpFloorPath.Unavailable));
        Assert(!JumpLanding.CanCorrect(new(1.2f, 0f, 0f), Vector3.Zero, true, JumpFloorPath.Unavailable));
        Assert(!JumpLanding.CanCorrect(new(0.2f, -1f, 0f), Vector3.Zero, true, JumpFloorPath.Unavailable));
    }

    [Fact]
    public void Guarded_correction_stops_at_the_first_falling_frame()
    {
        var guard = new JumpCorrectionGuard(Vector3.Zero, new(0.3f, 0.02f, 0f));
        Assert(!guard.LostFooting(Sample(0.1f, 0.01f, 0.1)));
        Assert(guard.LostFooting(Sample(0.11f, 0f, 0.11, true)));
        Assert(guard.LostFooting(Sample(0.11f, -0.09f, 0.11)));
    }

    [Fact]
    public void A_lower_roof_is_a_real_fall_not_a_retained_foothold()
    {
        Assert(Route(168, out var route));
        Assert(!JumpLanding.RetainedFoothold(route, route[3].Point - Vector3.UnitY * 3f, 3));
        Assert(JumpLanding.RetainedFoothold(route, route[3].Point, 4));
    }

    [Fact]
    public void Kugane_log_all_three_railing_landings_continue_to_the_recorded_walk()
    {
        Assert(Route(168, out var route));
        foreach (var landing in new[] { new Vector3(-40.75f, 15.50f, -36.17f), new(-40.77f, 15.50f, -36.18f), new(-40.75f, 15.49f, -36.18f) })
        {
            Assert(JumpPosition.OnPoint(landing, route[1].Point, 1f));
            Assert(!JumpPosition.NeedsLandingAlignment(landing, route[1].Point, true, route[2]));
        }
    }

    [Fact]
    public void Kugane_log_flight_and_stable_grounding_accept_the_first_railing()
    {
        Assert(Route(168, out var route));
        var flight = new JumpFlight(new(-42.13f, 14.03f, -36.19f), route[1].Point, 0d);
        foreach (var sample in KuganeRegression.FirstJump)
            Equal(FlightDecision.Flying, flight.Check(sample));
        var contact = new JumpSample(new(-40.75f, 15.49f, -36.18f), false, 0.7);
        Equal(FlightDecision.Touchdown, flight.Check(contact));
        var grounding = new JumpGrounding();
        Assert(!grounding.Check(contact));
        Assert(grounding.Check(contact with { Seconds = 0.9 }));
        Assert(!JumpPosition.NeedsLandingAlignment(contact.Position, route[1].Point, true, route[2]));
    }

    [Fact]
    public void Kugane_log_the_real_arc_fits_after_excluding_grounded_animation_startup()
    {
        Assert(JumpArc.TryFit(KuganeRegression.FirstJump, 14.03f, out var arc));
        Assert(arc.VerticalSpeed is > 8f and < 12f);
        Assert(arc.Gravity is > 20f and < 40f);
        Assert(arc.HorizontalSpeed is > 1.9f and < 2.3f);
        Assert(arc.Error < 0.05f);
    }

    [Fact]
    public void Chained_jumps_still_require_alignment_to_their_recorded_launch_point()
    {
        var target = new Vector3(-40.42f, 15.43f, -36.18f);
        var actual = new Vector3(-40.75f, 15.50f, -36.18f);
        Assert(JumpPosition.NeedsLandingAlignment(actual, target, true, JumpStep.Jump(-39f, 17f, -36f, 0.08f)));
        Assert(JumpPosition.NeedsLandingAlignment(actual, target, true, null));
    }

    [Fact]
    public void A_walk_after_a_jump_does_not_excuse_a_wide_or_wrong_height_landing()
    {
        var next = JumpStep.Walk(1f, 0f, 0f);
        Assert(JumpPosition.NeedsLandingAlignment(new(0.8f, 0f, 0f), Vector3.Zero, true, next));
        Assert(JumpPosition.NeedsLandingAlignment(new(0.1f, -1f, 0f), Vector3.Zero, true, next));
    }

    [Fact]
    public void Primitive_collision_shapes_can_provide_a_floor_without_triangle_vertices()
    {
        Assert(JumpSurface.IsWalkable(Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.UnitY));
        Assert(!JumpSurface.IsWalkable(Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.UnitX));
        Assert(!JumpSurface.IsWalkable(Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero));
        Assert(JumpSurface.IsWalkable(Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, Vector3.Zero));
    }

    [Fact]
    public void Diagnostic_sampling_always_includes_takeoff_and_the_final_airborne_frame()
    {
        foreach (var count in new[] { 0, 1, 24, 26, 49, 80, 100, 144 })
        {
            var samples = Enumerable.Range(0, count).Select(index => Sample(index, 0f, index)).ToArray();
            var summary = JumpTrace.Summarize(samples).ToArray();
            Equal(Math.Min(25, count), summary.Length);
            if (count > 0)
            {
                Equal(samples[0], summary[0]);
                Equal(samples[^1], summary[^1]);
            }
        }
    }

    [Fact]
    public void Positive_short_run_ups_remain_moving_jumps()
    {
        foreach (var seconds in new[] { 0.01f, 0.02f, 0.05f, 0.08f })
            Assert(JumpPhysics.LaunchDistance(seconds) > 0f);
        Equal(0f, JumpPhysics.LaunchDistance(0f));
    }

    [Fact]
    public void No_movement_never_satisfies_the_run_up_watchdog()
    {
        Equal(RunUpDecision.TimedOut, RunUp().Check(Sample(0f, 0f, 2)));
    }

    [Fact]
    public void Upward_or_lateral_displacement_does_not_count_as_forward_run_up()
    {
        Equal(RunUpDecision.Continue, RunUp().Check(Sample(0f, 0.1f, 0.1)));
        Equal(RunUpDecision.OffLine, RunUp().Check(new(new(0f, 0f, 0.2f), false, 0.1)));
    }

    [Fact]
    public void Excessive_run_up_never_issues_a_jump()
    {
        Equal(RunUpDecision.Overshot, RunUp().Check(Sample(0.27f, 0f, 0.09)));
    }

    [Fact]
    public void Walking_off_the_source_ledge_aborts_takeoff()
    {
        Equal(RunUpDecision.Fell, RunUp().Check(Sample(0.15f, 0f, 0.1, true)));
        Equal(RunUpDecision.Fell, RunUp().Check(Sample(0.15f, -0.2f, 0.1)));
    }

    [Fact]
    public void Safe_run_up_room_bounds_even_an_uncalibrated_attempt()
    {
        Equal(RunUpDecision.Overshot, RunUp().Check(Sample(0.15f, 0f, 0.1), safeMeters: 0.1f));
    }

    [Fact]
    public void Observed_run_up_reaches_its_trigger()
    {
        Equal(RunUpDecision.Jump, RunUp().Check(Sample(0.15f, 0f, 0.1)));
    }

    [Fact]
    public void Uncalibrated_run_up_chooses_a_closer_earlier_frame()
    {
        Equal(RunUpDecision.Jump, RunUp().Check(Sample(0.1f, 0f, 0.1), nextTravel: 0.2f));
    }

    [Fact]
    public void A_stopped_short_run_up_does_not_launch_early()
    {
        Equal(RunUpDecision.Continue, RunUp().Check(Sample(0.1f, 0f, 0.1)));
    }

    [Fact]
    public void Cannot_accelerate_beyond_available_floor_to_reach_a_target()
    {
        Equal(RunUpDecision.NoLaunchWindow, RunUp().Check(Sample(0.15f, 0f, 0.1), 1f, 1.1f, 0.15f));
    }

    [Fact]
    public void Jumping_animation_cannot_hold_the_controller_forever()
    {
        var flight = Flight();
        flight.Check(Sample(0f, 0.2f, 0.1, true));
        Equal(FlightDecision.TimedOut, flight.Check(Sample(1f, 2f, 9, true)));
    }

    [Fact]
    public void Action_acceptance_cannot_substitute_for_observed_takeoff()
    {
        var flight = Flight();
        Equal(FlightDecision.WaitingForTakeoff, flight.Check(Sample(3.5f, 1f, 0.1)));
        Equal(FlightDecision.NeverTookOff, flight.Check(Sample(3.5f, 1f, 0.8)));
    }

    [Fact]
    public void Passing_above_target_remains_an_airborne_jump()
    {
        var flight = Flight();
        Equal(FlightDecision.Flying, flight.Check(Sample(0.1f, 0.2f, 0.1, true)));
        Equal(FlightDecision.Flying, flight.Check(Sample(3.5f, 2f, 0.3, true)));
        Assert(flight.Touchdown is null);
    }

    [Fact]
    public void First_contact_stops_steering_even_off_target()
    {
        var flight = Flight();
        flight.Check(Sample(1f, 2f, 0.2, true));
        Equal(FlightDecision.Touchdown, flight.Check(Sample(3f, 1f, 0.7)));
        Equal(new Vector3(3f, 1f, 0f), flight.Touchdown!.Value);
    }

    [Fact]
    public void A_descending_miss_stops_before_reaching_the_lower_roof()
    {
        var flight = Flight();
        flight.Check(Sample(1f, 2f, 0.2, true));
        Equal(FlightDecision.Missed, flight.Check(Sample(4f, 0.3f, 0.8, true)));
    }

    [Fact]
    public void Grounding_rejects_brief_flag_gaps_and_continued_sliding()
    {
        var grounding = new JumpGrounding();
        Assert(!grounding.Check(Sample(0f, 0f, 0)));
        Assert(!grounding.Check(Sample(0f, 0f, 0.1)));
        Assert(!grounding.Check(Sample(0f, 0f, 0.12, true)));
        Assert(!grounding.Check(Sample(0f, 0f, 0.2)));
        Assert(!grounding.Check(Sample(0.1f, 0f, 0.3)));
        Assert(grounding.Check(Sample(0.1f, 0f, 0.5)));
    }

    [Fact]
    public void Higher_platforms_and_lower_awnings_are_not_successful_landings()
    {
        Assert(!JumpPosition.OnPoint(new(0f, 4f, 0f), Vector3.Zero, 1f));
        Assert(!JumpPosition.OnPoint(new(0f, -5.5f, 0f), Vector3.Zero, 1f));
        Assert(JumpPosition.OnPoint(new(0.1f, 0.05f, 0f), Vector3.Zero, 0.12f));
    }

    [Fact]
    public void Recovery_cannot_skip_to_an_unvisited_point()
    {
        var route = new JumpRoute([JumpStep.Walk(0f, 0f, 0f), JumpStep.Jump(0.25f, 0f, 0f, 0f)], true);
        Equal(0, JumpPosition.NearestLeg(route, new(0.25f, 0f, 0f), false, 0));
        Equal(-1, JumpPosition.NearestLeg(route, Vector3.Zero, true, 1));
        Equal(-1, JumpPosition.NearestLeg(route, new(1.5f, 0f, 0f), false, 1));
    }

    [Fact]
    public void Fits_reject_insufficient_samples_and_wall_collisions()
    {
        Assert(!JumpArc.TryFit(Arc(60).Take(3).ToArray(), 0f, out _));
        var collision = Arc(60).Select(sample => sample with { Position = sample.Position with { X = Math.Min(sample.Position.X, 0.3f) } }).ToArray();
        Assert(!JumpArc.TryFit(collision, 0f, out _));
    }

    [Fact]
    public void Impossible_height_has_no_flight_time()
    {
        Assert(!new JumpArc(10f, 20f, 4f, 0f).TryFlightSeconds(3f, out _));
    }

    [Fact]
    public void No_unobserved_physics_are_assumed()
    {
        Assert(!new JumpTrajectory().TryRange(4f, 1f, out _));
    }

    [Fact]
    public void One_observation_cannot_determine_the_running_launch_model()
    {
        var trajectory = new JumpTrajectory();
        Assert(trajectory.Observe(Arc(60), Sample(0f, 0f, 0d), 0f, out _));
        Equal(1, trajectory.Count);
        Assert(!trajectory.TryRange(0.1f, 1f, out _));
    }

    [Fact]
    public void Calibration_resists_a_single_outlier()
    {
        var trajectory = new JumpTrajectory();
        Assert(trajectory.Observe(Arc(60, 2f), Sample(0f, 0f, 0d), 0.1f, out _));
        for (var index = 0; index < 4; index++)
            Assert(trajectory.Observe(Arc(60), Sample(0f, 0f, 0d), 0.4f, out _));
        var faster = Arc(60).Select(sample => sample with { Position = sample.Position with { X = sample.Position.X * 2f } }).ToArray();
        Assert(trajectory.Observe(faster, Sample(0f, 0f, 0d), 0.4f, out _));
        Assert(trajectory.TryRange(0.4f, 0f, out var range));
        Near(4f, range, 0.01f);
    }

    [Fact]
    public void Shiokaze_leg_16_the_room_scan_reaches_past_the_1_93m_balcony_run_up()
    {
        Assert(Route(168, out var route));
        var from = route[14].Point;
        var step = route[15];
        var meters = JumpPhysics.LaunchDistance(step.RunUpSeconds);
        Assert(JumpRunUp.RoomScanMeters(meters) - 0.05f > meters + JumpRunUp.SlackMeters);
        Equal(2f, JumpRunUp.RoomScanMeters(0.185f));
        var direction = Vector3.Normalize(new Vector3(step.Point.X - from.X, 0f, step.Point.Z - from.Z));
        var runUp = new JumpRunUp(from, step.Point, meters, 0d, step.RunUpSlope);
        var room = JumpRunUp.RoomScanMeters(meters) - 0.05f;
        // 10:45:24: 1.833m at 7.41 m/s is 0.10m short, and the next 17 ms frame lands at 1.957m.
        Equal(RunUpDecision.Continue, runUp.Check(new(from + direction * 1.833f, false, 0.53), safeMeters: room, nextTravel: 0.124f));
        var launch = new JumpSample(from + direction * 1.957f, false, 0.55);
        Equal(RunUpDecision.Overshot, runUp.Check(launch, safeMeters: 1.95f)); // The old 2m scan's room.
        Equal(RunUpDecision.Jump, runUp.Check(launch, safeMeters: room));
    }

    [Fact]
    public void Hunu_iliy_leg_23_the_landing_prediction_finds_no_launch_frame_within_the_recorded_run_up()
    {
        Assert(Route(300, out var route));
        Assert(!route.Recorded);
        // The twelve launches calibrated before the 10-31 12:44:54 refusal, and leg 22's first contact.
        var model = new JumpLaunchModel(
        [
            new(0f, 0.75f, 0.010f), new(0.197f, 5.39f, 0.353f), new(0.198f, 5.41f, 0.351f), new(0.084f, 4.21f, 0.259f),
            new(0.136f, 4.82f, 0.306f), new(0f, 2.09f, 0.096f), new(0f, 2.14f, 0.099f), new(0.172f, 5.08f, 0.337f),
            new(0.135f, 4.78f, 0.307f), new(0.151f, 4.96f, 0.317f), new(0.084f, 4.20f, 0.258f), new(0.084f, 4.20f, 0.258f),
        ]);
        var from = new Vector3(267.16f, 62.50f, -388.89f);
        var step = route[22];
        var meters = JumpPhysics.LaunchDistance(step.RunUpSeconds);
        Assert(new JumpArc(10.40f, 30f, 0f, 0f).TryFlightSeconds(step.Point.Y - from.Y, out var seconds));
        var direction = Vector3.Normalize(new Vector3(step.Point.X - from.X, 0f, step.Point.Z - from.Z));
        var predicted = new JumpRunUp(from, step.Point, meters, 0d);
        var decision = RunUpDecision.Continue;
        var along = 0f;
        for (var frame = 1; frame < 100 && decision == RunUpDecision.Continue; frame++)
        {
            var t = frame / 100d;
            along = (float)(14d * t * t);
            var nextAlong = (float)(14d * (t + 0.01d) * (t + 0.01d));
            Assert(model.TryPredict(along, out var speed, out var startup));
            Assert(model.TryPredict(nextAlong, out var nextSpeed, out var nextStartup));
            var position = from + direction * along;
            var remaining = Vector2.Distance(new(position.X, position.Z), new(step.Point.X, step.Point.Z));
            Assert(startup + speed * seconds < remaining - 0.25f); // Every frame lands well short of the point.
            decision = predicted.Check(new(position, false, t), startup + speed * seconds,
                nextStartup + nextSpeed * seconds + nextAlong - along);
        }

        Assert(decision is RunUpDecision.NoLaunchWindow or RunUpDecision.Overshot);
        Assert(along > meters);
        Equal(RunUpDecision.Jump, new JumpRunUp(from, step.Point, meters, 0d).Check(new(from + direction * 0.19f, false, 0.12)));
    }

    [Fact]
    public void A_refused_run_up_still_on_its_ledge_can_walk_back_to_where_it_started()
    {
        Assert(Route(168, out var route));
        var start = route[3].Point;
        var step = route[4];
        var runUp = new JumpRunUp(start, step.Point, JumpPhysics.LaunchDistance(step.RunUpSeconds), 0d, step.RunUpSlope);
        var refused = new Vector3(-39.22f, 17.21f, -37.82f); // 10-29 10:20:30 at 30 fps, 0.263m into the run-up.
        Equal(RunUpDecision.Overshot, runUp.Check(new(refused, false, 0.3)));
        Equal(-1, JumpPosition.NearestLeg(route, refused, false, 4)); // 0.36m out: the old recovery teleported.
        Assert(runUp.Supports(new(refused, false, 0.3)));
        Assert(!runUp.Supports(new(refused, true, 0.3)));
        Assert(!runUp.Supports(new(refused - Vector3.UnitY * 0.2f, false, 0.3)));
        Equal(3, JumpPosition.NearestLeg(route, start, false, 4));

        var roof = route[59].Point;
        var downhill = route[60];
        var sloped = new JumpRunUp(roof, downhill.Point, JumpPhysics.LaunchDistance(downhill.RunUpSeconds), 0d, downhill.RunUpSlope);
        var direction = Vector3.Normalize(new Vector3(downhill.Point.X - roof.X, 0f, downhill.Point.Z - roof.Z));
        var onSlope = roof + direction * 0.3f + Vector3.UnitY * (0.3f * downhill.RunUpSlope);
        Assert(sloped.Supports(new(onSlope, false, 0.3)));
        Assert(!sloped.Supports(new(onSlope with { Y = roof.Y }, false, 0.3)));
    }

    [Fact]
    public void At_30_fps_a_top_speed_run_up_jumps_on_the_nearer_frame_instead_of_overshooting_the_slack()
    {
        var runUp = new JumpRunUp(Vector3.Zero, new(4.5f, 0f, 0f), 1.934f, 0d);
        var shortFrame = Sample(1.834f, 0f, 0.5);
        Equal(RunUpDecision.Continue, runUp.Check(shortFrame, nextTravel: 0.247f)); // Fixed slack: 0.10m short is too early.
        Equal(RunUpDecision.Overshot, runUp.Check(Sample(1.834f + 0.247f, 0f, 0.533)));
        Equal(RunUpDecision.Jump, runUp.Check(shortFrame, nextTravel: 0.247f, frameTravel: 0.247f));
    }

    [Fact]
    public void Frame_aware_slack_leaves_60_fps_the_long_side_and_hitches_as_they_were()
    {
        var runUp = new JumpRunUp(Vector3.Zero, new(4.5f, 0f, 0f), 1.934f, 0d);
        Equal(RunUpDecision.Continue, runUp.Check(Sample(1.834f, 0f, 0.5), nextTravel: 0.124f, frameTravel: 0.124f));
        Equal(RunUpDecision.Jump, runUp.Check(Sample(1.884f, 0f, 0.5), nextTravel: 0.124f, frameTravel: 0.124f));
        Equal(RunUpDecision.Overshot, runUp.Check(Sample(1.934f + 0.1f, 0f, 0.5), nextTravel: 0.3f, frameTravel: 0.3f));
        Equal(RunUpDecision.Jump, runUp.Check(Sample(1.934f + 0.07f, 0f, 0.5), nextTravel: 0.3f, frameTravel: 0.3f));
        // A 100 ms hitch inflates the next-frame estimate, not the steady frame the slack follows.
        Equal(RunUpDecision.Continue, runUp.Check(Sample(1.784f, 0f, 0.5), nextTravel: 0.74f, frameTravel: 0.124f));
    }

    [Fact]
    public void The_climb_s_frame_rate_is_slow_only_when_run_ups_average_below_40_fps()
    {
        var thirty = new JumpFrameRate();
        for (var frame = 0; frame < 30; frame++)
            thirty.Add(0.038);
        Assert(thirty.IsSlow);
        Near(38f, (float)(thirty.AverageSeconds * 1000d), 0.01f);
        var sixty = new JumpFrameRate();
        for (var frame = 0; frame < 60; frame++)
            sixty.Add(frame == 30 ? 0.1 : 1d / 60d);
        Assert(!sixty.IsSlow);
        Assert(!new JumpFrameRate().IsSlow);
    }

    [Fact]
    public void Tower_route_still_reaches_the_summit()
    {
        Assert(Route(168, out var route));
        Equal(108, route.Length);
        Assert(route[^1].Point.Y > 107f);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(144)]
    public void Ballistic_fit_tolerates_delayed_takeoff_notification(int fps)
    {
        var delayed = Arc(fps).Where(sample => sample.Seconds >= 0.08).ToArray();
        Assert(JumpArc.TryFit(delayed, 0f, out var arc));
        Near(10f, arc.VerticalSpeed, 0.01f);
        Near(20f, arc.Gravity, 0.01f);
        Near(4f, arc.HorizontalSpeed, 0.01f);
        Assert(arc.TryFlightSeconds(1.8f, out var time));
        Near(1.8f, 10f * time - 10f * time * time, 0.001f);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(144)]
    public void Adaptive_launch_reaches_a_rising_3_5m_target(int fps)
    {
        var trajectory = new JumpTrajectory();
        Assert(trajectory.Observe(Arc(fps, 2f), Sample(0f, 0f, 0d), 0.1f, out _));
        Assert(trajectory.Observe(Arc(fps, 5f), Sample(0f, 0f, 0d), 0.625f, out _));
        var velocity = new JumpVelocity(Sample(0f, 0f, 0));
        var runUp = new JumpRunUp(Vector3.Zero, new(3.5f, 1.8f, 0f), 0.148f, 0d);
        for (var frame = 1; frame < fps; frame++)
        {
            var t = frame / (double)fps;
            var position = (float)(10d * t * t); // 20 m/s² on the source platform
            var sample = Sample(position, 0f, t);
            velocity.Add(sample);
            var nextTravel = (velocity.Speed + velocity.NextSpeed) * 0.5f / fps;
            Assert(trajectory.TryRange(position, 1.8f, out var range));
            Assert(trajectory.TryRange(position + nextTravel, 1.8f, out var next));
            var decision = runUp.Check(sample, range, next + nextTravel, 0.75f);
            if (decision == RunUpDecision.Continue) continue;
            Equal(RunUpDecision.Jump, decision);
            Near(3.5f, position + range, 0.25f);
            return;
        }
        throw new Exception("Never selected a launch frame");
    }

    [Theory]
    [InlineData(60)]
    [InlineData(100)]
    [InlineData(144)]
    public void First_roof_overshoot_selects_a_shorter_run_up(int fps)
    {
        var model = new JumpLaunchModel(KuganeRoofRegression.Prior);
        var from = new Vector3(-49.24f, 43.81f, -70.37f);
        var target = KuganeRoofRegression.Target;
        var direction = Vector3.Normalize(new Vector3(target.X - from.X, 0f, target.Z - from.Z));
        var runUp = new JumpRunUp(from, target, 0.370f, 0d);
        Assert(JumpArc.TryFit(KuganeRoofRegression.Miss, from.Y, out var heldOut));
        Assert(heldOut.TryFlightSeconds(target.Y - from.Y, out var seconds));
        for (var frame = 1; frame < fps; frame++)
        {
            var t = frame / (double)fps;
            var distance = (float)(14d * t * t);
            var nextDistance = (float)(14d * (t + 1d / fps) * (t + 1d / fps));
            Assert(model.TryPredict(distance, out var speed, out var startup));
            Assert(model.TryPredict(nextDistance, out var nextSpeed, out var nextStartup));
            var range = startup + speed * seconds;
            var decision = runUp.Check(new(from + direction * distance, false, t), range, nextStartup + nextSpeed * seconds + nextDistance - distance);
            if (decision == RunUpDecision.Continue) continue;
            Equal(RunUpDecision.Jump, decision);
            Assert(distance < 0.360f);
            Near(Vector2.Distance(new(from.X, from.Z), new(target.X, target.Z)), distance + range, 0.15f);
            return;
        }
        throw new Exception("Never selected a launch frame");
    }

    [Theory]
    [InlineData(60)]
    [InlineData(100)]
    [InlineData(144)]
    public void Kugane_overshoot_chooses_an_earlier_launch_from_real_prior_arcs(int fps)
    {
        var trajectory = KuganeTrajectory();
        var from = new Vector3(-39.51f, 17.21f, -37.77f);
        var target = new Vector3(-36.19f, 17.41f, -38.90f);
        var direction = Vector3.Normalize(new Vector3(target.X - from.X, 0f, target.Z - from.Z));
        var runUp = new JumpRunUp(from, target, 0.148f, 0d);
        for (var frame = 1; frame < fps; frame++)
        {
            var t = frame / (double)fps;
            var distance = (float)(14d * t * t);
            var nextDistance = (float)(14d * (t + 1d / fps) * (t + 1d / fps));
            Assert(trajectory.TryRange(distance, target.Y - from.Y, out var range));
            Assert(trajectory.TryRange(nextDistance, target.Y - from.Y, out var next));
            var decision = runUp.Check(new(from + direction * distance, false, t), range, next + nextDistance - distance);
            if (decision == RunUpDecision.Continue) continue;
            Equal(RunUpDecision.Jump, decision);
            Assert(distance < 0.148f);
            Near(Vector2.Distance(new(from.X, from.Z), new(target.X, target.Z)), distance + range, 0.15f);
            return;
        }
        throw new Exception("Never selected a launch frame");
    }

    /// <summary>grindless numbers vistas by the Adventure sheet's row index plus one.</summary>
    private static bool Route(int grindlessNumber, out JumpRoute route)
    {
        route = JumpRoutes.For(JumpRoutes.Row(grindlessNumber)) ?? default;
        return route.Steps != null;
    }

    private static JumpSample Sample(float x, float y, double seconds, bool airborne = false) => new(new(x, y, 0f), airborne, seconds);

    private static JumpTrajectory KuganeTrajectory()
    {
        var trajectory = new JumpTrajectory();
        Assert(trajectory.Observe(KuganeRegression.FirstJump, new(new(-42.13f, 14.03f, -36.19f), false, 0), 0f, out _));
        Assert(trajectory.Observe(KuganeLaunchRegression.SecondJump, new(new(-40.68f, 15.48f, -36.05f), false, 0), 0.111f, out _));
        return trajectory;
    }

    private static JumpRunUp RunUp() => new(Vector3.Zero, new(3.5f, 1f, 0f), 0.148f, 0d);
    private static JumpFlight Flight() => new(Vector3.Zero, new(3.5f, 1f, 0f), 0d);

    private static JumpSample[] Arc(int fps, float airSpeed = 4f) => Enumerable.Range(1, (int)(0.7 * fps)).Select(index =>
    {
        var t = index / (double)fps;
        return Sample((float)(airSpeed * t), (float)(10d * t - 10d * t * t), t, true);
    }).ToArray();

    private static void Assert(bool condition) => Xunit.Assert.True(condition);
    private static void Equal<T>(T expected, T actual) => Xunit.Assert.Equal(expected, actual);
    private static void Near(float expected, float actual, float tolerance) => Xunit.Assert.InRange(actual, expected - tolerance, expected + tolerance);
}
