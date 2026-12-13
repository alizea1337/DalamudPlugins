using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Modules.Sightseeing.Logic;
using Xunit;
using static Provenance.Modules.Sightseeing.Logic.JumpStep;

namespace Provenance.Tests;

/// <summary>
/// The climb's state machine against a small simulated character: it runs at 6 and walks at 2.4 a second along the heading
/// it is given, jumps at 10.4 up with gravity 30, and lands on flat ground. These prove the order of steps and every bound
/// (grindless never tested its climb loop); only an in-game climb proves the real timing.
/// </summary>
public class JumpClimbTests
{
    private sealed class Ground : IJumpGround
    {
        public JumpFloorPath Walk = JumpFloorPath.Supported;
        public float? Room;
        public bool FlatRoof;
        public float? RunUpRoom(Vector3 from, Vector3 target, float scanMeters, float slope) => Room;
        public JumpFloorPath InspectWalk(Vector3 from, Vector3 to)
            => Vector3.Distance(from, to) > 2f || MathF.Abs(from.Y - to.Y) > 0.3f ? JumpFloorPath.Blocked : Walk;
        public Vector3? FloorNear(Vector3 expected) => FlatRoof ? expected : null;
        public bool Clear(Vector3 from, Vector3 to) => true;
    }

    private sealed class Sim(Vector3 start)
    {
        public Vector3 P = start;
        public double T = 100;
        public bool Air, Mounted, Buff, Stuck, NeverTakesOff, CanDismount = true, GameTakesJump = true;
        public int TakeOffEvery = 1;
        public float Floor;
        /// <summary>Taken presses leave the ground this late (seconds).</summary>
        public double TakeOffDelay;
        /// <summary>In the air the character keeps this velocity and ignores steering.</summary>
        public Vector3? AirVelocity;
        /// <summary>Added to every step on the ground (a slope or a shove).</summary>
        public Vector3 Drift;
        private double takeOffAt = double.NaN;
        public Vector3 Stand = new(1000, 0, 0);
        public int Presses, Dismounts, Turns;
        public float Facing;
        public bool MovedFacingAway;
        private float vy;

        public JumpSeen Seen => new(P, Air, T, Mounted, Buff, Vector3.Distance(P, Stand) < 0.5f, Facing);

        public void Apply(JumpOrder o, JumpClimb climb)
        {
            if (o.Dismount)
            {
                Dismounts++;
                if (CanDismount) Mounted = false;
            }
            if (o.PressJump)
            {
                Presses++;
                var taken = GameTakesJump && Presses % TakeOffEvery == 0;
                climb.Pressed(taken);
                if (taken && !NeverTakesOff && !Air) takeOffAt = T + TakeOffDelay;
            }
            if (!double.IsNaN(takeOffAt) && T >= takeOffAt)
            {
                takeOffAt = double.NaN;
                Air = true;
                vy = 10.4f;
            }
            if (o.Face)
            {
                Turns++;
                Facing = o.Heading;
            }
            const float dt = 1 / 60f;
            if (Air && AirVelocity is { } carried) P += carried * dt;
            else if (o.Move != JumpMove.None && !Stuck)
            {
                P += Drift * dt;
                // From standing, input more than a quarter turn off the facing would back-pedal in the game.
                if (!Air && MathF.Abs(Heading.Wrap(o.Heading - Facing)) > MathF.PI / 2) MovedFacingAway = true;
                P += Heading.Direction(o.Heading) * (o.Move == JumpMove.Run ? 6f : 2.4f) * dt;
                Facing = o.Heading;
            }
            if (Air)
            {
                P.Y += vy * dt;
                vy -= 30 * dt;
                if (P.Y <= Floor)
                {
                    P.Y = Floor;
                    Air = false;
                }
            }
            T += dt;
        }
    }

    private static readonly JumpRoute Flat = new(
    [
        Walk(0, 0, 0), Walk(3, 0, 0), Jump(5, 0, 0, 0f), Walk(5.5f, 0, 0), Jump(8, 0, 0, 0.1f),
    ], Recorded: false);

    private static (JumpClimb Climb, List<string> Lines) Run(JumpRoute route, Sim sim, Ground? ground = null, int startLeg = 0, int frames = 60 * 600)
    {
        var climb = new JumpClimb(route, ground ?? new Ground(), sim.Stand);
        var lines = new List<string>();
        climb.Start(startLeg, sim.T);
        for (var i = 0; i < frames && !climb.Finished; i++)
        {
            sim.Apply(climb.Next(sim.Seen), climb);
            while (climb.TakeLine() is { } line) lines.Add(line);
        }
        return (climb, lines);
    }

    [Fact]
    public void A_clean_climb_walks_jumps_and_steps_into_the_vista_at_the_top()
    {
        var sim = new Sim(Vector3.Zero) { Stand = new Vector3(9, 0, 0) };
        var (climb, lines) = Run(Flat, sim);
        Assert.Equal(JumpEnd.Top, climb.End);
        Assert.Equal(0, climb.Misses);
        Assert.Equal(2, sim.Presses);
        Assert.Equal(2, lines.Count(l => l.StartsWith("jump leg")));
        Assert.True(Vector3.Distance(sim.P, sim.Stand) < 0.5f);
    }

    [Fact]
    public void A_step_that_starts_facing_away_turns_on_the_spot_first()
    {
        // The route doubles back: the walk back to the second jump's takeoff starts facing the wrong way.
        var route = new JumpRoute([Walk(0, 0, 0), Walk(3, 0, 0), Walk(1, 0, 0), Jump(-1, 0, 0, 0f)], Recorded: false);
        var sim = new Sim(Vector3.Zero) { Facing = MathF.PI, Stand = new Vector3(-2, 0, 0) };
        var (climb, _) = Run(route, sim);
        Assert.Equal(JumpEnd.Top, climb.End);
        Assert.False(sim.MovedFacingAway);
        Assert.True(sim.Turns >= 2);
    }

    [Fact]
    public void A_jump_line_carries_the_run_up_launch_speed_landing_error_and_frame_rate()
    {
        var (_, lines) = Run(Flat, new Sim(Vector3.Zero) { Stand = new Vector3(9, 0, 0) });
        var line = lines.Last(l => l.StartsWith("jump leg 5/5"));
        Assert.Contains("run-up", line);
        Assert.Contains("launch speed", line);
        Assert.Contains("across", line);
        Assert.Contains("fps", line);
    }

    [Fact]
    public void A_jump_that_never_leaves_the_ground_is_tried_three_times_then_the_climb_ends_on_that_leg()
    {
        var sim = new Sim(Vector3.Zero) { NeverTakesOff = true };
        var (climb, _) = Run(Flat, sim);
        Assert.Equal(JumpEnd.LegFailed, climb.End);
        Assert.Equal(2, climb.FailedLeg);
        Assert.Equal(JumpClimb.MostMissesOnALeg, sim.Presses);
    }

    [Fact]
    public void A_press_the_game_refuses_counts_as_a_miss()
    {
        var sim = new Sim(Vector3.Zero) { GameTakesJump = false };
        var (climb, lines) = Run(Flat, sim);
        Assert.Equal(JumpEnd.LegFailed, climb.End);
        Assert.Equal(3, sim.Presses);
        Assert.Contains(lines, l => l.Contains("refused the jump"));
    }

    [Fact]
    public void A_walk_that_makes_no_headway_stops_and_the_climb_ends_within_its_bounds()
    {
        var sim = new Sim(Vector3.Zero) { Stuck = true };
        var started = sim.T;
        var (climb, lines) = Run(Flat, sim);
        Assert.True(climb.Finished, string.Join("\n", lines.Take(30)));
        Assert.Equal(JumpEnd.LegFailed, climb.End);
        Assert.Equal(1, climb.FailedLeg);
        Assert.True(sim.T - started < 3 * (JumpClimb.StallLimit + 1) + 1, $"took {sim.T - started:0.0} s");
    }

    [Fact]
    public void Sprint_that_never_wears_off_is_waited_for_at_most_its_bound_per_try()
    {
        var sim = new Sim(Vector3.Zero) { Buff = true };
        var started = sim.T;
        var (climb, lines) = Run(Flat, sim);
        Assert.Equal(JumpEnd.LegFailed, climb.End);
        Assert.Equal(0, sim.Presses);
        Assert.Contains(lines, l => l.Contains("Sprint or Peloton"));
        Assert.InRange(sim.T - started, 3 * JumpClimb.BuffLimit, 3 * JumpClimb.BuffLimit + 20);
    }

    [Fact]
    public void A_mount_that_wont_let_go_ends_the_climb_after_four_tries()
    {
        var sim = new Sim(Vector3.Zero) { Mounted = true, CanDismount = false };
        var (climb, _) = Run(Flat, sim);
        Assert.Equal(JumpEnd.CantDismount, climb.End);
        Assert.Equal(JumpClimb.MostDismounts, sim.Dismounts);
    }

    [Fact]
    public void The_climb_has_a_total_bound()
    {
        var climb = new JumpClimb(Flat, new Ground(), Vector3.Zero);
        climb.Start(0, 0);
        climb.Next(new JumpSeen(Vector3.Zero, false, JumpClimb.Limit.TotalSeconds + 1, false, false, false));
        Assert.Equal(JumpEnd.TookTooLong, climb.End);
    }

    [Fact]
    public void A_fall_to_street_level_asks_for_the_entrance_once_then_strands()
    {
        // The second jump lands three up, beyond this character's reach: it lands back on the street each time.
        var route = new JumpRoute([Walk(0, 0, 0), Walk(1, 0, 0), Jump(4, 3, 0, 0f)], Recorded: false);
        var sim = new Sim(Vector3.Zero);
        var ground = new Ground { Walk = JumpFloorPath.Blocked };
        var (climb, _) = Run(route, sim, ground);
        Assert.Equal(JumpEnd.NeedsEntrance, climb.End);
        // The run travels back to the entrance; the climb keeps its misses.
        sim.P = Vector3.Zero;
        climb.ResumeAfterTravel(0, sim.T);
        for (var i = 0; i < 60 * 120 && !climb.Finished; i++) sim.Apply(climb.Next(sim.Seen), climb);
        Assert.Equal(JumpEnd.Stranded, climb.End);
        Assert.Equal(2, climb.Misses);
    }

    [Fact]
    public void Eight_misses_across_legs_end_the_climb()
    {
        // The game takes every third press: each jump is missed twice (under the three for a leg), so the eighth miss comes on the fourth jump (leg 4).
        var steps = new List<JumpStep> { Walk(0, 0, 0) };
        for (var i = 1; i <= 6; i++) steps.Add(Jump(i * 2, 0, 0, 0f));
        var sim = new Sim(Vector3.Zero) { TakeOffEvery = 3 };
        var (climb, _) = Run(new JumpRoute(steps.ToArray(), Recorded: false), sim);
        Assert.Equal(JumpEnd.TooManyMisses, climb.End);
        Assert.Equal(JumpClimb.MostMisses, climb.Misses);
        Assert.Equal(4, climb.FailedLeg);
    }

    [Fact]
    public void A_climb_resumes_only_on_a_leg_it_stands_on_with_floor_it_can_see()
    {
        var route = JumpRoutes.For(JumpRoutes.Row(168))!.Value;
        var ground = new Ground();
        Assert.Equal(3, JumpClimb.StandingLeg(route, ground, route[3].Point, false));
        Assert.Equal(-1, JumpClimb.StandingLeg(route, ground, route[3].Point, true));
        Assert.Equal(-1, JumpClimb.StandingLeg(route, ground, route[3].Point - Vector3.UnitY * 3, false));
        Assert.Equal(-1, JumpClimb.StandingLeg(route, ground, route[30].Point, false, lastAllowedLeg: 20));
    }

    [Fact]
    public void Getting_on_a_mount_during_the_climb_ends_it_instead_of_fighting_the_mount()
    {
        var sim = new Sim(Vector3.Zero) { Stand = new Vector3(9, 0, 0) };
        var climb = new JumpClimb(Flat, new Ground(), sim.Stand);
        climb.Start(0, sim.T);
        for (var i = 0; i < 60 * 60 && !climb.Finished; i++)
        {
            if (climb.Leg >= 2) sim.Mounted = true;
            sim.Apply(climb.Next(sim.Seen), climb);
        }
        Assert.Equal(JumpEnd.Mounted, climb.End);
        Assert.Equal(0, sim.Dismounts);
    }

    [Fact]
    public void A_climb_that_starts_mounted_still_gets_off_first()
    {
        var sim = new Sim(Vector3.Zero) { Mounted = true, Stand = new Vector3(9, 0, 0) };
        var (climb, _) = Run(Flat, sim);
        Assert.Equal(JumpEnd.Top, climb.End);
        Assert.Equal(1, sim.Dismounts);
    }

    [Fact]
    public void A_walk_into_the_vista_that_stalls_ends_as_a_failure_not_at_the_top()
    {
        var sim = new Sim(Vector3.Zero) { Stand = new Vector3(9, 0, 0) };
        var climb = new JumpClimb(Flat, new Ground(), sim.Stand);
        climb.Start(0, sim.T);
        for (var i = 0; i < 60 * 120 && !climb.Finished; i++)
        {
            // A wall between the top and the spot.
            if (climb.Leg >= Flat.Length) sim.Stuck = true;
            sim.Apply(climb.Next(sim.Seen), climb);
        }
        Assert.Equal(JumpEnd.IntoFailed, climb.End);
    }

    [Fact]
    public void A_spot_far_above_the_top_that_the_climb_did_not_reach_is_no_top()
    {
        // The route's top is one place, the character (after a slip) another: the spot is out of reach of a straight walk.
        var route = new JumpRoute([Walk(0, 0, 0), Walk(3, 0, 0)], Recorded: false);
        var sim = new Sim(Vector3.Zero) { Stand = new Vector3(3, 10, 0) };
        var climb = new JumpClimb(route, new Ground(), sim.Stand);
        climb.Start(0, sim.T);
        for (var i = 0; i < 60 * 60 && !climb.Finished; i++)
        {
            if (climb.Leg >= route.Length) sim.P = new Vector3(20, 0, 0);
            sim.Apply(climb.Next(sim.Seen), climb);
        }
        Assert.Equal(JumpEnd.IntoFailed, climb.End);
    }

    [Fact]
    public void A_jump_that_has_not_left_the_ground_after_a_fifth_of_a_second_is_never_steered_again()
    {
        var route = new JumpRoute([Walk(0, 0, 0), Walk(1, 0, 0), Jump(3, 0, 0, 0f)], Recorded: false);
        var sim = new Sim(Vector3.Zero) { TakeOffDelay = 0.3, Stand = new Vector3(4, 0, 0) };
        var climb = new JumpClimb(route, new Ground(), sim.Stand);
        climb.Start(0, sim.T);
        double pressedAt = double.NaN;
        bool steeredLate = false, tookOff = false, landed = false;
        for (var i = 0; i < 60 * 30 && !climb.Finished && !landed; i++)
        {
            var order = climb.Next(sim.Seen);
            if (order.PressJump && double.IsNaN(pressedAt)) pressedAt = sim.T;
            if (!double.IsNaN(pressedAt) && sim.T - pressedAt > 0.2 && order.Move != JumpMove.None) steeredLate = true;
            sim.Apply(order, climb);
            tookOff |= sim.Air;
            landed = tookOff && !sim.Air;
        }
        Assert.True(landed);
        Assert.False(steeredLate);
    }

    [Fact]
    public void Near_or_past_its_landing_point_a_jump_gives_no_input_so_a_touch_of_the_ledge_cant_send_it_back()
    {
        // Seen in game: a landing at the jump's apex height touched the post exactly over the point, and the aim at the point,
        // just behind the character, became its new direction off the post. In the air the game ignores input anyway.
        var route = new JumpRoute([Walk(0, 0, 0), Walk(1, 0, 0), Jump(3, 0, 0, 0f)], Recorded: false);
        var sim = new Sim(Vector3.Zero) { Stand = new Vector3(4, 0, 0) };
        var climb = new JumpClimb(route, new Ground(), sim.Stand);
        climb.Start(0, sim.T);
        var steeredNear = false;
        var flewNear = false;
        for (var i = 0; i < 60 * 30 && !climb.Finished; i++)
        {
            var order = climb.Next(sim.Seen);
            var near = JumpPosition.Across(sim.P, new Vector3(3, 0, 0)) <= 0.35f || sim.P.X > 3f;
            if (sim.Air && near)
            {
                flewNear = true;
                if (order.Move != JumpMove.None) steeredNear = true;
            }
            sim.Apply(order, climb);
        }
        Assert.True(flewNear);
        Assert.False(steeredNear);
    }

    [Fact]
    public void A_hop_onto_a_step_beside_the_takeoff_is_still_steered_onto_it()
    {
        // Seen in game: a standing hop onto a ridge 0.1 across and 0.46 up. Held from the takeoff on, it went straight up and
        // came back down where it started, three times.
        var route = new JumpRoute([Walk(0, 0, 0), Jump(0.2f, 0, 0, 0f)], Recorded: false);
        var sim = new Sim(Vector3.Zero) { Stand = new Vector3(4, 0, 0) };
        var climb = new JumpClimb(route, new Ground(), sim.Stand);
        climb.Start(0, sim.T);
        var steeredInAir = false;
        for (var i = 0; i < 60 * 30 && !climb.Finished; i++)
        {
            var order = climb.Next(sim.Seen);
            if (sim.Air && order.Move != JumpMove.None) steeredInAir = true;
            sim.Apply(order, climb);
        }
        Assert.True(steeredInAir);
    }

    [Fact]
    public void A_hop_that_lands_just_below_its_point_on_an_unmapped_roof_walks_the_rest_and_goes_on()
    {
        // Seen in game: a standing hop onto a sloping roof came down 0.21 across and 0.14 below its recorded point, where the
        // rays see no floor. Counted as a miss, the climb had no way back; kept where it landed, the next standing hop, timed
        // from the point, came down short.
        var route = new JumpRoute([Walk(0, 0, 0), Jump(1.5f, 0.14f, 0, 0f), Jump(3, 0.14f, 0, 0f)], Recorded: true);
        var sim = new Sim(Vector3.Zero) { Stand = new Vector3(9, 0, 0), AirVelocity = new Vector3(1.86f, 0, 0) };
        var (_, lines) = Run(route, sim, new Ground { Walk = JumpFloorPath.Unavailable }, frames: 60 * 5);
        Assert.Contains(lines, l => l.StartsWith("jump leg 2/3: Touchdown"));
        Assert.Contains(lines, l => l.StartsWith("leg 2: no floor seen under the landing (Unavailable); walking the 0.17 to the point"));
        Assert.Contains(lines, l => l.StartsWith("leg 2 align: reached"));
        Assert.DoesNotContain(lines, l => l.StartsWith("leg 2/3 missed"));
        Assert.Contains(lines, l => l.StartsWith("jump leg 3/3"));
    }

    [Fact]
    public void A_hop_whose_walk_to_its_point_on_an_unmapped_roof_gets_nowhere_keeps_the_foothold()
    {
        var route = new JumpRoute([Walk(0, 0, 0), Jump(1.5f, 0.14f, 0, 0f), Jump(3, 0.14f, 0, 0f)], Recorded: true);
        var sim = new Sim(Vector3.Zero) { Stand = new Vector3(9, 0, 0), AirVelocity = new Vector3(1.86f, 0, 0) };
        var climb = new JumpClimb(route, new Ground { Walk = JumpFloorPath.Unavailable }, sim.Stand);
        var lines = new List<string>();
        climb.Start(0, sim.T);
        for (var i = 0; i < 60 * 30 && !climb.Finished; i++)
        {
            sim.Apply(climb.Next(sim.Seen), climb);
            while (climb.TakeLine() is { } line)
            {
                lines.Add(line);
                // The roof won't let the character up the last bit; free again for the next hop.
                if (line.StartsWith("leg 2: no floor seen")) sim.Stuck = true;
                if (line.StartsWith("leg 2: keeping")) sim.Stuck = false;
            }
        }
        Assert.Contains(lines, l => l.StartsWith("leg 2 align: MISSED"));
        Assert.Contains(lines, l => l == "leg 2: keeping the foothold");
        Assert.DoesNotContain(lines, l => l.StartsWith("leg 2/3 missed"));
        Assert.Contains(lines, l => l.StartsWith("jump leg 3/3"));
    }

    [Fact]
    public void A_hop_that_lands_above_its_point_on_an_unmapped_roof_doesnt_walk_down_to_it()
    {
        // Downhill over a floor the rays can't see could go over the roof's edge before the guard notices.
        var route = new JumpRoute([Walk(0, 0, 0), Jump(1.5f, -0.14f, 0, 0f), Jump(3, -0.14f, 0, 0f)], Recorded: true);
        var sim = new Sim(Vector3.Zero) { Stand = new Vector3(9, 0, 0), AirVelocity = new Vector3(1.86f, 0, 0) };
        var (_, lines) = Run(route, sim, new Ground { Walk = JumpFloorPath.Unavailable }, frames: 60 * 5);
        Assert.Contains(lines, l => l.StartsWith("jump leg 2/3: Touchdown"));
        Assert.DoesNotContain(lines, l => l.StartsWith("leg 2: no floor seen"));
        Assert.Contains(lines, l => l.StartsWith("leg 2: landing correction blocked (Unavailable)"));
    }

    [Fact]
    public void A_hop_that_lands_well_off_its_point_on_an_unmapped_roof_is_still_a_miss()
    {
        var route = new JumpRoute([Walk(0, 0, 0), Jump(1.5f, 0.14f, 0, 0f), Jump(3, 0.14f, 0, 0f)], Recorded: true);
        var sim = new Sim(Vector3.Zero) { Stand = new Vector3(9, 0, 0), AirVelocity = new Vector3(1.0f, 0, 0) };
        var (_, lines) = Run(route, sim, new Ground { Walk = JumpFloorPath.Unavailable }, frames: 60 * 5);
        Assert.Contains(lines, l => l.StartsWith("jump leg 2/3: Touchdown"));
        Assert.Contains(lines, l => l.StartsWith("leg 2/3 missed"));
    }

    [Fact]
    public void The_return_to_the_entrance_starts_the_climbs_clock_again()
    {
        var climb = new JumpClimb(Flat, new Ground(), new Vector3(9, 0, 0));
        climb.Start(0, 0);
        var back = JumpClimb.Limit.TotalSeconds + 60;
        climb.ResumeAfterTravel(0, back);
        climb.Next(new JumpSeen(Vector3.Zero, false, back + 1, false, false, false));
        Assert.False(climb.Finished);
        climb.Next(new JumpSeen(Vector3.Zero, false, back + JumpClimb.Limit.TotalSeconds + 1, false, false, false));
        Assert.Equal(JumpEnd.TookTooLong, climb.End);
    }

    [Fact]
    public void After_the_return_the_climb_goes_on_from_the_leg_it_was_given()
    {
        var sim = new Sim(new Vector3(5.5f, 0, 0)) { Stand = new Vector3(9, 0, 0) };
        var climb = new JumpClimb(Flat, new Ground(), sim.Stand);
        climb.Start(0, sim.T);
        climb.ResumeAfterTravel(3, sim.T);
        Assert.Equal(3, climb.Leg);
        for (var i = 0; i < 60 * 60 && !climb.Finished; i++) sim.Apply(climb.Next(sim.Seen), climb);
        Assert.Equal(JumpEnd.Top, climb.End);
        // Only the last jump was left.
        Assert.Equal(1, sim.Presses);
    }

    [Fact]
    public void A_refused_run_up_is_walked_back_along_its_line_and_tried_again()
    {
        // The floor ahead of the takeoff is too short for the run-up: it overshoots the floor seen and is refused.
        var route = new JumpRoute([Walk(0, 0, 0), Walk(1, 0, 0), Jump(4, 0, 0, 0.4f)], Recorded: false);
        var sim = new Sim(Vector3.Zero);
        var (climb, lines) = Run(route, sim, new Ground { Room = 0.2f });
        Assert.Contains(lines, l => l.Contains("run-up refused (Overshot)"));
        Assert.Contains(lines, l => l.Contains("back along the run-up"));
        Assert.Contains(lines, l => l.Contains("back at the run-up's start"));
        Assert.Equal(JumpEnd.LegFailed, climb.End);
        Assert.Equal(0, sim.Presses);
    }

    [Fact]
    public void A_recorded_landing_off_its_point_is_walked_back_into_line()
    {
        // A standing jump with no control in the air lands where it took off, 0.4 short of the recorded point.
        var route = new JumpRoute([Walk(0, 0, 0), Walk(3, 0, 0), Jump(3.4f, 0, 0, 0f)], Recorded: true);
        var sim = new Sim(Vector3.Zero) { AirVelocity = Vector3.Zero, Stand = new Vector3(3.4f, 0, 0) };
        var (climb, lines) = Run(route, sim);
        Assert.Contains(lines, l => l.StartsWith("leg 3 align: reached"));
        Assert.Equal(JumpEnd.Top, climb.End);
        Assert.Equal(0, climb.Misses);
    }

    [Fact]
    public void A_jump_that_settles_on_a_later_walk_point_goes_on_from_there()
    {
        // Carried 3.3 in the air: past the jump's point, onto the walk point after it.
        var route = new JumpRoute([Walk(0, 0, 0), Jump(2, 0, 0, 0f), Walk(3.3f, 0, 0), Walk(4, 0, 0)], Recorded: false);
        var sim = new Sim(Vector3.Zero) { AirVelocity = new Vector3(3.3f / 0.7f, 0, 0), Stand = new Vector3(4.5f, 0, 0) };
        var (climb, lines) = Run(route, sim);
        Assert.Contains(lines, l => l.Contains("settled on the following walk point 3"));
        Assert.Equal(JumpEnd.Top, climb.End);
        Assert.Equal(0, climb.Misses);
    }

    [Fact]
    public void After_a_fall_the_climb_walks_back_to_an_earlier_leg_on_the_same_level()
    {
        // The jump lands three up, out of reach: the character comes down beside the takeoff, two from leg 3.
        var route = new JumpRoute([Walk(0, 0, 0), Walk(1, 0, 0), Walk(2, 0, 0), Jump(4, 3, 0, 0f)], Recorded: false);
        var sim = new Sim(Vector3.Zero);
        var (climb, lines) = Run(route, sim);
        Assert.Contains(lines, l => l.Contains("walking to leg 3 on this level"));
        // Back on leg 3, the climb tries the jump again from there.
        Assert.Contains(lines, l => l.StartsWith("back to leg 3: reached"));
        // Each miss comes down beside leg 4's point, on this level, so the climb walks back and tries again
        // until the leg's three tries are used up.
        Assert.Equal(3, lines.Count(l => l.StartsWith("jump leg 4/4")));
        Assert.Equal(2, lines.Count(l => l.StartsWith("back to leg 3: reached")));
        Assert.Equal(JumpEnd.LegFailed, climb.End);
    }

    [Fact]
    public void A_roof_walk_back_that_leaves_its_corridor_stops_and_falls_back_to_the_entrance()
    {
        var route = new JumpRoute([Walk(0, 0, 0), Walk(1, 0, 0), Jump(4, 3, 0, 0f)], Recorded: false);
        var sim = new Sim(Vector3.Zero);
        var ground = new Ground { Walk = JumpFloorPath.Blocked, FlatRoof = true };
        var climb = new JumpClimb(route, ground, sim.Stand);
        var lines = new List<string>();
        climb.Start(0, sim.T);
        for (var i = 0; i < 60 * 120 && !climb.Finished; i++)
        {
            sim.Apply(climb.Next(sim.Seen), climb);
            while (climb.TakeLine() is { } line)
            {
                lines.Add(line);
                // A shove sideways once the roof walk starts.
                if (line.StartsWith("walking back over the roof")) sim.Drift = new Vector3(0, 0, 3f);
            }
        }
        Assert.Contains(lines, l => l.StartsWith("walking back over the roof to leg 2"));
        Assert.Contains(lines, l => l.Contains("stopped on losing the footing"));
        Assert.Equal(JumpEnd.NeedsEntrance, climb.End);
    }

    private static readonly JumpRoute Roof = new(
    [
        Walk(0, 0, 0), Jump(2, 3, 0, 0f), Walk(4, 3, 0), Jump(6, 3, 0, 0f), Walk(8, 3, 0),
    ], Recorded: false);

    [Fact]
    public void Standing_on_a_roof_by_the_route_but_on_no_leg_counts_as_on_the_roof()
    {
        Assert.True(JumpClimb.OnRoof(Roof, new Vector3(5, 3, 0.5f)));
        Assert.False(JumpClimb.OnRoof(Roof, new Vector3(0.5f, 0, 0)));
        Assert.False(JumpClimb.OnRoof(Roof, new Vector3(5, 0.5f, 3)));
        Assert.False(JumpClimb.OnRoof(Roof, new Vector3(100, 3, 0)));
    }

    [Theory]
    // A raised street beside the entrance, eight across from the nearest step.
    [InlineData(-6f, 3f, 0f)]
    // A slope above the entrance, two higher than the steps beside it.
    [InlineData(1f, 5f, 2f)]
    // A balcony above the first roof.
    [InlineData(4f, 6f, 0f)]
    public void Raised_ground_near_the_route_that_no_step_stands_on_travels_as_usual(float x, float y, float z)
        => Assert.False(JumpClimb.OnRoof(Roof, new Vector3(x, y, z)));

    [Fact]
    public void A_climb_started_on_a_roof_walks_back_onto_the_route_and_climbs_on()
    {
        var sim = new Sim(new Vector3(5, 3, 0.5f)) { Floor = 3, Stand = new Vector3(9, 3, 0) };
        var climb = new JumpClimb(Roof, new Ground(), sim.Stand);
        var lines = new List<string>();
        climb.StartFromRoof(sim.T);
        for (var i = 0; i < 60 * 120 && !climb.Finished; i++)
        {
            sim.Apply(climb.Next(sim.Seen), climb);
            while (climb.TakeLine() is { } line) lines.Add(line);
        }
        // The nearest leg on this level is the second jump's point; the climb goes on from there.
        Assert.Contains(lines, l => l.Contains("walking to leg 4 on this level"));
        Assert.Equal(JumpEnd.Top, climb.End);
        Assert.Equal(0, climb.Misses);
    }

    [Fact]
    public void A_climb_started_on_a_roof_with_no_way_back_ends_stranded()
    {
        var sim = new Sim(new Vector3(5, 3, 1.5f)) { Floor = 3, Stand = new Vector3(9, 3, 0) };
        var climb = new JumpClimb(Roof, new Ground { Walk = JumpFloorPath.Blocked }, sim.Stand);
        climb.StartFromRoof(sim.T);
        for (var i = 0; i < 60 * 30 && !climb.Finished; i++) sim.Apply(climb.Next(sim.Seen), climb);
        Assert.Equal(JumpEnd.Stranded, climb.End);
        Assert.Equal(0, climb.Misses);
    }

    // grindless numbers vistas by the Adventure sheet's row index plus one; our key is the row.
    [Theory]
    [InlineData(165, 2162852u, 44)]
    [InlineData(168, 2162855u, 108)]
    [InlineData(300, 2162987u, 92)]
    public void The_three_climbs_belong_to_their_vistas(int grindless, uint row, int steps)
    {
        Assert.Equal(row, JumpRoutes.Row(grindless));
        var route = JumpRoutes.For(row);
        Assert.NotNull(route);
        Assert.Equal(steps, route.Value.Length);
        Assert.True(JumpRoutes.NeedsPuzzle(row));
        Assert.False(route.Value[0].Jumps);
    }

    [Theory]
    [InlineData(165, 8f)]
    [InlineData(168, 2f)]
    [InlineData(300, 5f)]
    public void Each_climb_ends_by_its_vistas_shipped_volume(int grindless, float within)
    {
        var volumes = VistaVolumes.Parse(File.ReadAllText(Resource("vista-spots.json")));
        var top = JumpRoutes.For(JumpRoutes.Row(grindless))!.Value.Top;
        var centre = volumes[JumpRoutes.Row(grindless)].Centre;
        Assert.InRange(Vector3.Distance(top, centre), 0, within);
        // Close enough in height for the straight walk in: a climb never ends up handing a roof to ground travel.
        Assert.InRange(MathF.Abs(top.Y - centre.Y), 0, JumpClimb.IntoRise);
    }

    [Fact]
    public void Ruveydah_Fibers_is_left_to_the_player_as_its_known_climb_ends_58_yalms_from_the_vista()
    {
        var row = JumpRoutes.Row(263);
        Assert.Equal(2162950u, row);
        Assert.True(JumpRoutes.NeedsPuzzle(row));
        Assert.Null(JumpRoutes.For(row));
    }

    [Theory]
    [InlineData(35)]
    [InlineData(38)]
    [InlineData(212)]
    public void Puzzle_vistas_without_a_recorded_climb_are_known_but_have_no_route(int grindless)
    {
        Assert.True(JumpRoutes.NeedsPuzzle(JumpRoutes.Row(grindless)));
        Assert.Null(JumpRoutes.For(JumpRoutes.Row(grindless)));
    }

    [Fact]
    public void An_ordinary_vista_is_no_puzzle() => Assert.False(JumpRoutes.NeedsPuzzle(JumpRoutes.Row(1)));

    private static string Resource(string name, [CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "Provenance", "Resources", name);
}
