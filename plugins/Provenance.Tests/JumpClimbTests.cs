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
        public float? RunUpRoom(Vector3 from, Vector3 target, float scanMeters, float slope) => null;
        public JumpFloorPath InspectWalk(Vector3 from, Vector3 to)
            => Vector3.Distance(from, to) > 2f || MathF.Abs(from.Y - to.Y) > 0.3f ? JumpFloorPath.Blocked : Walk;
        public Vector3? FloorNear(Vector3 expected) => null;
        public bool Clear(Vector3 from, Vector3 to) => true;
    }

    private sealed class Sim(Vector3 start)
    {
        public Vector3 P = start;
        public double T = 100;
        public bool Air, Mounted, Buff, Stuck, NeverTakesOff, CanDismount = true, GameTakesJump = true;
        public int TakeOffEvery = 1;
        public float Floor;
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
                if (taken && !NeverTakesOff && !Air)
                {
                    Air = true;
                    vy = 10.4f;
                }
            }
            if (o.Face)
            {
                Turns++;
                Facing = o.Heading;
            }
            const float dt = 1 / 60f;
            if (o.Move != JumpMove.None && !Stuck)
            {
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
        climb.ResumeAfterTravel();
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

    // grindless numbers vistas by the Adventure sheet's row index plus one; our key is the row.
    [Theory]
    [InlineData(165, 2162852u, 44)]
    [InlineData(168, 2162855u, 108)]
    [InlineData(263, 2162950u, 45)]
    [InlineData(300, 2162987u, 92)]
    public void The_four_recorded_climbs_belong_to_their_vistas(int grindless, uint row, int steps)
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
    // Ruveydah Fibers' recorded climb ends on the workshops' roof, 58 yalms from the gaja statue's volume: the vista's own walk
    // crosses the unfenced roof from there.
    [InlineData(263, 60f)]
    public void Each_climb_ends_by_its_vistas_shipped_volume(int grindless, float within)
    {
        var volumes = VistaVolumes.Parse(File.ReadAllText(Resource("vista-spots.json")));
        var top = JumpRoutes.For(JumpRoutes.Row(grindless))!.Value.Top;
        Assert.InRange(Vector3.Distance(top, volumes[JumpRoutes.Row(grindless)].Centre), 0, within);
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
