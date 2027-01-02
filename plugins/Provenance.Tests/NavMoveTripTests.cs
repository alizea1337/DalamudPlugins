using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The trip's sequence: mount, take off, cruise, land, walk; every step bounded, retried once, then a plain reason; a
/// step aside and a new path when stuck; smooth turns and a short pause at sharp corners on foot.
/// </summary>
public class NavMoveTripTests
{
    private const double Frame = 1 / 30.0;

    [Fact]
    public void AfterRidingOutToTheOpenTheTakeOffIsPlannedAgainFromWhereTheCharacterStands()
    {
        Vector3 exit = new(0, 0, 10), goal = new(0, 0, 300);
        var trip = new Trip(new TripRequest(Vector3.Zero, goal, 1.5f, true, true, true, false, false), 0, openAhead: null);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, exit]),
            new TripLeg(LegKind.Fly, [exit, new(0, 5, 10), new(0, 1, 300)], AirMode.Fly, Land: true)], false, "", null), 0);
        var z = 0f;
        for (var t = 0.0; trip.Phase == TripPhase.Walk && t < 10; t += 0.05)
        {
            z = MathF.Min(exit.Z, z + 0.5f);
            trip.Tick(new TripSense { Position = new(0, 0, z), Time = t, Mounted = true });
        }
        Assert.Equal(TripPhase.Replanning, trip.Phase);
    }

    [Theory]
    [InlineData(true)] // still fighting: no mount to be had
    [InlineData(false)] // the game just refuses it
    public void AMountLostOnTheRideOutLeavesTheRestToBeWalked(bool inCombat)
    {
        Vector3 exit = new(0, 0, 10), goal = new(0, 0, 300);
        var asked = new TripRequest(Vector3.Zero, goal, 1.5f, true, true, true, false, false);
        var trip = new Trip(asked, 0, openAhead: null);
        var fly = new TripLeg(LegKind.Fly, [exit, new(0, 5, 10), new(0, 1, 300)], AirMode.Fly, Land: true);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, exit]), fly], false, "", null), 0);
        var t = 0.0;
        for (var z = 0f; trip.Phase == TripPhase.Walk && t < 10; t += 0.05)
        {
            z = MathF.Min(exit.Z, z + 0.5f);
            trip.Tick(new TripSense { Position = new(0, 0, z), Time = t, Mounted = z < 5, InCombat = inCombat });
        }
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        trip.Planned(new TripPlan([fly], true, "", null), t);
        for (var end = t + 30; trip.Phase == TripPhase.Mount && t < end; t += 0.05)
            trip.Tick(new TripSense { Position = exit, Time = t, InCombat = inCombat });
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.False(trip.Departing(asked, exit, mounted: false, flying: false, diving: false).MayMount);
    }

    [Fact]
    public void AMountLostAtTheExitJustBeforeTheTakeOffLeavesTheRestToBeWalkedToo()
    {
        Vector3 exit = new(0, 0, 10), goal = new(0, 0, 300);
        var asked = new TripRequest(Vector3.Zero, goal, 1.5f, true, true, true, false, false);
        var trip = new Trip(asked, 0, openAhead: null);
        var fly = new TripLeg(LegKind.Fly, [exit, new(0, 5, 10), new(0, 1, 300)], AirMode.Fly, Land: true);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, exit]), fly], false, "", null), 0);
        var t = 0.0;
        for (var z = 0f; trip.Phase == TripPhase.Walk && t < 10; t += 0.05)
        {
            z = MathF.Min(exit.Z, z + 0.5f);
            trip.Tick(new TripSense { Position = new(0, 0, z), Time = t, Mounted = true, InCombat = true });
        }
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        // Planned while the mount was still there; an enemy knocks it off before the jump.
        trip.Planned(new TripPlan([fly], false, "", null), t);
        Assert.Equal(TripPhase.TakeOff, trip.Phase);
        trip.Tick(new TripSense { Position = exit, Time = t, InCombat = true });
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.False(trip.Departing(asked, exit, mounted: false, flying: false, diving: false).MayMount);
    }

    /// <summary>Under a lintel the game may not let the mount off the ground: without the flight the trip would have been ridden to its end.</summary>
    [Fact]
    public void ATakeOffRefusedAtTheExitLeavesTheRestToBeRiddenOnce()
    {
        Vector3 exit = new(0, 0, 10), goal = new(0, 0, 200);
        var sim = new Sim { Mounted = true, TakeOffWorks = false };
        var asked = Request(goal, mayFly: true, mounted: true);
        var trip = new Trip(asked, 0, openAhead: null);
        TripLeg Fly() => new(LegKind.Fly, [sim.At, new Vector3(0, 30, 100), goal], AirMode.Fly, Land: true);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, exit]), Fly() with { Points = [exit, new Vector3(0, 30, 100), goal] }], false, "", null), 0);
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        trip.Planned(new TripPlan([Fly()], false, "", null), sim.T);
        sim.Run(trip, 40, t => t.Phase == TripPhase.Replanning);

        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.False(trip.TakeOffRefused);
        Assert.False(trip.Departing(asked, sim.At, mounted: true, flying: false, diving: false).MayFly);
        trip.Planned(Walk(sim.At, goal), sim.T);
        sim.Run(trip, 60);
        Assert.Equal(TripPhase.Done, trip.Phase);

        // Planned into the air again after that, a second refusal is one like any other.
        var again = new Trip(asked, 0, openAhead: null);
        sim = new Sim { Mounted = true, TakeOffWorks = false };
        again.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, exit]), Fly() with { Points = [exit, new Vector3(0, 30, 100), goal] }], false, "", null), 0);
        for (var i = 0; i < 2; i++)
        {
            sim.Run(again, 40, t => t.Phase == TripPhase.Replanning);
            Assert.Equal(TripPhase.Replanning, again.Phase);
            again.Planned(new TripPlan([Fly()], false, "", null), sim.T);
        }
        sim.Run(again, 40);
        Assert.Equal(TripPhase.Failed, again.Phase);
        Assert.True(again.TakeOffRefused);
    }

    /// <summary>Flown from the exit and come down beside its spot: a take-off refused there is one like any other, and travel looks for open ground.</summary>
    [Fact]
    public void ATakeOffRefusedAfterTheFlightFromTheExitIsNotTheExitsAnyMore()
    {
        Vector3 exit = new(0, 0, 10), goal = new(0, 0, 200);
        var sim = new Sim { Mounted = true, LandDrift = new Vector3(0, 0, 9) };
        var trip = new Trip(Request(goal, mayFly: true, mounted: true), 0, openAhead: null);
        TripLeg Fly() => new(LegKind.Fly, [sim.At, new Vector3(0, 30, 100), goal], AirMode.Fly, Land: true);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, exit]), Fly() with { Points = [exit, new Vector3(0, 30, 100), goal] }], false, "", null), 0);
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        trip.Planned(new TripPlan([Fly()], false, "", null), sim.T);
        sim.Run(trip, 60, t => t.Phase == TripPhase.Replanning);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.False(sim.Flying);

        sim.TakeOffWorks = false;
        trip.Planned(new TripPlan([Fly()], false, "", null), sim.T);
        sim.Run(trip, 40);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.True(trip.TakeOffRefused);
    }

    /// <summary>A character that does what it is told: moves along the heading when told to, mounts, takes off, lands.</summary>
    private sealed class Sim
    {
        public double T;
        public Vector3 At;
        public float Facing;
        public float HorizontalTravel { get; private set; }
        public bool Mounted, Flying, InCombat, Sprinting, Jogging, Swimming;
        /// <summary>Swimming under water: moves in three dimensions like flying.</summary>
        public bool Diving;
        public float Speed = 6f;
        /// <summary>The game refuses these (a mount roulette that doesn't start, a jump that doesn't lift).</summary>
        public bool MountWorks = true, TakeOffWorks = true, LandWorks = true;
        /// <summary>Something blocks the way at this Z (the character can't go beyond it).</summary>
        public float? WallAtZ;
        /// <summary>What becomes of a stride from here where something stands that the map doesn't know.</summary>
        public Func<Vector3, Vector3, Vector3>? Obstacle;
        public readonly List<TripPress> Presses = new();
        public readonly List<TripOrder> Orders = new();
        public double? PendingMount, PendingTakeOff, PendingLand;
        /// <summary>The ground's height under a point: where a landing puts the character down.</summary>
        public Func<Vector3, float> GroundAt = _ => 0f;
        /// <summary>The game puts the mount down this far from where it was when landing ends (it drifts on).</summary>
        public Vector3 LandDrift;
        /// <summary>The game's take-off mode as the trip reads it (null: unknown).</summary>
        public bool? Manual;
        /// <summary>The mount climbs no steeper than this in flight, whatever it is told.</summary>
        public float? ClimbCapDegrees;
        /// <summary>From standing, full speed on the ground is reached only after this long (0: at once).</summary>
        public double SpeedUpSeconds;
        /// <summary>While the heading changes, the character goes at this share of its speed.</summary>
        public float TurnShare = 1f;
        /// <summary>
        /// The game's flight as seen in the take-off traces: full push along the heading carries the mount along it even while it
        /// climbs or dives straight (more than a yalm across in a quarter of a second); up or down alone, no push (a lift), doesn't.
        /// </summary>
        public bool ClimbCarries;
        /// <summary>A lift is carried this far across a second (a cliff face it brushes pushes it off).</summary>
        public Vector3 LiftDrift;
        /// <summary>The mount is carried along its nose while it turns (<see cref="MountModel.Nose"/>).</summary>
        public bool Drifts;
        private double movingFor;
        private readonly MountModel mount = new();
        private float lastHeading = float.NaN;

        public TripSense Sense() => new(T, At, Facing, Mounted, Flying, Diving: Diving, Busy: PendingMount != null, InCombat: InCombat, ManualTakeOff: Manual, Sprinting: Sprinting, Swimming: Swimming, Jogging: Jogging);

        public TripOrder Step(Trip trip)
        {
            var before = At;
            var o = trip.Tick(Sense());
            Orders.Add(o);
            if (o.Press != TripPress.None) Presses.Add(o.Press);
            switch (o.Press)
            {
                case TripPress.Mount when MountWorks: PendingMount = T + 1.0; break;
                case TripPress.Jump when TakeOffWorks && Mounted: PendingTakeOff = T + 0.5; break;
                case TripPress.Dismount when LandWorks && Flying: PendingLand = T + 1.0; break;
            }
            if (PendingMount is { } m && T >= m) { Mounted = true; PendingMount = null; Speed = 9f; }
            if (PendingTakeOff is { } f && T >= f) { Flying = true; PendingTakeOff = null; At.Y += 2; Speed = 15f; }
            if (PendingLand is { } l && T >= l)
            {
                Flying = false;
                PendingLand = null;
                Speed = 9f;
                At += LandDrift;
                At.Y = GroundAt(At);
            }
            // In flight the mount moves as the take-off traces show it. Its model comes round behind the order everywhere.
            var pitch = ClimbCapDegrees is { } cap ? MathF.Min(o.Pitch, cap * MathF.PI / 180) : o.Pitch;
            mount.Nose = Drifts ? Facing : null;
            var flown = Flying ? mount.Fly(o, pitch, Speed, Frame) : Vector3.Zero;
            if (o.Move)
            {
                var dir = Heading.Direction(o.Heading);
                movingFor += Frame;
                var speed = Speed * (SpeedUpSeconds > 0 ? (float)Math.Min(1, movingFor / SpeedUpSeconds) : 1f);
                if (!float.IsNaN(lastHeading) && MathF.Abs(Heading.Wrap(o.Heading - lastHeading)) > 0.5f * MathF.PI / 180) speed *= TurnShare;
                lastHeading = o.Heading;
                var step = dir * (speed * (float)Frame);
                if (Flying) step = flown;
                else if (Diving) step = new Vector3(dir.X * MathF.Cos(pitch), MathF.Sin(pitch), dir.Z * MathF.Cos(pitch)) * (speed * (float)Frame);
                if (Flying && ClimbCarries && !o.Lift && MathF.Abs(pitch) > 80 * MathF.PI / 180) step += dir * (0.8f * speed * (float)Frame);
                if (o.Lift) step += LiftDrift * (float)Frame;
                if (Obstacle != null) step = Obstacle(At, step);
                var next = At + step;
                if (WallAtZ is { } wall && next.Z > wall) next.Z = wall;
                At = next;
                Facing = MountModel.Turn(Facing, o.Heading, Frame);
            }
            else (movingFor, lastHeading) = (0, float.NaN);
            HorizontalTravel += Vector2.Distance(new(before.X, before.Z), new(At.X, At.Z));
            T += Frame;
            return o;
        }

        public void Run(Trip trip, double seconds, Func<Trip, bool>? until = null)
        {
            for (var end = T + seconds; T < end && !trip.Over; )
            {
                Step(trip);
                if (until?.Invoke(trip) == true) return;
            }
        }
    }

    private static TripRequest Request(Vector3 to, bool mayFly = false, float range = 1f, bool mounted = false)
        => new(Vector3.Zero, to, range, mayFly, MayMount: true, Mounted: mounted, Flying: false, Diving: false);

    private static TripPlan Walk(params Vector3[] points) => new(new[] { new TripLeg(LegKind.Walk, points) }, false, "", null);

    private static Trip Started(Sim sim, TripRequest r, TripPlan plan, OpenAhead? open = null)
    {
        var trip = new Trip(r, seed: 3, openAhead: open);
        trip.Planned(plan, sim.T);
        return trip;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ObstructedLaunchWalkIsBoundedAndNeverCompletesTheOriginalGoal(bool canMove)
    {
        var sim = new Sim { Mounted = true, Speed = canMove ? 9 : 0 };
        var goal = new Vector3(0, 0, 500);
        var r = Request(goal, mayFly: true, mounted: true);
        var trip = new Trip(r, seed: 3, openAhead: null);
        var spot = new Vector3(0, 0, 6);
        var approach = trip.LaunchApproach(r, _ => spot);
        Assert.NotNull(approach);
        trip.Planned(approach, 0);
        sim.Run(trip, 7, _ => sim.Orders.Last().Replan);
        Assert.True(sim.Orders.Last().Replan);
        Assert.Equal(goal, trip.Request.To);
        Assert.True(trip.Request.MayFly);
        Assert.Equal(!canMove, trip.GroundAfterLaunch);
        Assert.Empty(sim.Presses);
        if (canMove) Assert.InRange(Vector3.Distance(sim.At, spot), 0, 1);
        Assert.Null(trip.LaunchApproach(r, _ => spot));
        sim.Run(trip, NavTripMaps.Budget.TotalSeconds - 0.1);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        trip.Planned(Walk(sim.At, goal), sim.T);
        Assert.False(trip.GroundAfterLaunch);
        Assert.True(trip.TimeLimit > 80);
        Assert.Equal(TripPhase.Walk, trip.Phase);
    }

    [Fact]
    public void RefusalAfterLaunchWalkStillAllowsTravelOneAlternate()
    {
        var sim = new Sim { Mounted = true, TakeOffWorks = false };
        var r = Request(new Vector3(0, 0, 200), mayFly: true, mounted: true);
        var trip = new Trip(r, seed: 3, openAhead: null);
        var spot = new Vector3(0, 0, 6);
        trip.Planned(trip.LaunchApproach(r, _ => spot)!, 0);
        sim.Run(trip, 7, _ => sim.Orders.Last().Replan);
        Assert.True(sim.Orders.Last().Replan);
        Assert.False(trip.GroundAfterLaunch);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Fly, [sim.At, new Vector3(0, 30, 100), r.To], AirMode.Fly, Land: true)], false, "", null), sim.T);
        sim.Run(trip, 60);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        var failure = new NavFailure(trip.Failure!, trip.FailureRetryable, TakeOffRefused: trip.TakeOffRefused);
        Assert.Equal(NavEndStep.OtherLaunch, NavEndRule.After(failure, false, false, false, triedLaunch: false));
        Assert.Equal(NavEndStep.GiveUp, NavEndRule.After(failure, false, false, false, triedLaunch: true));
    }

    [Fact]
    public void WhenStartingOnFootTheLaunchWalkComesBeforeMounting()
    {
        var sim = new Sim();
        var r = Request(200 * Vector3.UnitZ, mayFly: true);
        var trip = new Trip(r, seed: 3, openAhead: null);
        var approach = trip.LaunchApproach(r, _ => 6 * Vector3.UnitZ);
        Assert.NotNull(approach);
        trip.Planned(approach, 0);
        sim.Run(trip, 7, _ => sim.Orders.Last().Replan);
        Assert.True(sim.Orders.Last().Replan);
        Assert.False(trip.GroundAfterLaunch);
        Assert.InRange(sim.At.Z, 5, 7);
        Assert.Empty(sim.Presses);
    }

    [Fact]
    public void ALaunchWalkFollowsItsWayRoundACorner()
    {
        var sim = new Sim();
        var r = Request(200 * Vector3.UnitZ, mayFly: true);
        var trip = new Trip(r, seed: 3, openAhead: null);
        var approach = trip.LaunchWalk(r, from => [from, new Vector3(5, 0, 0), new Vector3(5, 0, 8)]);
        Assert.NotNull(approach);
        Assert.True(approach.WalkToLaunch);
        Assert.Equal([Vector3.Zero, new Vector3(5, 0, 0), new Vector3(5, 0, 8)], approach.Legs[0].Points);
        trip.Planned(approach, 0);
        sim.Run(trip, 10, _ => sim.Orders.Last().Replan);
        Assert.True(sim.Orders.Last().Replan);
        Assert.InRange(Vector3.Distance(sim.At, new Vector3(5, 0, 8)), 0, 1);
        Assert.Null(trip.LaunchWalk(r, from => [from, new Vector3(0, 0, 6)]));
    }

    [Fact]
    public void ALongerWayToOpenGroundGetsMoreTimeThanAShortStraightOne()
    {
        Assert.Equal(6, Trip.LaunchWalkLimit([Vector3.Zero, 6 * Vector3.UnitZ]));
        Assert.Equal(30 / 4.0 + 3, Trip.LaunchWalkLimit([Vector3.Zero, new Vector3(0, 0, 15), new Vector3(15, 0, 15)]), 3);
    }

    [Fact]
    public void ALaunchWalkOfThirtyYalmsIsntCutShort()
    {
        var sim = new Sim();
        var r = Request(400 * Vector3.UnitZ, mayFly: true);
        var trip = new Trip(r, seed: 3, openAhead: null);
        var end = new Vector3(15, 0, 15);
        trip.Planned(trip.LaunchWalk(r, from => [from, new Vector3(0, 0, 15), end])!, 0);
        sim.Run(trip, 12, _ => sim.Orders.Last().Replan);
        Assert.True(sim.Orders.Last().Replan);
        Assert.False(trip.GroundAfterLaunch);
        Assert.InRange(Vector3.Distance(sim.At, end), 0, 1);
    }

    [Fact]
    public void OnlyAnEligibleFirstDepartureCanUseAnOpenLaunch()
    {
        var r = Request(new Vector3(0, 0, 200), mayFly: true, mounted: true);
        var trip = new Trip(r, seed: 3, openAhead: null);
        foreach (var other in new[] { r with { Flying = true }, r with { Diving = true },
            r with { MayMount = false }, r with { MayFly = false }, r with { PreciseEnd = true }, r with { To = Vector3.One } })
            Assert.Null(trip.LaunchApproach(other, _ => throw new InvalidOperationException()));
        Assert.Null(trip.LaunchApproach(r, _ => null));
        trip.Stop("player");
        Assert.Null(trip.LaunchApproach(r, _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void AWalkGoesToTheEndAndIsDone()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 0, 30)), Walk(Vector3.Zero, new Vector3(0, 0, 30)));
        Assert.Equal(TripPhase.Walk, trip.Phase);
        sim.Run(trip, 20);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.True(Vector3.Distance(sim.At, new Vector3(0, 0, 30)) <= 1f, $"stopped at {sim.At}");
        Assert.False(sim.Orders[^1].Move);
    }

    [Fact]
    public void The_outer_bank_trip_hands_off_even_when_ordinary_navigation_stops_short()
    {
        var bank = new Vector3(265f, -18.2f, 662.8f);
        var start = bank - 4f * Vector3.UnitZ;
        var sim = new Sim { At = start };
        var range = AntEggLedge.HandoffRange;
        var trip = Started(sim, Request(bank, range: MathF.Max(1, range - 1)) with { From = start }, Walk(start, bank));

        sim.Run(trip, 4);

        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.InRange(Vector3.Distance(sim.At, bank), 0f, range);
    }

    [Theory]
    [InlineData(0.55f, 0.0f, 0.0f)]
    [InlineData(0.89f, 0.2f, 1.8f)]
    public void The_final_bank_walk_reaches_interaction_distance_from_an_off_axis_heading(float away, float lateral, float facing)
    {
        var bank = new Vector3(265f, -18.2f, 662.8f);
        var egg = new Vector2(263.7f, 659.7f);
        var start = bank + new Vector3(lateral, 0, away);
        var towardsEdge = Vector3.Normalize(bank - start);
        var sim = new Sim { At = start, Facing = facing };
        var request = Request(bank, range: AntEggLedge.WalkRange) with { From = start, MayMount = false, PreciseEnd = true };
        var trip = Started(sim, request, Walk(start, bank));

        for (var i = 0; i < 120 && !trip.Over; i++)
        {
            sim.Step(trip);
            Assert.True(Vector3.Dot(sim.At - bank, towardsEdge) <= 0.11f, $"Walked past the bank at {sim.At}.");
        }

        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.InRange(Vector3.Distance(sim.At, bank), 0f, 0.11f);
        Assert.InRange(Vector2.Distance(new(sim.At.X, sim.At.Z), egg), 0f, 3.5f);
        Assert.False(sim.Orders[^1].Move);
    }

    [Fact]
    public void A_precise_bank_walk_stops_when_the_map_ends_short_and_keeps_to_the_path_when_blocked()
    {
        var bank = new Vector3(265f, -18.2f, 662.8f);
        var start = bank - Vector3.UnitZ;
        var request = Request(bank, range: AntEggLedge.WalkRange) with { From = start, MayMount = false, PreciseEnd = true };
        var sim = new Sim { At = start, WallAtZ = start.Z };
        var shortPath = Started(sim, request, Walk(start, bank - 0.4f * Vector3.UnitZ));
        Assert.Equal(TripPhase.Failed, shortPath.Phase);

        var blocked = Started(sim, request, Walk(start, bank));
        for (var i = 0; i < 900 && !blocked.Over; i++)
        {
            sim.Step(blocked);
            Assert.NotEqual(TripPhase.StepAside, blocked.Phase);
        }

        Assert.Equal(TripPhase.Failed, blocked.Phase);
        Assert.Equal(start, sim.At);
        Assert.Empty(sim.Presses);
    }

    [Fact]
    public void Crossing_the_bank_between_frames_without_standing_at_it_releases_movement()
    {
        var bank = new Vector3(265f, -18.2f, 662.8f);
        var start = bank + 0.20f * Vector3.UnitZ;
        var sim = new Sim { At = start, Facing = MathF.PI };
        var request = Request(bank, range: AntEggLedge.WalkRange) with { From = start, MayMount = false, PreciseEnd = true };
        var trip = Started(sim, request, Walk(start, bank));
        trip.Tick(sim.Sense());

        sim.At = bank - 0.35f * Vector3.UnitZ;
        sim.T += 0.2;
        var after = trip.Tick(sim.Sense());

        Assert.False(after.Move);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Equal(TripPress.None, after.Press);
    }

    [Fact]
    public void ItStopsAtVariedDistancesNotOnTheSameSpotEachTime()
    {
        var stops = new HashSet<float>();
        for (var seed = 0; seed < 12; seed++)
        {
            var sim = new Sim();
            var trip = new Trip(Request(new Vector3(0, 0, 30), range: 3f), seed, null);
            trip.Planned(Walk(Vector3.Zero, new Vector3(0, 0, 30)), 0);
            sim.Run(trip, 20);
            Assert.Equal(TripPhase.Done, trip.Phase);
            var left = 30 - sim.At.Z;
            Assert.InRange(left, 0f, 3f);
            stops.Add(MathF.Round(left, 1));
        }
        Assert.True(stops.Count >= 3, $"stops: {string.Join(", ", stops)}");
    }

    [Fact]
    public void InExactModeEverySeedStopsPausesAndSteersTheSame()
    {
        // A sharp corner (a pause), a long stretch and a range to stop in: none of it varies in exact mode.
        string? first = null;
        for (var seed = 0; seed < 6; seed++)
        {
            var sim = new Sim();
            var trip = new Trip(Request(new Vector3(-10, 0, 0), range: 3f), seed, null, exact: true);
            trip.Planned(Walk(Vector3.Zero, new Vector3(0, 0, 15), new Vector3(-10, 0, 0)), 0);
            sim.Run(trip, 20);
            Assert.Equal(TripPhase.Done, trip.Phase);
            var run = string.Join(";", sim.Orders.Select(o => $"{o.Move} {o.Heading:0.0000}")) + $" stopped at {sim.At}";
            first ??= run;
            Assert.Equal(first, run);
        }
    }

    [Theory]
    [InlineData(false, 6f)]
    [InlineData(true, 12f)]
    public void FacingAwayAtTheStartNeverTakesAFullStrideOffThePath(bool mounted, float speed)
    {
        var sim = new Sim { Facing = MathF.PI, Mounted = mounted, Speed = speed };
        var goal = 20 * Vector3.UnitZ;
        var trip = new Trip(Request(goal, mounted: mounted), seed: 3, openAhead: null, exact: true);
        trip.Planned(Walk(Vector3.Zero, goal), sim.T);
        for (var i = 0; i < 180 && !trip.Over; i++)
        {
            sim.Step(trip);
            Assert.True(sim.At.Z >= 0, $"Stepped away from the goal to {sim.At}");
            Assert.InRange(MathF.Abs(sim.At.X), 0, 0.4f);
        }
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Fact]
    public void TurnsAreGradualNeverASnap()
    {
        var sim = new Sim { Facing = 0 };
        var trip = Started(sim, Request(new Vector3(-20, 0, 0)), Walk(Vector3.Zero, new Vector3(-20, 0, 0)));
        float? last = null;
        for (var i = 0; i < 60; i++)
        {
            var o = sim.Step(trip);
            if (!o.Move) continue;
            if (last is { } l) Assert.True(MathF.Abs(Heading.Wrap(o.Heading - l)) <= SteerLimits.OnFoot.MaxTurn * (float)Frame * 1.5f + 0.01f, $"snap at frame {i}");
            last = o.Heading;
        }
    }

    [Fact]
    public void OnFootItPausesBrieflyAtASharpCorner()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(-10, 0, 0)), Walk(Vector3.Zero, new Vector3(0, 0, 15), new Vector3(-10, 0, 0)));
        sim.Run(trip, 2.0);
        var walking = sim.Orders.FindIndex(o => o.Move);
        sim.Run(trip, 20);
        Assert.Equal(TripPhase.Done, trip.Phase);
        var stops = sim.Orders.Skip(walking).TakeWhile(_ => true).ToList();
        var paused = stops.Select((o, i) => (o, i)).Where(x => !x.o.Move).Select(x => x.i).ToList();
        // Some frames without moving in the middle of the trip (not only at the end), less than half a second of them.
        var middle = paused.Where(i => i < stops.Count - 5).ToList();
        Assert.NotEmpty(middle);
        Assert.True(middle.Count * Frame <= 0.5, $"paused {middle.Count * Frame:0.00} s");
    }

    [Fact]
    public void AFarWalkMountsUpFirstOnce()
    {
        var sim = new Sim();
        var plan = Walk(Vector3.Zero, new Vector3(0, 0, 100)) with { MountFirst = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 100)), plan);
        Assert.Equal(TripPhase.Mount, trip.Phase);
        sim.Run(trip, 30);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(1, sim.Presses.Count(p => p == TripPress.Mount));
        Assert.True(sim.Mounted);
    }

    [Fact]
    public void AMountThatWontComeIsTriedOnceMoreThenTheWalkGoesOnFoot()
    {
        var sim = new Sim { MountWorks = false };
        var plan = Walk(Vector3.Zero, new Vector3(0, 0, 100)) with { MountFirst = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 100)), plan);
        sim.Run(trip, 60);
        Assert.Equal(TripPhase.Done, trip.Phase);
        // Two tries, and the one free repeat of a press that started no cast.
        Assert.Equal(3, sim.Presses.Count(p => p == TripPress.Mount));
        Assert.Contains("on foot", trip.Note);
    }

    [Fact]
    public void AMountPressTheGameLostIsRepeatedAfterASecond()
    {
        // Right after a teleport within the zone the game takes the press and starts no cast.
        var sim = new Sim { MountWorks = false };
        var trip = Started(sim, Request(new Vector3(0, 0, 100)), Walk(Vector3.Zero, new Vector3(0, 0, 100)) with { MountFirst = true });
        Assert.Equal(TripPress.Mount, sim.Step(trip).Press);
        var pressed = sim.T;
        sim.MountWorks = true;
        sim.Run(trip, 10, _ => sim.Presses.Count == 2);
        Assert.InRange(sim.T - pressed, 0.9, 1.2);
        sim.Run(trip, 30);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.True(sim.Mounted);
        Assert.Equal(2, sim.Presses.Count(p => p == TripPress.Mount));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMountWhoseCastWasBrokenOffWaitsOutItsTry(bool casting)
    {
        // Seen casting (the driver holds the trip for a cast) or mounting: the press was no lost one, and whatever broke it off may still be there.
        var sim = new Sim { MountWorks = false };
        var trip = Started(sim, Request(new Vector3(0, 0, 100)), Walk(Vector3.Zero, new Vector3(0, 0, 100)) with { MountFirst = true });
        Assert.Equal(TripPress.Mount, sim.Step(trip).Press);
        for (var i = 0; i < 10; i++, sim.T += Frame)
        {
            var busy = sim.Sense() with { Busy = true };
            if (casting) trip.Wait(busy);
            else trip.Tick(busy);
        }
        var broken = sim.T;
        sim.Run(trip, 10, _ => sim.Presses.Count == 2);
        Assert.InRange(sim.T - broken, 4, 5.2);
    }

    [Fact]
    public void ALostMountPressIsNotRepeatedWhileANewGoalWaitsForTheMount()
    {
        var sim = new Sim { MountWorks = false };
        var trip = Started(sim, Request(new Vector3(0, 0, 100)), Walk(Vector3.Zero, new Vector3(0, 0, 100)) with { MountFirst = true });
        Assert.Equal(TripPress.Mount, sim.Step(trip).Press);
        Assert.True(trip.DeferUntilTransferEnds(Request(new Vector3(20, 0, 100))));
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Single(sim.Presses);
        Assert.InRange(sim.T, 4.9, 5.2);
    }

    private static TripPlan Flight(bool mountFirst = true)
        => new(new[] { new TripLeg(LegKind.Fly, new[] { Vector3.Zero, new Vector3(0, 30, 100), new Vector3(0, 1, 200) }, AirMode.Fly, Land: true) }, mountFirst, "", null);

    // The real time a trip took, per kind, from its own phase changes, beside the estimate of its first way.

    [Fact]
    public void AFlightCountsItsRealMountingTakeOffCruiseAndLandingTimes()
    {
        var sim = new Sim();
        var request = Request(new Vector3(0, 0, 200), mayFly: true);
        var plan = TripTimeModel.Starting.Estimate(Flight(), request);
        var trip = Started(sim, request, plan);

        sim.Run(trip, 60);

        Assert.Equal(TripPhase.Done, trip.Phase);
        // The simulated character mounts in 1 s, lifts off 0.5 s after the jump and comes down 1 s after the press.
        // The trip sees each change on the frame after it happens, and presses a frame after it starts a step.
        Assert.InRange(trip.Real[TripTimeKind.Mount], 1.0, 1.0 + 5 * Frame);
        Assert.InRange(trip.Real[TripTimeKind.TakeOff], 0.5, 0.5 + 5 * Frame);
        // Before that press the mount gets right over its spot, setting off from standing.
        Assert.InRange(trip.Real[TripTimeKind.Land], 1.0, 1.0 + 12 * Frame);
        Assert.True(trip.Real[TripTimeKind.Fly] > 10);
        Assert.Equal(0.0, trip.Real[TripTimeKind.Walk]);
        // Every frame is counted once, under one kind.
        Assert.InRange(trip.Real.Total, sim.T - 2 * Frame, sim.T);
        Assert.Same(plan.Estimate, trip.Estimate);
    }

    [Fact]
    public void AWalkAndARideAreCountedApart()
    {
        var sim = new Sim();
        var goal = new Vector3(0, 0, 60);
        var trip = Started(sim, Request(goal), Walk(Vector3.Zero, goal) with { MountFirst = true });

        sim.Run(trip, 30);

        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.True(trip.Real[TripTimeKind.Ride] > 5, $"ride {trip.Real[TripTimeKind.Ride]}");
        Assert.Equal(0.0, trip.Real[TripTimeKind.Walk]);

        var onFoot = new Sim();
        var walk = Started(onFoot, Request(new Vector3(0, 0, 30)), Walk(Vector3.Zero, new Vector3(0, 0, 30)));
        onFoot.Run(walk, 20);
        Assert.InRange(walk.Real[TripTimeKind.Walk], 4.5, 5.5);
        Assert.Equal(0.0, walk.Real[TripTimeKind.Ride]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // held by a talk in between: two stands, and the talk itself is none
    public void TheTimesLineSaysHowLongTheMountStoodInTheAirWhateverItWasTold(bool talk)
    {
        // The mount hangs twice on its way although the trip keeps ordering it on: 0.5 s, then 0.3 s.
        var sim = new Sim { At = new(0, 20, 0), Mounted = true, Flying = true, Speed = 20f };
        double hangs = 0, hung = 0;
        sim.Obstacle = (at, step) =>
        {
            var due = at.Z > 60 ? 0.8 : at.Z > 30 ? 0.5 : 0;
            if (hung + Frame / 2 > due) return step;
            hung += Frame;
            hangs++;
            return Vector3.Zero;
        };
        var goal = new Vector3(0, 20, 120);
        var trip = Started(sim, Request(goal, mayFly: true, mounted: true) with { From = sim.At, Flying = true },
            new TripPlan([new TripLeg(LegKind.Fly, [sim.At, goal])], false, "", null));
        sim.Run(trip, 20, _ => talk && hangs == 5);
        if (talk)
        {
            for (var end = sim.T + 2; sim.T < end; sim.T += Frame) trip.Wait(sim.Sense(), talking: true);
            sim.Run(trip, 20);
        }

        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(24, hangs);
        // Ordered on all the while.
        Assert.All(sim.Orders.Skip(1).SkipLast(1), o => Assert.True(o.Move));
        // The first frames of the run-up from standing are as slow as standing: they may add a tenth of a second.
        Assert.Matches($@"; stood in flight 0\.[89] s, longest 0\.{(talk ? 3 : 5)} s; arrived$", trip.TimesLine);
    }

    [Fact]
    public void ATripThatNeverStandsInTheAirSaysNothingOfIt()
    {
        var sim = new Sim { At = new(0, 20, 0), Mounted = true, Flying = true, Speed = 20f };
        var goal = new Vector3(0, 20, 120);
        var trip = Started(sim, Request(goal, mayFly: true, mounted: true) with { From = sim.At, Flying = true },
            new TripPlan([new TripLeg(LegKind.Fly, [sim.At, goal])], false, "", null));
        sim.Run(trip, 20);
        Assert.DoesNotContain("stood", trip.TimesLine);

        // On the ground a stop is no stand in the air, and neither is the landing.
        var flight = new Sim();
        var landed = Started(flight, Request(new Vector3(0, 0, 200), mayFly: true),
            new TripPlan([new TripLeg(LegKind.Fly, [Vector3.Zero, new(0, 2, 0), new(0, 10, 60), new(0, 1, 200)], AirMode.Fly, Land: true)], true, "", null));
        flight.Run(landed, 60);
        Assert.Equal(TripPhase.Done, landed.Phase);
        Assert.DoesNotContain("stood", landed.TimesLine);
    }

    [Fact]
    public void TheTimesLineSetsEachKindsEstimateBesideItsRealTime()
    {
        var sim = new Sim();
        var request = Request(new Vector3(0, 0, 200), mayFly: true);
        var trip = new Trip(request, seed: 3, openAhead: null);
        trip.Begin(sim.T);
        sim.Run(trip, 0.5);
        trip.Planned(TripTimeModel.Starting.Estimate(Flight(), request), sim.T);
        sim.Run(trip, 60);

        var line = trip.TimesLine;
        Assert.StartsWith("times, estimated/real seconds:", line);
        // The simulated character mounts in 1 s, lifts off 0.5 s after the jump and lands 1 s after the press (a frame or two more each).
        Assert.Contains("mount 1.7/1.", line);
        Assert.Contains("take-off 0.8/0.", line);
        Assert.Contains("land 1.0/1.", line);
        Assert.Contains("total ", line);
        Assert.Contains("planning 0.5", line);
        Assert.Contains("1 way", line);
        // Kinds the trip had nothing of are left out.
        Assert.DoesNotContain("link", line);
        Assert.DoesNotContain("walk", line);
    }

    [Fact]
    public void ATripStoppedBeforeItsWayWasFoundSaysSo()
    {
        var trip = new Trip(Request(new Vector3(0, 0, 200)), seed: 3, openAhead: null);
        trip.Begin(0);
        trip.Tick(new TripSense { Time = 2 });
        trip.Stop("stopped");

        Assert.Null(trip.Estimate);
        Assert.Contains("no way was planned", trip.TimesLine);
        Assert.Contains("planning 2.0", trip.TimesLine);
    }

    // The movement values the trip measures for itself: only steps that finished normally give a sample.

    private static float? SampleOf(Trip trip, MoveMeasure what)
        => trip.Samples.Where(s => s.What == what).Select(s => (float?)s.Value).SingleOrDefault();

    [Fact]
    public void AFlightMeasuresItsMountingTakeOffAndLanding()
    {
        var sim = new Sim { Manual = false };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true), Flight());

        sim.Run(trip, 60);

        Assert.Equal(TripPhase.Done, trip.Phase);
        // The simulated character mounts 1 s after the press, flies 0.5 s after the jump (in place) and is down 1 s after
        // the press; the trip sees each a frame or two later.
        Assert.InRange(SampleOf(trip, MoveMeasure.Mount) ?? -1, 1.0f, 1.0f + 3 * (float)Frame);
        Assert.InRange(SampleOf(trip, MoveMeasure.TakeOffStandingAuto) ?? -1, 0.5f, 0.5f + 3 * (float)Frame);
        Assert.InRange(SampleOf(trip, MoveMeasure.TakeOffStandingAutoYalms) ?? -1, 0f, 0.3f);
        Assert.InRange(SampleOf(trip, MoveMeasure.Land) ?? -1, 1.0f, 1.0f + 3 * (float)Frame);
        Assert.Null(SampleOf(trip, MoveMeasure.TakeOffStandingManual));
    }

    [Fact]
    public void TakeOffsAreMeasuredUnderTheGamesTakeOffModeAndNotAtAllWhenItIsUnknown()
    {
        var manual = new Sim { Manual = true };
        var trip = Started(manual, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        manual.Run(trip, 60);
        Assert.NotNull(SampleOf(trip, MoveMeasure.TakeOffStandingManual));
        Assert.Null(SampleOf(trip, MoveMeasure.TakeOffStandingAuto));

        var unknown = new Sim();
        var other = Started(unknown, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        unknown.Run(other, 60);
        Assert.Equal(TripPhase.Done, other.Phase);
        Assert.DoesNotContain(other.Samples, s => s.What is >= MoveMeasure.TakeOffStandingAuto and <= MoveMeasure.TakeOffMovingManualYalms);
        Assert.NotNull(SampleOf(other, MoveMeasure.Mount));
    }

    [Fact]
    public void AMountThatNeededASecondPressGivesNoMountingSample()
    {
        var sim = new Sim { MountWorks = false, Manual = false };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        Assert.Equal(TripPress.Mount, sim.Step(trip).Press);
        sim.MountWorks = true;

        sim.Run(trip, 60);

        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Null(SampleOf(trip, MoveMeasure.Mount));
        Assert.NotNull(SampleOf(trip, MoveMeasure.TakeOffStandingAuto));
        Assert.NotNull(SampleOf(trip, MoveMeasure.Land));
    }

    [Fact]
    public void FailedStepsGiveNoSamples()
    {
        var noTakeOff = new Sim { TakeOffWorks = false, Manual = false };
        var trip = Started(noTakeOff, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        noTakeOff.Run(trip, 60);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.NotNull(SampleOf(trip, MoveMeasure.Mount));
        Assert.Null(SampleOf(trip, MoveMeasure.TakeOffStandingAuto));

        var noLanding = new Sim { LandWorks = false, Manual = false };
        var landing = Started(noLanding, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        noLanding.Run(landing, 60, t => t.Phase == TripPhase.Replanning);
        // Refused: tried once more elsewhere (the way down to it as the re-plan), refused again.
        landing.Planned(new TripPlan(new[] { new TripLeg(LegKind.Fly, new[] { noLanding.At, new Vector3(6, TripPlanner.Hover, 200) }, AirMode.Fly, Land: true) }, false, "", null), noLanding.T);
        noLanding.Run(landing, 60);
        Assert.Equal(TripPhase.Failed, landing.Phase);
        Assert.NotNull(SampleOf(landing, MoveMeasure.TakeOffStandingAuto));
        Assert.Null(SampleOf(landing, MoveMeasure.Land));
    }

    [Fact]
    public void ATalkDuringTheTakeOffSpoilsItsSampleAndCountsAsHeldTime()
    {
        var sim = new Sim { Manual = false };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        sim.Run(trip, 10, t => t.Phase == TripPhase.TakeOff);
        Assert.Equal(TripPress.Jump, sim.Step(trip).Press);
        for (var i = 0; i < 9; i++)
        {
            trip.Wait(sim.Sense(), talking: true);
            sim.T += Frame;
        }

        sim.Run(trip, 60);

        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Null(SampleOf(trip, MoveMeasure.TakeOffStandingAuto));
        Assert.NotNull(SampleOf(trip, MoveMeasure.Mount));
        Assert.NotNull(SampleOf(trip, MoveMeasure.Land));
        Assert.InRange(trip.Real[TripTimeKind.Held], 8 * Frame, 10 * Frame);
    }

    [Fact]
    public void TheMountsOwnCastCountsAsMountingAndKeepsItsSample()
    {
        var sim = new Sim { Manual = false };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        Assert.Equal(TripPress.Mount, sim.Step(trip).Press);
        // The game reports the mount's summoning as a cast: the driver holds the trip meanwhile.
        for (var i = 0; i < 15; i++)
        {
            trip.Wait(sim.Sense() with { Busy = true });
            sim.T += Frame;
        }

        sim.Run(trip, 60);

        Assert.InRange(SampleOf(trip, MoveMeasure.Mount) ?? -1, 1.0f, 1.0f + 3 * (float)Frame);
        Assert.InRange(trip.Real[TripTimeKind.Mount], 1.0, 1.0 + 5 * Frame);
        Assert.Equal(0.0, trip.Real[TripTimeKind.Held]);
    }

    [Fact]
    public void AFreezeOfTheGameDuringAStepSpoilsItsSample()
    {
        // The game froze for 2 s while the mount was being summoned (a hitch loading the mount's model): the trip sees it
        // mounted 3 s after the press, which says nothing about how long mounting takes.
        var sim = new Sim { Manual = false };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        Assert.Equal(TripPress.Mount, sim.Step(trip).Press);
        sim.Step(trip);
        sim.T += 2;

        sim.Run(trip, 60);

        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Null(SampleOf(trip, MoveMeasure.Mount));
        // The steps after it are timed as ever.
        Assert.NotNull(SampleOf(trip, MoveMeasure.TakeOffStandingAuto));
        Assert.NotNull(SampleOf(trip, MoveMeasure.Land));
    }

    [Fact]
    public void ALinksLoadingScreenMayStallTheFramesWithoutSpoilingItsTime()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        sim.Step(trip);
        sim.Run(trip, 3, t => t.Over);
        // The loading screen holds the frames for a second and a half: part of what taking the link costs.
        sim.T += 1.5;
        sim.Run(trip, 3.5, t => t.Over);
        trip.LinkTaken(sim.T);

        Assert.InRange(SampleOf(trip, MoveMeasure.LinkLift) ?? -1, 8f, 8f + 3 * (float)Frame);
    }

    // The speed book's samples: steady stretches of a ride or a flight, nothing of a start, a turn or a held moment.

    [Fact]
    public void ARideGivesItsSteadySpeedAndNothingOfItsStartsAndTurns()
    {
        // The mount needs a second to reach its 9 y/s and slows to two thirds while turning; the way has two right angles.
        var sim = new Sim { SpeedUpSeconds = 1, TurnShare = 0.66f };
        var goal = new Vector3(60, 0, 140);
        var trip = Started(sim, Request(goal), Walk(Vector3.Zero, new Vector3(0, 0, 70), new Vector3(60, 0, 70), goal) with { MountFirst = true });

        sim.Run(trip, 60);

        Assert.Equal(TripPhase.Done, trip.Phase);
        var samples = trip.SpeedSamples;
        Assert.True(samples.Count >= 4, $"{samples.Count} samples");
        Assert.All(samples, s => Assert.Equal((SpeedKind.Ride, 9f), (s.Kind, MathF.Round(s.Speed, 1))));
        // Nothing measured on foot.
        var onFoot = new Sim();
        var walk = Started(onFoot, Request(new Vector3(0, 0, 60)), Walk(Vector3.Zero, new Vector3(0, 0, 60)));
        onFoot.Run(walk, 20);
        Assert.Empty(walk.SpeedSamples);
    }

    [Fact]
    public void AFlightGivesItsCruisingSpeedAndATalkMidRideEndsTheStretch()
    {
        // Up 20 yalms, 200 yalms level, down to land: the steep climb and descent aren't measured, the level cruise is.
        var sim = new Sim { Manual = false };
        var level = new TripPlan(new[] { new TripLeg(LegKind.Fly, new[] { Vector3.Zero, new Vector3(0, 20, 30), new Vector3(0, 20, 230), new Vector3(0, 1, 260) },
            AirMode.Fly, Land: true) }, true, "", null);
        var trip = Started(sim, Request(new Vector3(0, 0, 260), mayFly: true), level);
        sim.Run(trip, 60);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.True(trip.SpeedSamples.Count >= 2, $"{trip.SpeedSamples.Count} samples");
        // The last of a run-up from standing is within what counts as steady, and takes a hair off the first stretch.
        Assert.All(trip.SpeedSamples, s => Assert.Equal(SpeedKind.Fly, s.Kind));
        Assert.All(trip.SpeedSamples, s => Assert.InRange(s.Speed, 14.9f, 15.05f));

        // 3 s of riding, a 5 s talk, 3 s more: two stretches, never one across the talk.
        var rider = new Sim();
        var goal = new Vector3(0, 0, 100);
        var ride = Started(rider, Request(goal), Walk(Vector3.Zero, goal) with { MountFirst = true });
        rider.Run(ride, 4.5);
        for (var end = rider.T + 5; rider.T < end; rider.T += Frame) ride.Wait(rider.Sense(), talking: true);
        rider.Run(ride, 30);
        Assert.Equal(TripPhase.Done, ride.Phase);
        Assert.All(ride.SpeedSamples, s => Assert.InRange(s.Seconds, SpeedWatch.Shortest, SpeedWatch.Longest + SpeedWatch.Piece));
        Assert.All(ride.SpeedSamples, s => Assert.Equal(9f, s.Speed, 1));
    }

    [Fact]
    public void ALongTalkMidRideIsHeldTimeNotRidingTime()
    {
        var sim = new Sim();
        var goal = new Vector3(0, 0, 60);
        var trip = Started(sim, Request(goal), Walk(Vector3.Zero, goal) with { MountFirst = true });
        sim.Run(trip, 3);
        Assert.Equal(TripPhase.Walk, trip.Phase);
        for (var end = sim.T + 20; sim.T < end; sim.T += Frame) trip.Wait(sim.Sense(), talking: true);

        sim.Run(trip, 30);

        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.InRange(trip.Real[TripTimeKind.Held], 19.9, 20.1);
        Assert.InRange(trip.Real[TripTimeKind.Ride], 4, 8);
        Assert.Contains("held -/20.0", trip.TimesLine);
    }

    [Fact]
    public void AMountThatClimbsLessSteeplyThanToldGivesItsClimbAngle()
    {
        var steep = new TripPlan(new[] { new TripLeg(LegKind.Fly, new[] { Vector3.Zero, new Vector3(0, 40, 40), new Vector3(0, 40, 200) }, AirMode.Fly) },
            false, "", null);
        var capped = new Sim { Mounted = true, Manual = false, ClimbCapDegrees = 20 };
        var trip = Started(capped, Request(new Vector3(0, 40, 200), mayFly: true, mounted: true), steep);
        capped.Run(trip, 8);
        Assert.InRange(SampleOf(trip, MoveMeasure.Climb) ?? -1, 18f, 21f);

        // A mount that climbs as steeply as it is told says nothing about how steeply it can climb.
        var free = new Sim { Mounted = true, Manual = false };
        var told = Started(free, Request(new Vector3(0, 40, 200), mayFly: true, mounted: true), steep);
        free.Run(told, 8);
        Assert.Null(SampleOf(told, MoveMeasure.Climb));
    }

    [Fact]
    public void ATakenLinkGivesItsTimeAndAFailedOneNone()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        Assert.Same(Lift, sim.Step(trip).Take);
        sim.Run(trip, 8, t => t.Over);
        trip.LinkTaken(sim.T);

        Assert.InRange(SampleOf(trip, MoveMeasure.LinkLift) ?? -1, 8f, 8f + 2 * (float)Frame);

        var failing = new Sim();
        var failed = Started(failing, Request(new Vector3(0, 90, 30)), ByLift());
        failing.Run(failed, 20, t => t.Phase == TripPhase.Link);
        failing.Run(failed, 3);
        failed.LinkFailed("The lift's attendant isn't there.", failing.T);
        Assert.Empty(failed.Samples);
    }

    [Fact]
    public void TheTimesLineSaysHowTheTripEndedAndLeavesOutKindsOfNoTime()
    {
        var sim = new Sim();
        var arrived = Started(sim, Request(new Vector3(0, 0, 30)), Walk(Vector3.Zero, new Vector3(0, 0, 30)));
        sim.Run(arrived, 20);
        Assert.EndsWith("; arrived", arrived.TimesLine);

        var walking = new Sim();
        var stopped = Started(walking, Request(new Vector3(0, 0, 30)), Walk(Vector3.Zero, new Vector3(0, 0, 30)));
        walking.Run(stopped, 1);
        stopped.Stop("stopped");
        Assert.EndsWith("; stopped", stopped.TimesLine);

        var failing = new Sim { TakeOffWorks = false };
        var failed = Started(failing, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        failing.Run(failed, 60);
        Assert.EndsWith("; failed", failed.TimesLine);

        // Under a twentieth of a second on both sides: left out.
        var estimate = new TripSeconds();
        estimate.Add(TripTimeKind.Walk, 5);
        estimate.Add(TripTimeKind.Crossing, 0.04);
        var real = new TripSeconds();
        real.Add(TripTimeKind.Walk, 5.2);
        real.Add(TripTimeKind.Crossing, 0.01);
        real.Add(TripTimeKind.Replanning, 0.02);
        var line = TripSeconds.Line(estimate, real, 1, TripEnd.Arrived);
        Assert.Contains("walk 5.0/5.2", line);
        Assert.DoesNotContain("crossing", line);
        Assert.DoesNotContain("re-planning", line);
    }

    [Fact]
    public void TheRealTimesHandedOutAreACopy()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 0, 30)), Walk(Vector3.Zero, new Vector3(0, 0, 30)));
        sim.Run(trip, 2);
        var early = trip.Real;
        var walked = early[TripTimeKind.Walk];
        sim.Run(trip, 2);
        Assert.Equal(walked, early[TripTimeKind.Walk]);
        Assert.True(trip.Real[TripTimeKind.Walk] > walked);
    }

    [Fact]
    public void ACharacterInCombatStartsAWalkableLegWithoutMounting()
    {
        var goal = new Vector3(0, 0, 44);
        var sim = new Sim { MountWorks = false, InCombat = true };
        var trip = Started(sim, Request(goal), Walk(Vector3.Zero, goal) with { MountFirst = true });
        sim.Step(trip);
        Assert.True(sim.Step(trip).Move);
        sim.Run(trip, 12);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Empty(sim.Presses);
    }

    [Fact]
    public void ARefusedMountForFlightStillWaitsForItsBoundedRetry()
    {
        var sim = new Sim { MountWorks = false };
        var trip = Started(sim, Request(new Vector3(0, 1, 200), mayFly: true), Flight());
        Assert.Equal(TripPress.Mount, sim.Step(trip).Press);

        Assert.Equal(TripPhase.Mount, trip.Phase);
        sim.Run(trip, 20);
        Assert.False(trip.TakeOffRefused);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        // Two tries, and the one free repeat of a press that started no cast.
        Assert.Equal(3, sim.Presses.Count(p => p == TripPress.Mount));
        Assert.DoesNotContain(sim.Orders, o => o.Move);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(-90)]
    public void FlightClimbsOutOfTheTakeOffColumnBeforeSettingOut(float facingDegrees)
    {
        // The Lakeland departure from Regitt has two corners directly overhead before the long eastward leg.
        var sim = new Sim { Mounted = true, Facing = facingDegrees * MathF.PI / 180 };
        var clearance = new Vector3(0, 7.4f, 0);
        var ahead = new Vector3(252.1f, 40.5f, -47);
        var plan = new TripPlan([new TripLeg(LegKind.Fly, [Vector3.Zero, new(0, 2.9f, 0), clearance, ahead])], false, "", null);
        var trip = Started(sim, Request(ahead, mayFly: true, mounted: true), plan);

        sim.Run(trip, 4, _ => sim.At.Y >= clearance.Y - 0.6f);
        Assert.True(sim.At.Y >= clearance.Y - 0.6f, $"Did not clear the launch, stopped at {sim.At}.");
        Assert.True(sim.HorizontalTravel <= 0.6f, $"Flew {sim.HorizontalTravel:F1} yalms sideways while climbing the column.");

        sim.Run(trip, 4, _ => sim.At.X > 25f);
        Assert.True(sim.At.X > 25f, $"Did not join the eastward leg, stopped at {sim.At}.");
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        Assert.DoesNotContain(sim.Orders, order => order.Replan);
    }

    [Fact]
    public void ARampsEndReachedFromBelowIsClimbedAsALiftAndFlownOnWithoutHovering()
    {
        // Close under a forward take-off ramp's end the mount climbs straight to it: only up put in, the steering's pitch set for the
        // way on, so it flies on once the end is reached (it pushed along its facing and hovered for its pitch before).
        var spot = Vector3.Zero;
        var end = new Vector3(6, 6, 0);
        var points = new Vector3[] { spot, end, new(40, 9, 0) };
        // Facing along the ramp, as a forward take-off does.
        var sim = new Sim { At = new Vector3(6, 2, 0.3f), Mounted = true, Flying = true, Speed = 6f, Facing = Heading.Of(Vector3.UnitX), ClimbCarries = true };
        var leg = new TripLeg(LegKind.Fly, points) { Ramp = new TakeOffRamp(0, 1, 0, 8.5f, null) };
        var trip = Started(sim, Request(points[^1], mayFly: true, mounted: true) with { From = sim.At, Flying = true }, new TripPlan([leg], false, "", null));

        sim.Run(trip, 4, _ => sim.At.X > 12f);
        Assert.True(sim.At.X > 12f, $"Did not fly on from the ramp's end, stopped at {sim.At}.");
        var lastLift = sim.Orders.FindLastIndex(o => o.Lift);
        Assert.True(lastLift >= 0, "Did not climb straight to the ramp's end.");
        var held = sim.Orders.Skip(lastLift + 1).Take(30).Count(o => !o.Move);
        Assert.True(held == 0, $"Hovered {held} frames after the climb to the ramp's end.");
    }

    [Fact]
    public void AStraightClimbOffTheAirKeepsItsPush()
    {
        // A mount come down onto water or ground mid-flight (neither flying nor diving) takes no up at all: a straight climb is no lift
        // there, it keeps its push along the facing as before.
        var sim = new Sim { Mounted = true, Flying = true, Speed = 9f, Facing = 1.2f };
        var goal = new Vector3(0, 30, 0);
        var plan = new TripPlan([new TripLeg(LegKind.Fly, [Vector3.Zero, goal])], false, "", null);
        var trip = Started(sim, Request(goal, mayFly: true, mounted: true) with { Flying = true }, plan);

        for (var i = 0; i < 3; i++) sim.Step(trip);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        Assert.Contains(sim.Orders, o => o.Lift);
        sim.Flying = false;
        var down = sim.Orders.Count;
        for (var i = 0; i < 10; i++) sim.Step(trip);
        var after = sim.Orders.Skip(down).ToList();
        Assert.Contains(after, o => o.Move && MathF.Abs(o.Pitch - MathF.PI / 2) < 0.001f);
        Assert.DoesNotContain(after, o => o.Lift);
    }

    [Fact]
    public void ALiftCarriedOffItsCornerFliesOnToItWithoutHoveringForItsPitch()
    {
        // A straight climb brushing a cliff face is carried 1.5 yalms off its corner before it reaches the corner's height: steered
        // across to the corner from there, it doesn't hover for its pitch (set for the way on during the lift) to come back up.
        var points = new Vector3[] { new(0, 0, 0), new(0.3f, 9f, 0), new(0.3f, 10f, -30f) };
        var sim = new Sim { At = points[0], Mounted = true, Flying = true, Speed = 6f, Facing = -MathF.PI / 2, LiftDrift = new Vector3(2.5f, 0, 0) };
        var plan = new TripPlan([new TripLeg(LegKind.Fly, points)], false, "", null);
        var trip = Started(sim, Request(points[^1], mayFly: true, mounted: true) with { From = sim.At, Flying = true }, plan);

        sim.Run(trip, 3, _ => sim.Orders.Count > 0 && !sim.Orders[^1].Lift && sim.Orders.Any(o => o.Lift));
        Assert.Contains(sim.Orders, o => o.Lift);
        Assert.True(sim.At.Y < 8.5f, $"Reached the corner's height before being carried off it, at {sim.At}.");
        var letGo = sim.Orders.Count - 1;
        sim.Run(trip, 1);
        var held = sim.Orders.Skip(letGo).Take(15).Count(o => !o.Move);
        Assert.True(held == 0, $"Hovered {held} frames after the lift let go short of its corner.");
    }

    [Fact]
    public void PassingBesideTheWaterlineCorrectsTheOffsetBeforeRising()
    {
        var sim = new Sim { Diving = true, Speed = 5f };
        var goal = new Vector3(0, 7, 0);
        var leg = new TripLeg(LegKind.Fly, [Vector3.Zero, goal], AirMode.Dive) { Surface = true };
        var trip = Started(sim, Request(goal, mayFly: true) with { Diving = true, MayMount = false },
            new TripPlan([leg], false, "", null));
        sim.Run(trip, 2, _ => sim.At.Y >= 4);
        sim.At = goal + Vector3.UnitX;
        sim.Run(trip, 0.6);
        Assert.False(trip.Over);
        Assert.True(Math.Abs(sim.At.X) < 0.6f);
        Assert.True(sim.At.Y > goal.Y);
        sim.Diving = false;
        sim.Run(trip, 1);
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SurfacingBesideTheOpeningStillNeedsABoundedHorizontalCorrection(bool reachesOpening)
    {
        var sim = new Sim { Diving = true, Speed = 5f };
        var goal = new Vector3(0, 7, 0);
        var leg = new TripLeg(LegKind.Fly, [Vector3.Zero, goal], AirMode.Dive) { Surface = true };
        var trip = Started(sim, Request(goal, mayFly: true, range: 1.5f) with { Diving = true, MayMount = false },
            new TripPlan([leg], false, "", null));
        sim.Run(trip, 2, _ => sim.At.Y >= 4);
        sim.At = goal + 2.4f * Vector3.UnitX;
        sim.Step(trip);
        sim.Diving = false;
        sim.At = goal + new Vector3(2.3f, 2, 0);
        var correct = sim.Step(trip);
        Assert.False(trip.Over);
        Assert.True(correct.Move);
        Assert.Equal(0f, correct.Pitch);
        Assert.True(Heading.Direction(correct.Heading).X < 0);
        if (reachesOpening) sim.At = goal + 2 * Vector3.UnitY;
        else sim.Speed = 0;
        sim.Run(trip, 3);
        Assert.Equal(reachesOpening ? TripPhase.Done : TripPhase.Failed, trip.Phase);
    }

    [Theory]
    [InlineData(true, 0.70f, TripPhase.Link)]
    [InlineData(true, 0.81f, TripPhase.Cruise)]
    [InlineData(false, 0.70f, TripPhase.Cruise)]
    [InlineData(false, 0.58f, TripPhase.Done)]
    public void SurfacingUsesTheLegsArrivalRangeOnlyAfterLeavingTheWater(bool link, float offset, TripPhase expected)
    {
        var opening = Lift.From;
        var sim = new Sim { At = opening - 7 * Vector3.UnitY, Diving = true };
        var leg = new TripLeg(LegKind.Fly, [sim.At, opening], AirMode.Dive) { Surface = true };
        var trip = Started(sim, Request(link ? Lift.To : opening, mayFly: true) with { From = sim.At, Diving = true, MayMount = false },
            new TripPlan(link ? [leg, TripLeg.Taking(Lift)] : [leg], false, "", null));
        sim.Run(trip, 2, _ => sim.At.Y >= opening.Y - 3);
        sim.At = opening + offset * Vector3.UnitX;
        sim.Speed = 0;
        var underwater = sim.Step(trip);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        Assert.Equal(offset <= 0.6f, underwater.Pitch > 0);

        sim.Diving = false;
        sim.At += 2 * Vector3.UnitY;
        sim.Step(trip);
        Assert.Equal(expected, trip.Phase);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(5f)]
    public void LosingTheDiveFlagFarFromTheSurfaceOpeningDoesNotStartTheRiseDeadline(float rise)
    {
        var sim = new Sim { Diving = true, Speed = 5f };
        var goal = new Vector3(0, rise, 30);
        var leg = new TripLeg(LegKind.Fly, [sim.At, goal], AirMode.Dive) { Surface = true };
        var trip = Started(sim, Request(goal, mayFly: true) with { Diving = true, MayMount = false },
            new TripPlan([leg], false, "", null));

        // A two-point leg is already on its last segment while the opening is still far away.
        sim.Run(trip, 1);
        Assert.True(goal.Z - sim.At.Z > 20);
        sim.Diving = false;
        var before = sim.At.Z;
        sim.Run(trip, 0.1);
        sim.Diving = true;
        Assert.True(sim.At.Z > before);
        sim.Run(trip, 3);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        Assert.True(goal.Z - sim.At.Z > 5);

        sim.Run(trip, 4, _ => sim.At.Z >= goal.Z - 0.6f && sim.At.Y >= goal.Y);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        sim.Diving = false;
        sim.Step(trip);
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Fact]
    public void ABrieflyClearedDivingFlagDeepUnderTheOpeningDoesNotTimeOutTheClimb()
    {
        var sim = new Sim { Diving = true, Speed = 5f };
        var goal = new Vector3(0, 30, 0);
        var leg = new TripLeg(LegKind.Fly, [sim.At, goal], AirMode.Dive) { Surface = true };
        var trip = Started(sim, Request(goal, mayFly: true) with { Diving = true, MayMount = false },
            new TripPlan([leg], false, "", null));

        sim.Run(trip, 1);
        Assert.True(goal.Y - sim.At.Y > 20);
        sim.Diving = false;
        Assert.False(sim.Step(trip).Move);
        sim.Diving = true;
        sim.Run(trip, 3);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        Assert.InRange(sim.At.Y, 19, 21);

        sim.Run(trip, 4, _ => sim.At.Y >= goal.Y);
        sim.Diving = false;
        sim.Step(trip);
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Fact]
    public void DriftingAwayFromTheOpeningLeavesTheRiseCheckUntilTheSwimmerReturns()
    {
        var sim = new Sim { Diving = true, Speed = 5f };
        var goal = new Vector3(0, 7, 0);
        var leg = new TripLeg(LegKind.Fly, [sim.At, goal], AirMode.Dive) { Surface = true };
        var trip = Started(sim, Request(goal, mayFly: true) with { Diving = true, MayMount = false },
            new TripPlan([leg], false, "", null));

        sim.Run(trip, 2, _ => sim.At.Y >= goal.Y);
        Assert.True(sim.Step(trip).Pitch > 0);
        // The last waypoint has already been passed, but the current carries us off it.
        sim.At = goal - Vector3.UnitZ * 20;
        sim.Diving = false;
        sim.Run(trip, 3);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        Assert.True(sim.At.Z > -10);
        sim.Run(trip, 3);
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Fact]
    public void ClearingTheDivingFlagBelowTheOpeningCannotFinishTheTrip()
    {
        var sim = new Sim { Diving = true, Speed = 5f };
        var goal = new Vector3(0, 7, 0);
        var leg = new TripLeg(LegKind.Fly, [Vector3.Zero, goal], AirMode.Dive) { Surface = true };
        var trip = Started(sim, Request(goal, mayFly: true) with { Diving = true, MayMount = false },
            new TripPlan([leg], false, "", null));
        sim.Run(trip, 2, _ => sim.At.Y >= 4);
        sim.At = goal;
        Assert.True(sim.Step(trip).Pitch > 0);
        sim.Diving = false;
        sim.At = goal - 4 * Vector3.UnitY;
        sim.Speed = 0;
        sim.Step(trip);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
        sim.Run(trip, 3);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.True(trip.FailureRetryable);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWideArrivalRangeCannotSkipTheOpeningWhenDivingClearsEarly(bool positionCatchesUp)
    {
        var sim = new Sim { Diving = true, Speed = 5f };
        var goal = new Vector3(0, 7, 0);
        var leg = new TripLeg(LegKind.Fly, [Vector3.Zero, goal], AirMode.Dive) { Surface = true };
        var trip = Started(sim, Request(goal, mayFly: true, range: 5f) with { Diving = true, MayMount = false },
            new TripPlan([leg], false, "", null));
        sim.Run(trip, 2, _ => sim.At.Y >= goal.Y - 3);
        sim.Diving = false;
        sim.Speed = 0;
        Assert.False(sim.Step(trip).Move);
        Assert.Equal(TripPhase.Cruise, trip.Phase);

        if (positionCatchesUp) sim.At = goal + Vector3.UnitY;
        sim.Run(trip, 3);
        Assert.Equal(positionCatchesUp ? TripPhase.Done : TripPhase.Failed, trip.Phase);
        if (!positionCatchesUp) Assert.True(trip.FailureRetryable);
    }

    [Fact]
    public void CrossingTheWaterlineAfterCorrectingBesideItDoesNotDiveBackDown()
    {
        var sim = new Sim { Diving = true, Speed = 5f };
        var goal = new Vector3(0, 7, 0);
        var leg = new TripLeg(LegKind.Fly, [Vector3.Zero, goal], AirMode.Dive) { Surface = true };
        var trip = Started(sim, Request(goal, mayFly: true) with { Diving = true, MayMount = false },
            new TripPlan([leg], false, "", null));
        sim.Run(trip, 2, _ => sim.At.Y >= 4);
        sim.At = goal + Vector3.UnitX;
        sim.Step(trip);
        sim.At = goal + 0.55f * Vector3.UnitX;
        Assert.True(sim.Step(trip).Pitch > 1f);
        sim.At = goal + 2 * Vector3.UnitY;
        sim.Diving = false;
        sim.Step(trip);
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Theory]
    [InlineData(1.5f, true)]
    [InlineData(5f, true)]
    [InlineData(1.5f, false)]
    public void ASwimmerMustSurfaceBeforeTheTripIsDone(float range, bool surfaces)
    {
        var sim = new Sim { Diving = true, Speed = 5f };
        var goal = new Vector3(0, 7, 0);
        var leg = new TripLeg(LegKind.Fly, [Vector3.Zero, new(0, 5.5f, 0), goal], AirMode.Dive) { Surface = true };
        var request = Request(goal, mayFly: true, range: range) with { Diving = true, MayMount = false };
        var trip = Started(sim, request, new TripPlan([leg], false, "", null));

        sim.Run(trip, 4, _ => sim.At.Y >= goal.Y);
        Assert.False(trip.Over);
        Assert.True(sim.At.Y >= goal.Y);
        sim.At = goal;
        sim.Speed = 0;
        sim.Diving = !surfaces;
        sim.Run(trip, 3);
        Assert.Equal(surfaces ? TripPhase.Done : TripPhase.Failed, trip.Phase);
        Assert.Empty(sim.Presses);
        Assert.DoesNotContain(sim.Orders, o => o.Lift);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStraightDiveUnderWaterKeepsItsPush(bool mounted)
    {
        // Whether the game moves a swimmer on up or down alone is unconfirmed: under water a straight dive isn't put in as a lift.
        var sim = new Sim { Mounted = mounted, Diving = true, Speed = 10f, Facing = 1.2f };
        var goal = new Vector3(0, -30, 0);
        var plan = new TripPlan([new TripLeg(LegKind.Fly, [Vector3.Zero, goal], AirMode.Dive)], false, "", null);
        var trip = Started(sim, Request(goal, mayFly: true, mounted: mounted) with { Diving = true, MayMount = mounted }, plan);

        sim.Run(trip, 6);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.DoesNotContain(sim.Orders, o => o.Press == TripPress.Mount);
        Assert.Contains(sim.Orders, o => o.Move && MathF.Abs(o.Pitch + MathF.PI / 2) < 0.001f);
        Assert.DoesNotContain(sim.Orders, o => o.Lift);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void VerticalFlightKeepsItsBearingWhileClimbingOrDescending(int sign)
    {
        const float facing = 1.2f;
        var sim = new Sim { Mounted = true, Flying = true, Speed = 15f, Facing = facing };
        var goal = new Vector3(0, sign * 50, 0);
        var plan = new TripPlan([new TripLeg(LegKind.Fly, [Vector3.Zero, goal])], false, "", null);
        var trip = Started(sim, Request(goal, mayFly: true, mounted: true) with { Flying = true }, plan);

        sim.Run(trip, 6);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.All(sim.Orders.Where(o => o.Move), o => Assert.InRange(MathF.Abs(Heading.Wrap(o.Heading - facing)), 0f, 0.05f));
        // Only up or down is put in: a push along the heading would carry the mount off the column.
        Assert.Contains(sim.Orders, o => o.Lift);
        Assert.All(sim.Orders.Where(o => o.Lift), o => Assert.Equal(sign * MathF.PI / 2, o.Pitch, 0.001f));
    }

    [Fact]
    public void AStraightTakeOffClimbsInPlaceWithoutPushAsTheGameMovesIt()
    {
        // The game carries a mount pushed along its heading sideways even while it climbs straight: a straight climb is put in as up
        // alone, so it climbs in place to its corner (the take-off from beside a node, from the tester's log, 12:44).
        var points = new Vector3[] { new(0, 0, 0), new(0.3f, 3f, 0.2f), new(0.3f, 4.1f, 0.2f), new(12f, 38f, -26f) };
        var sim = new Sim { At = points[0], Mounted = true, Flying = true, Speed = 6f, Facing = -2.48f, ClimbCarries = true };
        var plan = new TripPlan([new TripLeg(LegKind.Fly, points)], false, "", null);
        var trip = Started(sim, Request(points[^1], mayFly: true, mounted: true) with { From = sim.At, Flying = true }, plan);

        sim.Run(trip, 3, _ => sim.At.Y >= 4.1f);
        Assert.True(sim.At.Y >= 4.1f, $"Did not climb to the corner, stopped at {sim.At}.");
        Assert.Contains(sim.Orders, o => o.Lift);
        Assert.InRange(Vector2.Distance(new(sim.At.X, sim.At.Z), new(0.3f, 0.2f)), 0f, 0.6f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(90f)] // the way on leads off to the side, or back: the mount climbed as it stood and hovered to come round
    [InlineData(180f)]
    [InlineData(-135f)]
    public void AStraightClimbInFlightFliesOnWithoutHovering(float offDegrees)
    {
        // Heritage Found, a climb up a cliff face on the way from a node (from a tester's log, 15:35): the corner lies almost
        // straight above, the way on from it is nearly level. The steering's pitch, set to the straight climb, came back from it
        // once the corner was passed, and the mount hovered half a second for it.
        var points = new Vector3[] { new(-220.1f, 40f, -577.3f), new(-220.4f, 49.1f, -577.8f), new(-227.7f, 49.4f, -578.8f), new(-260f, 52f, -598f) };
        var sim = new Sim { At = points[0], Mounted = true, Flying = true, Speed = 20f, Facing = Heading.Wrap(Heading.Of(points[2] - points[1]) + offDegrees * MathF.PI / 180) };
        var plan = new TripPlan([new TripLeg(LegKind.Fly, points)], false, "", null);
        var trip = Started(sim, Request(points[^1], mayFly: true, mounted: true) with { From = sim.At, Flying = true }, plan);

        sim.Run(trip, 4, _ => sim.At.X < -230f);
        Assert.True(sim.At.X < -230f, $"Did not fly on from the climb, stopped at {sim.At}.");
        var lastLift = sim.Orders.FindLastIndex(o => o.Lift);
        Assert.True(lastLift >= 0, "Did not climb straight.");
        var held = sim.Orders.Skip(lastLift + 1).Count(o => !o.Move);
        Assert.True(held == 0, $"Hovered {held} frames after the climb.");
        // The climb itself keeps facing as it did; from its top the mount flies straight for the next corner.
        Assert.All(sim.Orders.Where(o => o.Lift), o => Assert.Equal(sim.Orders[lastLift].Heading, o.Heading, 3));
        Assert.InRange(MathF.Abs(Heading.Wrap(sim.Orders[lastLift + 1].Heading - Heading.Of(points[2] - points[1]))), 0, 10 * MathF.PI / 180);
    }

    [Fact]
    public void ALiftDownIntoWaterStillComesRoundBeforeItSwimsOn()
    {
        var points = new Vector3[] { new(0, 6, 0), new(0, -8f, 0), new(0, -9f, 60) };
        var sim = new Sim { At = points[0], Mounted = true, Flying = true, Speed = 20f, Facing = MathF.PI };
        var trip = Started(sim, Request(points[^1], mayFly: true, mounted: true) with { From = sim.At, Flying = true },
            new TripPlan([new TripLeg(LegKind.Fly, points, AirMode.Either)], false, "", null));
        // Under water in the frame after the lift, at the corner already.
        sim.Run(trip, 8, _ => sim.At.Y < -3f);
        Assert.True(sim.Orders[^1].Lift);
        (sim.Flying, sim.Diving, sim.At) = (false, true, new Vector3(0, -8f, 0));
        var before = sim.Orders.Count;
        sim.Run(trip, 0.1);
        Assert.All(sim.Orders.Skip(before), o => Assert.False(o.Move));
    }

    [Fact]
    public void ALiftLetGoShortOfItsCornerFliesOnForTheCornerWithoutHovering()
    {
        // The wind (or a cliff it brushes) carries the lift off across until the climb is let go: on to the corner from there.
        var points = new Vector3[] { new(0, 0, 0), new(0, 30f, 0), new(0, 32f, 60) };
        var sim = new Sim { At = points[0], Mounted = true, Flying = true, Speed = 20f, LiftDrift = new Vector3(0, 0, 1.2f) };
        var plan = new TripPlan([new TripLeg(LegKind.Fly, points)], false, "", null);
        var trip = Started(sim, Request(points[^1], mayFly: true, mounted: true) with { From = sim.At, Flying = true }, plan);

        sim.Run(trip, 8, _ => sim.At.Z > 30f);
        Assert.True(sim.At.Z > 30f, $"Did not fly on, stopped at {sim.At}.");
        var firstLift = sim.Orders.FindIndex(o => o.Lift);
        Assert.True(firstLift >= 0, "Did not climb straight.");
        Assert.All(sim.Orders.Skip(firstLift), o => Assert.True(o.Move));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // under water it still stands for the frame, as before
    public void ANewWayTakenOverInFlightIsFlownWithoutAStandingFrame(bool underWater)
    {
        var from = new Vector3(0, 30, 0);
        var sim = new Sim { At = from, Mounted = true, Flying = !underWater, Diving = underWater, Speed = 20f };
        TripPlan To(Vector3 at, Vector3 goal) => new([new TripLeg(LegKind.Fly, [at, goal], underWater ? AirMode.Dive : AirMode.Fly)], false, "", null);
        var goal = new Vector3(0, 30, 200);
        var trip = Started(sim, Request(goal, mayFly: true, mounted: true) with { From = from, Flying = !underWater, Diving = underWater }, To(from, goal));
        sim.Run(trip, 2);
        Assert.Equal(TripPhase.Cruise, trip.Phase);

        goal = new Vector3(20, 32, 200);
        Assert.True(trip.Retarget(goal, 1.5f));
        sim.Run(trip, 0.3);
        var before = sim.Orders.Count;
        trip.Planned(To(sim.At, goal), sim.T);
        sim.Run(trip, 1);

        Assert.Equal(TripPhase.Cruise, trip.Phase);
        Assert.Equal(underWater ? 1 : 0, sim.Orders.Skip(before).Count(o => !o.Move));
        // The turn itself keeps its pace: no jerk onto the new heading.
        var turned = sim.Orders.Skip(before).Where(o => o.Move).Select(o => o.Heading).ToList();
        for (var i = 1; i < turned.Count; i++)
            Assert.InRange(MathF.Abs(Heading.Wrap(turned[i] - turned[i - 1])), 0, 160 * MathF.PI / 180 * (float)Frame);
    }

    /// <summary>A mount already flying along +Z meets a corner with <paramref name="turn"/> degrees to turn, then more way on.</summary>
    private static (Sim Sim, Trip Trip, Vector3 Corner, Vector3 End) AtACorner(float turn, float pitch, float next, bool drifts)
    {
        static Vector3 Way(float heading, float pitch) => new Vector3(MathF.Sin(heading) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(heading) * MathF.Cos(pitch));
        const float deg = MathF.PI / 180;
        var from = new Vector3(0, 100, 0);
        var corner = from + 40 * Vector3.UnitZ;
        var second = corner + next * Way(turn * deg, pitch * deg);
        var end = second + 60 * Way(turn * deg, 0);
        var sim = new Sim { At = from, Mounted = true, Flying = true, Speed = 20f, Drifts = drifts };
        var trip = Started(sim, Request(end, mayFly: true, mounted: true) with { From = from, Flying = true },
            new TripPlan([new TripLeg(LegKind.Fly, [from, corner, second, end])], false, "", null));
        return (sim, trip, corner, end);
    }

    [Theory]
    [InlineData(30f, 0f)]
    [InlineData(60f, 40f)] // climbing on from it
    [InlineData(90f, 0f)]
    [InlineData(90f, -50f)]
    [InlineData(0f, 60f)]
    [InlineData(150f, 0f)]
    public void ACornerInTheAirIsFlownWithoutStanding(float turn, float pitch)
    {
        // The mount goes along the way it is told at once while its body comes round behind.
        var (sim, trip, corner, _) = AtACorner(turn, pitch, 20, drifts: false);
        var nearest = float.MaxValue;
        sim.Run(trip, 10, _ => { nearest = MathF.Min(nearest, Vector3.Distance(sim.At, corner)); return false; });
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.All(sim.Orders.SkipWhile(o => !o.Move), o => Assert.True(o.Move || o == TripOrder.Still(), "Stood in the air."));
        Assert.InRange(sim.Orders.Count(o => !o.Move), 0, 2);
        Assert.InRange(nearest, 0, 0.7f);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyACornerWithoutRoomToSwingWideIsStoodAt(bool marked)
    {
        Vector3[] points = [new(0, 100, 0), new(0, 100, 40), new(40, 100, 40), new(40, 100, 100)];
        var sim = new Sim { At = points[0], Mounted = true, Flying = true, Speed = 20f };
        var trip = Started(sim, Request(points[^1], mayFly: true, mounted: true) with { From = points[0], Flying = true },
            new TripPlan([new TripLeg(LegKind.Fly, points) { Stands = marked ? new HashSet<int> { 1 } : TripLeg.NoPins }], false, "", null));
        var stood = new List<Vector3>();
        sim.Run(trip, 12, _ => { if (sim.Orders.Count > 3 && !sim.Orders[^1].Move && !trip.Over) stood.Add(sim.At); return false; });
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(marked, stood.Count > 0);
        Assert.All(stood, at => Assert.InRange(Vector3.Distance(at, points[1]), 0, 1.5f));
        Assert.InRange(stood.Count * Frame, 0, 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACornerMarkedCloseIsFlownRightUpTo(bool marked)
    {
        Vector3[] points = [new(0, 100, 0), new(0, 100, 40.2f), new(60, 100, 40.2f)];
        var sim = new Sim { At = points[0], Mounted = true, Flying = true, Speed = 20f };
        var trip = Started(sim, Request(points[^1], mayFly: true, mounted: true) with { From = points[0], Flying = true },
            new TripPlan([new TripLeg(LegKind.Fly, points) { Close = marked ? new Dictionary<int, float> { [1] = 0.2f } : TripLeg.NoneClose }], false, "", null));
        var (last, nearest) = (sim.At, float.MaxValue);
        sim.Run(trip, 10, _ =>
        {
            var way = sim.At - last;
            var along = way.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector3.Dot(points[1] - last, way) / way.LengthSquared(), 0, 1);
            (nearest, last) = (MathF.Min(nearest, Vector3.Distance(last + along * way, points[1])), sim.At);
            return false;
        });
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(marked, nearest <= 0.2f);
    }

    [Fact]
    public void StraightDownAndBackAMountCarriedAlongItsNoseDoesntGoRoundTheSpot()
    {
        Vector3[] points = [new(-14, 110, 40), new(0, 110, 0), new(0, 105, 0), new(0, 104.5f, 2.8f)];
        var sim = new Sim { At = points[0], Mounted = true, Flying = true, Speed = 20f, Drifts = true };
        var trip = Started(sim, Request(points[^1], mayFly: true, mounted: true) with { From = points[0], Flying = true },
            new TripPlan([new TripLeg(LegKind.Fly, points) { Stands = new HashSet<int> { 2 } }], false, "", null));
        sim.Run(trip, 12);
        Assert.Equal(TripPhase.Done, trip.Phase);
        // Told to go on at speed before it faced the way, it went round the spot once and took a second more.
        Assert.InRange(sim.T, 0, 5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // every corner flown right up to
    public void AMountCarriedAlongItsNoseNeverCirclesACorner(bool marked)
    {
        // The next corner can lie inside the circle the mount turns in: beside where it sets off, after a sharp turn, or at the way's end.
        const float deg = MathF.PI / 180;
        var from = new Vector3(0, 100, 0);
        var wrong = new List<string>();
        void Fly(string what, float facing, bool land, params Vector3[] points)
        {
            var sim = new Sim { At = from, Mounted = true, Flying = true, Speed = 20f, Facing = facing * deg, Drifts = true, GroundAt = _ => points[^1].Y - TripPlanner.Hover };
            var trip = Started(sim, Request(points[^1], mayFly: true, mounted: true) with { From = from, Flying = true },
                new TripPlan([new TripLeg(LegKind.Fly, points, Land: land)
                {
                    Close = marked ? Enumerable.Range(1, points.Length - 2).ToDictionary(c => c, _ => 0.2f) : TripLeg.NoneClose,
                }], false, "", null));
            var length = 0f;
            for (var i = 1; i < points.Length; i++) length += Vector3.Distance(points[i - 1], points[i]);
            sim.Run(trip, 30);
            if (trip.Phase != TripPhase.Done || sim.T > length / 20 + 6) wrong.Add($"{what}: {trip.Phase} after {sim.T:F1} s, {length:F0} yalms");
        }
        for (var turn = 0; turn < 360; turn += 30)
            foreach (var away in new[] { 1.5f, 2.5f, 3.5f, 5f, 8f })
            {
                var near = from + away * Vector3.UnitZ;
                Fly($"facing {turn}, first corner {away} off", turn, false, from, near, near + 60 * Vector3.UnitX);
                Fly($"facing {turn}, up and on, {away} off", turn, false, from, near + 1.9f * Vector3.UnitY, near + 2.1f * Vector3.UnitY, near + 60 * Vector3.UnitX);
                if (turn > 180) continue;
                var corner = from + 40 * Vector3.UnitZ;
                var next = corner + away * Heading.Direction(turn * deg);
                Fly($"turn {turn}, next corner {away} on", 0, false, from, corner, next, next + 60 * Vector3.UnitX);
                Fly($"turn {turn}, landing {away} on", 0, true, from, corner, next);
            }
        Assert.True(wrong.Count == 0, $"{wrong.Count} went wrong:{Environment.NewLine}{string.Join(Environment.NewLine, wrong)}");
    }

    [Fact]
    public void AFlightCornerTurnedHoveringSetsOffOnceWithoutJolting()
    {
        // Living Memory, a flight's descent and turn west near a node (from a tester's log, 15:24): at one bound for holding and
        // setting off, the mount was held, sent on, held again a few frames apart at this corner.
        var points = new Vector3[]
        {
            new(776.9f, 45.6f, -226.0f), new(777.0f, 45.7f, -227.9f), new(777.0f, 45.6f, -234.0f), new(775.1f, 42.2f, -238.0f),
            new(757.2f, 34.6f, -244.7f), new(748.2f, 31.6f, -248.0f),
        };
        var sim = new Sim { At = points[0], Mounted = true, Flying = true, Speed = 20f, Facing = MathF.PI };
        var plan = new TripPlan([new TripLeg(LegKind.Fly, points) { Stands = new HashSet<int> { 1, 2, 3, 4 } }], false, "", null);
        var trip = Started(sim, Request(points[^1], mayFly: true, mounted: true) with { From = sim.At, Flying = true }, plan);

        sim.Run(trip, 6, t => t.Phase is TripPhase.Land or TripPhase.Done);
        Assert.True(trip.Phase is TripPhase.Land or TripPhase.Done, $"Did not get through the corner, stopped at {sim.At}.");
        // Between two holds the mount flies on for more than a jolt: a few frames' push between holds is the jerk seen in game.
        var cruise = sim.Orders.SkipWhile(o => !o.Move).ToList();
        var lastGo = cruise.FindLastIndex(o => o.Move);
        var runs = new List<(bool Move, int Frames)>();
        foreach (var o in cruise.Take(lastGo + 1))
            if (runs.Count > 0 && runs[^1].Move == o.Move) runs[^1] = (o.Move, runs[^1].Frames + 1);
            else runs.Add((o.Move, 1));
        for (var i = 1; i < runs.Count - 1; i++)
            if (runs[i].Move) Assert.True(runs[i].Frames >= 5, $"Flew on {runs[i].Frames} frames between two holds at the corner.");
    }

    [Theory]
    [InlineData(0.75f, 7f, 0f, -90f)]
    [InlineData(1f, 14f, 1f, 180f)]
    [InlineData(0.75f, -7f, 0f, -90f)]
    public void SteepFlightApproachesAnOffsetCornerWithoutCircling(float x, float rise, float z, float facingDegrees)
    {
        var sim = new Sim { At = new(0, 2, 0), Mounted = true, Flying = true, Speed = 15f, Facing = facingDegrees * MathF.PI / 180 };
        var corner = sim.At + new Vector3(x, rise, z);
        var goal = corner + Vector3.UnitX * 80;
        var plan = new TripPlan([new TripLeg(LegKind.Fly, [Vector3.Zero, corner, goal])], false, "", null);
        var trip = Started(sim, Request(goal, mayFly: true, mounted: true) with { From = sim.At, Flying = true }, plan);

        bool AtCornerHeight() => MathF.Sign(rise) * (corner.Y - sim.At.Y) <= 0.6f;
        sim.Run(trip, 4, _ => AtCornerHeight());
        Assert.True(AtCornerHeight(), $"Did not reach the steep corner, stopped at {sim.At}.");
        var target = new Vector2(x, z);
        Assert.InRange(Vector2.Distance(new(sim.At.X, sim.At.Z), target), 0f, 0.6f);
        var offset = target.Length();
        Assert.True(sim.HorizontalTravel <= offset + 0.6f, $"Flew {sim.HorizontalTravel:F1} yalms sideways for a {offset:F1}-yalm offset.");
    }

    /// <summary>In flight along a straight way for <paramref name="seconds"/>, then a new way to another goal (from the old one and where the mount is) is taken over: the frames after that.</summary>
    private static List<TripOrder> NewWayInFlight(Vector3 goal, Func<Vector3, Vector3, Vector3> next, double seconds)
    {
        var from = new Vector3(0, 200, 0);
        var sim = new Sim { At = from, Mounted = true, Flying = true, Speed = 20f, Facing = MathF.PI };
        static TripPlan To(Vector3 at, Vector3 goal) => new([new TripLeg(LegKind.Fly, [at, goal], AirMode.Fly)], false, "", null);
        var trip = Started(sim, Request(from + goal, mayFly: true, mounted: true) with { From = from, Flying = true }, To(from, from + goal));
        sim.Run(trip, seconds);
        var to = next(from + goal, sim.At);
        Assert.True(trip.Retarget(to, 1.5f));
        sim.Run(trip, 0.1);
        Assert.True(sim.Orders[^1].Move);
        var before = sim.Orders.Count;
        trip.Planned(To(sim.At, to), sim.T);
        sim.Run(trip, 1.5);
        return sim.Orders.Skip(before).ToList();
    }

    [Theory]
    [InlineData(35f)]
    [InlineData(50f)]
    [InlineData(-30f)]
    [InlineData(-45f)]
    public void ANewWayOnTheSameSlopeIsFlownOnWithoutAHover(float degrees)
    {
        // The goal a little aside of where it was: the mount climbs or dives on as it did.
        var pitch = degrees * MathF.PI / 180;
        var orders = NewWayInFlight(200 * new Vector3(0, MathF.Sin(pitch), MathF.Cos(pitch)), (g, _) => g + 3 * Vector3.UnitX, seconds: 4);
        Assert.All(orders, o => Assert.True(o.Move));
        Assert.All(orders, o => Assert.InRange(o.Pitch, pitch - 0.1f, pitch + 0.1f));
    }

    [Theory]
    [InlineData(45f, 0f)]
    [InlineData(-45f, 0f)]
    [InlineData(-45f, 20f)]
    public void ANewWayThatLevelsOutIsFlownOnWithoutAHover(float was, float then)
    {
        static Vector3 Way(float degrees) => 200 * new Vector3(0, MathF.Sin(degrees * MathF.PI / 180), MathF.Cos(degrees * MathF.PI / 180));
        var orders = NewWayInFlight(Way(was), (_, at) => at + Way(then), seconds: 4);
        Assert.All(orders, o => Assert.True(o.Move));
        Assert.InRange(orders[^1].Pitch, (then - 5) * MathF.PI / 180, (then + 5) * MathF.PI / 180);
    }

    [Fact]
    public void ANewWayTakenOverInAStraightClimbIsFlownStraightAway()
    {
        // The mount climbs as it stood, facing away from the way on.
        var orders = NewWayInFlight(60 * Vector3.UnitY, (_, _) => new Vector3(0, 230, 100), seconds: 2);
        Assert.All(orders, o => Assert.True(o.Move));
        Assert.InRange(MathF.Abs(orders[0].Heading), 0, 5 * MathF.PI / 180);
    }

    [Fact]
    public void ANewWayTakenOverInFlightThatLeadsBackIsFlownAtOnce()
    {
        var orders = NewWayInFlight(200 * Vector3.UnitZ, (_, _) => new Vector3(0, 200, -100), seconds: 2);
        Assert.All(orders, o => Assert.True(o.Move));
    }

    [Theory]
    [InlineData(0, 200)] // where it was flying before
    [InlineData(200, 0)]
    [InlineData(0, -200)]
    public void AMountStandingToTurnFliesANewWayAtOnce(float x, float z)
    {
        // Stood at a corner without room to swing wide, it gets a new way: it stands no longer.
        var from = new Vector3(0, 200, 0);
        TripPlan Go(params Vector3[] points) => new([new TripLeg(LegKind.Fly, points, AirMode.Fly) { Stands = new HashSet<int> { 1 } }], false, "", null);
        var sim = new Sim { At = from, Mounted = true, Flying = true, Speed = 20f };
        var goal = from + new Vector3(3, 0, -60);
        var trip = Started(sim, Request(goal, mayFly: true, mounted: true) with { From = from, Flying = true }, Go(from, from + 40 * Vector3.UnitZ, goal));
        sim.Run(trip, 6, _ => sim.Orders.Count > 5 && !sim.Orders[^1].Move);
        sim.Run(trip, 0.3);
        Assert.False(sim.Orders[^1].Move);
        var next = sim.At + new Vector3(x, 0, z);
        Assert.True(trip.Retarget(next, 1.5f));
        trip.Planned(Go(sim.At, next), sim.T);

        var before = sim.Orders.Count;
        sim.Run(trip, 2);
        Assert.All(sim.Orders.Skip(before), o => Assert.True(o.Move));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMountThatStoodInFlightSetsOffFromWhereItFaces(bool talk)
    {
        // It faces the way on. An order from before it stood (or that of standing itself, heading 0) says nothing about it any more.
        var from = new Vector3(0, 200, 0);
        static TripPlan To(Vector3 at, Vector3 goal) => new([new TripLeg(LegKind.Fly, [at, goal], AirMode.Fly)], false, "", null);
        var sim = new Sim { At = from, Mounted = true, Flying = true, Speed = 20f, Facing = MathF.PI };
        // Talked to on its way, or while a new way from there is worked out; it was turned round meanwhile.
        var goal = from + 200 * Vector3.UnitZ;
        var trip = Started(sim, Request(goal, mayFly: true, mounted: true) with { From = from, Flying = true }, To(from, goal));
        var next = from - 300 * Vector3.UnitZ;
        sim.Run(trip, 2);
        Assert.True(trip.Retarget(next, 1.5f));
        Assert.True(sim.Orders[^1].Move);
        sim.Facing = MathF.PI;
        if (talk) trip.Wait(sim.Sense(), talking: true);
        else
        {
            trip.WaitForNewStart(sim.T);
            Assert.False(sim.Step(trip).Move);
        }
        trip.Planned(To(sim.At, next), sim.T);
        Assert.True(sim.Step(trip).Move);
    }

    [Fact]
    public void AnAirborneDepartureCanReachANearCornerBehindTheMount()
    {
        var sim = new Sim { Mounted = true, Flying = true, Speed = 15f };
        var goal = new Vector3(0, 0, -80);
        var plan = new TripPlan([new TripLeg(LegKind.Fly, [Vector3.Zero, new(0, 0, -2), goal])], false, "", null);
        var trip = Started(sim, Request(goal, mayFly: true, mounted: true) with { Flying = true }, plan);

        var furthestForward = 0f;
        sim.Run(trip, 4, _ =>
        {
            furthestForward = MathF.Max(furthestForward, sim.At.Z);
            return sim.At.Z < -20;
        });
        Assert.True(furthestForward <= 0.6f, $"Flew {furthestForward:F1} yalms away from the first corner.");
        Assert.True(sim.At.Z < -20, $"Did not join the route behind the mount, stopped at {sim.At}.");
    }

    [Fact]
    public void AnObstructionAfterTurningOntoTheFlightStillTriggersRecovery()
    {
        var sim = new Sim { Mounted = true, Flying = true, Speed = 15f, Facing = MathF.PI, WallAtZ = 0 };
        var goal = new Vector3(0, 0, 80);
        var plan = new TripPlan([new TripLeg(LegKind.Fly, [Vector3.Zero, goal])], false, "", null);
        var trip = Started(sim, Request(goal, mayFly: true, mounted: true) with { Flying = true }, plan);

        sim.Run(trip, 8, _ => sim.Orders[^1].Replan);
        Assert.Contains(sim.Orders, order => order.Replan);
    }

    [Fact]
    public void AFlightMountsTakesOffCruisesAndLands()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        var phases = new List<TripPhase>();
        for (var i = 0; i < 30 * 60 && !trip.Over; i++)
        {
            sim.Step(trip);
            if (phases.Count == 0 || phases[^1] != trip.Phase) phases.Add(trip.Phase);
        }
        Assert.Equal(new[] { TripPhase.Mount, TripPhase.TakeOff, TripPhase.Cruise, TripPhase.Land, TripPhase.Done }, phases);
        Assert.False(sim.Flying);
        Assert.True(Vector2.Distance(new Vector2(sim.At.X, sim.At.Z), new Vector2(0, 200)) < 2.5f, $"landed at {sim.At}");
    }

    [Fact]
    public void UnknownFootingDuringAnOwnedHopWaitsForFlightWithinTheAttempt()
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true), Flight(false));
        var start = sim.Sense() with { ManualTakeOff = false };
        Assert.Equal(TripPress.Jump, trip.Tick(start).Press);
        Assert.Equal(TripPress.Jump, trip.Tick(start with { Time = 0.1, MoveState = 3 }).Press);
        foreach (var time in new[] { 0.2, 0.25, 1.3 })
        {
            Assert.Equal(TripPress.None, trip.Tick(start with { Time = time, MoveState = 6 }).Press);
            Assert.Equal(TripPhase.TakeOff, trip.Phase);
        }
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 1.35, MoveState = 6, Flying = true }).Press);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
    }

    [Fact]
    public void PersistentlyUnknownFootingAfterAJumpEndsAtTheAttemptDeadline()
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true), Flight(false));
        var start = sim.Sense();
        Assert.Equal(TripPress.Jump, trip.Tick(start).Press);
        var unknown = start with { MoveState = 255 };
        Assert.Equal(TripPress.None, trip.Tick(unknown with { Time = 2.9 }).Press);
        Assert.Equal(TripPhase.TakeOff, trip.Phase);
        Assert.Equal(TripPress.None, trip.Tick(unknown with { Time = 3 }).Press);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.True(trip.FailureRetryable);
    }

    [Fact]
    public void TakeOffFailsImmediatelyWithUnknownFooting()
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true), Flight(false));
        var unknown = sim.Sense() with { MoveState = 6 };
        Assert.Equal(TripPress.None, trip.Tick(unknown).Press);
        Assert.False(trip.TakeOffRefused);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.True(trip.FailureRetryable);
        Assert.Contains("ground", trip.Failure);
        Assert.Equal(TripPress.None, trip.Tick(unknown with { Time = 1 }).Press);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(0, true)]
    public void WaitingToStartTheFirstTakeOffAttemptIsBounded(byte moveState, bool busy)
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true), Flight(false));
        var waiting = sim.Sense() with { MoveState = moveState, Busy = busy };
        Assert.Equal(TripPress.None, trip.Tick(waiting).Press);
        Assert.Equal(TripPress.None, trip.Tick(waiting with { Time = 5.9 }).Press);
        Assert.Equal(TripPhase.TakeOff, trip.Phase);
        Assert.Equal(TripPress.None, trip.Tick(waiting with { Time = 6 }).Press);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.True(trip.FailureRetryable);
    }

    [Fact]
    public void ATakeOffThatFailsTwiceEndsTheTripWithAReason()
    {
        var sim = new Sim { TakeOffWorks = false };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        sim.Run(trip, 60);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("take off", trip.Failure);
        Assert.True(trip.TakeOffRefused);
        Assert.InRange(sim.Presses.Count(p => p == TripPress.Jump), 2, 4);
    }

    [Theory]
    [InlineData(0u, false)]
    [InlineData(1u, true)]
    [InlineData(2u, null)]
    [InlineData(null, null)]
    public void TakeOffReadsTheControlValueAsAHint(uint? value, bool? manual)
        => Assert.Equal(manual, TripSense.ReadManualTakeOff(value));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void TakeOffPressesAgainDuringItsOwnHopWithAnyControlHint(bool? manual)
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true), Flight(false));
        var start = sim.Sense() with { ManualTakeOff = manual };
        Assert.Equal(TripPress.Jump, trip.Tick(start).Press);
        var crouch = start with { Time = 0.03, MoveState = 1, Jumping = true };
        Assert.Equal(TripPress.None, trip.Tick(crouch).Press);
        var rising = crouch with { Time = 0.09, MoveState = 3 };
        Assert.Equal(TripPress.None, trip.Tick(rising with { Busy = true }).Press);
        Assert.Equal(TripPress.Jump, trip.Tick(rising with { Time = 0.12 }).Press);
        Assert.Equal(TripPress.None, trip.Tick(rising with { Time = 0.15 }).Press);
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 0.2, Flying = true }).Press);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void RefusedAirborneFollowUpRetriesDuringTheSameHop(bool? manual)
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true), Flight(false));
        var start = sim.Sense() with { ManualTakeOff = manual };
        Assert.Equal(TripPress.Jump, trip.Tick(start).Press);
        var airborne = start with { MoveState = 3, Jumping = true };
        Assert.Equal(TripPress.Jump, trip.Tick(airborne with { Time = 0.1 }).Press);
        trip.TakeOffJumpRefused();
        Assert.Equal(TripPress.None, trip.Tick(airborne with { Time = 0.11 }).Press);
        Assert.Equal(TripPress.None, trip.Wait(airborne with { Time = 0.3, Busy = true }).Press);
        Assert.Equal(TripPress.Jump, trip.Tick(airborne with { Time = 0.4, MoveState = 4 }).Press);
        Assert.Equal(TripPress.None, trip.Tick(airborne with { Time = 0.6, MoveState = 4 }).Press);
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 0.65, Flying = true }).Press);
        Assert.Equal(TripPhase.Cruise, trip.Phase);
    }

    [Fact]
    public void RefusedAirbornePressesStopAfterTwoRequestsPerHop()
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true), Flight(false));
        var ground = sim.Sense() with { ManualTakeOff = true };
        foreach (var start in new[] { 0, 8 })
        {
            Assert.Equal(TripPress.Jump, trip.Tick(ground with { Time = start }).Press);
            var requests = 0;
            for (var frame = 1; frame < 80; frame++)
            {
                var airborne = ground with { Time = start + frame * 0.1, MoveState = 4, Jumping = true };
                if (trip.Tick(airborne).Press != TripPress.Jump) continue;
                requests++;
                trip.TakeOffJumpRefused();
            }
            Assert.Equal(2, requests);
        }
        Assert.Equal(TripPhase.Failed, trip.Phase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARefusedAirborneFollowUpCannotRetryAfterLanding(bool busy)
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true), Flight(false));
        var start = sim.Sense() with { ManualTakeOff = true };
        Assert.Equal(TripPress.Jump, trip.Tick(start).Press);
        var airborne = start with { MoveState = 3, Jumping = true };
        Assert.Equal(TripPress.Jump, trip.Tick(airborne with { Time = 0.1 }).Press);
        trip.TakeOffJumpRefused();
        var landing = start with { Time = 0.2, MoveState = 5, Busy = busy };
        Assert.Equal(TripPress.None, (busy ? trip.Wait(landing) : trip.Tick(landing)).Press);
        Assert.Equal(TripPress.None, trip.Tick(airborne with { Time = 0.5 }).Press);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void LandingDisarmsTheFollowUpAndEachAttemptHasOnlyOneHop(bool? manual)
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true), Flight(false));
        var start = sim.Sense() with { ManualTakeOff = manual };
        Assert.Equal(TripPress.None, trip.Tick(start with { MoveState = 3, Jumping = true }).Press);
        foreach (var time in new[] { 0.5, 3.5 })
        {
            Assert.Equal(TripPress.Jump, trip.Tick(start with { Time = time }).Press);
            Assert.Equal(TripPress.None, trip.Tick(start with { Time = time + 0.1, MoveState = 3, Busy = true }).Press);
            Assert.Equal(TripPress.None, trip.Tick(start with { Time = time + 0.7, MoveState = 5, Jumping = true }).Press);
            Assert.Equal(TripPress.None, trip.Tick(start with { Time = time + 0.8 }).Press);
            Assert.Equal(TripPress.None, trip.Tick(start with { Time = time + 1, MoveState = 3, Jumping = true }).Press);
            Assert.Equal(TripPress.None, trip.Tick(start with { Time = time + 1.3 }).Press);
        }
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 6.5 }).Press);
        Assert.Contains("take off", trip.Failure);
    }

    [Fact]
    public void AnAutoHintWithNoFlightAllowsOneAirbornePressAndTheDelayedGroundFallback()
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true), Flight(false));
        var start = sim.Sense() with { ManualTakeOff = false };
        Assert.Equal(TripPress.None, trip.Tick(start with { MoveState = 3 }).Press);
        Assert.Equal(TripPress.Jump, trip.Tick(start with { Time = 0.1 }).Press);
        Assert.Equal(TripPress.Jump, trip.Tick(start with { Time = 0.2, MoveState = 3 }).Press);
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 1.4, MoveState = 4 }).Press);
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 1.5, MoveState = 5 }).Press);
        Assert.Equal(TripPress.Jump, trip.Tick(start with { Time = 1.6 }).Press);
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 1.7 }).Press);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void TheDelayedGroundPressStartsTheLastBudgetedHop(bool? hintAtRise)
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true), Flight(false));
        var start = sim.Sense() with { ManualTakeOff = false };
        Assert.Equal(TripPress.Jump, trip.Tick(start).Press);
        trip.TakeOffJumpRefused();
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 0.1, MoveState = 3, Jumping = true }).Press);
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 1.1 }).Press);
        Assert.Equal(TripPress.Jump, trip.Tick(start with { Time = 1.21 }).Press);
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 1.3 }).Press);
        var rise = start with { ManualTakeOff = hintAtRise, MoveState = 3, Jumping = true };
        Assert.Equal(TripPress.Jump, trip.Tick(rise with { Time = 1.4 }).Press);
        Assert.Equal(TripPress.None, trip.Tick(rise with { Time = 1.6 }).Press);
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 2.5 }).Press);
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 4.3 }).Press);
        Assert.Equal(TripPhase.Failed, trip.Phase);
    }

    [Fact]
    public void ARefusedTakeOffJumpCannotArmAFollowUpOnAnotherHop()
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true), Flight(false));
        var start = sim.Sense() with { ManualTakeOff = true };
        Assert.Equal(TripPress.Jump, trip.Tick(start).Press);
        trip.TakeOffJumpRefused();
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 0.2, MoveState = 3, Jumping = true }).Press);
        Assert.Equal(TripPress.Jump, trip.Tick(start with { Time = 3 }).Press);
        trip.Stop("Cancelled");
        Assert.Equal(TripPress.None, trip.Tick(start with { Time = 3.2, MoveState = 3, Jumping = true }).Press);
    }

    /// <summary>As the planner makes them: level at cruise height to over the landing spot, then straight down to just above it.</summary>
    private static TripPlan LevelThenDown(Vector3 landing)
        => new(new[]
        {
            new TripLeg(LegKind.Fly, new[] { new Vector3(0, 20, 0), new Vector3(landing.X, 20, landing.Z), landing + new Vector3(0, TripPlanner.Hover, 0) }, AirMode.Fly, Land: true),
            new TripLeg(LegKind.Walk, new[] { landing, landing + new Vector3(1.5f, 0, 0) }),
        }, false, "", null);

    [Fact]
    public void AFlightComingInFastComesDownOnItsSpotNotPastIt()
    {
        var landing = new Vector3(0, 0, 120);
        var sim = new Sim { Mounted = true, Flying = true, At = new Vector3(0, 20, 0), Speed = 15f };
        var r = new TripRequest(sim.At, landing + new Vector3(1.5f, 0, 0), 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var trip = Started(sim, r, LevelThenDown(landing));
        sim.Run(trip, 60, t => t.Phase == TripPhase.Walk);

        Assert.True(trip.Phase == TripPhase.Walk, $"{trip.Phase} {trip.Failure} at {sim.At}");
        var across = Vector2.Distance(new Vector2(sim.At.X, sim.At.Z), new Vector2(landing.X, landing.Z));
        Assert.True(across <= 1.5f, $"came down at {sim.At}, {across:0.0} yalms from its spot");
    }

    [Fact]
    public void PutDownAwayFromItsSpotOnARoofTheTripWorksTheWayOutAgainFromThere()
    {
        var landing = new Vector3(0, 0, 120);
        // The mount drifts on as it comes down, onto a roof 2 yalms up beyond the spot.
        var sim = new Sim
        {
            Mounted = true, Flying = true, At = new Vector3(0, 20, 0), Speed = 15f,
            LandDrift = new Vector3(0, 0, 3), GroundAt = p => p.Z > 121.5f ? 2f : 0f,
        };
        var r = new TripRequest(sim.At, landing + new Vector3(1.5f, 0, 0), 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var trip = Started(sim, r, LevelThenDown(landing));
        var replan = false;
        var phases = new List<TripPhase>();
        sim.Run(trip, 60, t =>
        {
            if (phases.Count == 0 || phases[^1] != t.Phase) phases.Add(t.Phase);
            return (replan = sim.Orders.Count > 0 && sim.Orders[^1].Replan) || t.Phase == TripPhase.Done;
        });

        // Straight from the landing, not after walking into the roof's edge and getting stuck.
        Assert.True(replan, $"phases {string.Join(", ", phases)} at {sim.At}");
        Assert.Equal(new[] { TripPhase.Cruise, TripPhase.Land, TripPhase.Replanning }, phases);
    }

    [Fact]
    public void ATripIsLandingOnlyWhileAFlightThatLandsIsAheadOrItWorksTheWayOutAfterComingDownElsewhere()
    {
        // Working out a walk, or walking: not landing.
        var walker = new Trip(Request(new Vector3(0, 0, 30)), seed: 3, openAhead: null);
        walker.Begin(0);
        Assert.False(walker.Landing);
        walker.Planned(Walk(Vector3.Zero, new Vector3(0, 0, 30)), 0);
        Assert.False(walker.Landing);

        // Mounting for a flight that lands, flying it, coming down: landing; walking the rest after it: not.
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        Assert.True(trip.Landing);
        sim.Run(trip, 20, t => t.Phase == TripPhase.Cruise);
        Assert.True(trip.Landing);

        var landing = new Vector3(0, 0, 120);
        var down = new Sim { Mounted = true, Flying = true, At = new Vector3(0, 20, 0), Speed = 15f };
        var r = new TripRequest(down.At, landing + new Vector3(1.5f, 0, 0), 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var then = Started(down, r, LevelThenDown(landing));
        down.Run(then, 60, t => t.Phase == TripPhase.Walk);
        Assert.False(then.Landing);

        // Came down on a roof beside the spot: working the way out from there is still the landing's.
        var drifted = new Sim { Mounted = true, Flying = true, At = new Vector3(0, 20, 0), Speed = 15f, LandDrift = new Vector3(0, 0, 3), GroundAt = p => p.Z > 121.5f ? 2f : 0f };
        var away = Started(drifted, r, LevelThenDown(landing));
        drifted.Run(away, 60, t => t.Phase == TripPhase.Replanning);
        Assert.True(away.Landing);
    }

    [Fact]
    public void ComingDownAwayFromItsSpotAThirdTimeEndsTheTripWithAReason()
    {
        var landing = new Vector3(0, 0, 120);
        var sim = new Sim { Mounted = true, Flying = true, At = new Vector3(0, 20, 0), Speed = 15f, LandDrift = new Vector3(0, 0, 3), GroundAt = p => p.Z > 121.5f ? 2f : 0f };
        var r = new TripRequest(sim.At, landing + new Vector3(1.5f, 0, 0), 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var trip = Started(sim, r, LevelThenDown(landing));
        for (var round = 1; round <= 3; round++)
        {
            sim.Run(trip, 60, t => t.Phase is TripPhase.Replanning or TripPhase.Failed);
            if (round < 3)
            {
                Assert.Equal(TripPhase.Replanning, trip.Phase);
                // The new way flies off the roof and down to the spot again; the mount drifts onto the roof again.
                sim.Flying = true;
                sim.At = new Vector3(0, 20, 0);
                trip.Planned(LevelThenDown(landing), sim.T);
            }
        }
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("Came down away from the landing spot", trip.Failure);
        Assert.Contains("3 times", trip.Failure);
    }

    [Fact]
    public void GettingBackOverTheSpotIsBoundedThenTheMountIsBroughtDownWhereItIs()
    {
        // Something keeps the character 1.5 yalms short of its spot (a wall in the air at z 118.5): after 6 seconds of
        // trying to get over it, Dismount where it is.
        var landing = new Vector3(0, 0, 120);
        var sim = new Sim { Mounted = true, Flying = true, At = new Vector3(0, 1.5f, 118.2f), Speed = 15f, WallAtZ = 118.5f };
        var r = new TripRequest(sim.At, landing, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var leg = new TripLeg(LegKind.Fly, new[] { sim.At, landing + new Vector3(0, TripPlanner.Hover, 0) }, AirMode.Fly, Land: true);
        var trip = Started(sim, r, new TripPlan(new[] { leg }, false, "", null));
        sim.Run(trip, 1, t => t.Phase == TripPhase.Land);
        Assert.Equal(TripPhase.Land, trip.Phase);
        var entered = sim.T;
        sim.Run(trip, 10, _ => sim.Presses.Contains(TripPress.Dismount));
        Assert.Contains(TripPress.Dismount, sim.Presses);
        Assert.InRange(sim.T - entered, 5.5, 6.5);
    }

    [Fact]
    public void ALandingOnTheGoalItselfIsNeverBroughtDownBesideItsSpot()
    {
        // A vista on a plank (LandOnGoal): kept 1.5 yalms short of the spot, the mount is not brought down where it is (beside a
        // plank that is the ground far below); the trip ends with a reason after the same 6 seconds.
        var landing = new Vector3(0, 0, 120);
        var sim = new Sim { Mounted = true, Flying = true, At = new Vector3(0, 1.5f, 118.2f), Speed = 15f, WallAtZ = 118.5f };
        var r = new TripRequest(sim.At, landing, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false) { LandOnGoal = true };
        var leg = new TripLeg(LegKind.Fly, new[] { sim.At, landing + new Vector3(0, TripPlanner.Hover, 0) }, AirMode.Fly, Land: true);
        var trip = Started(sim, r, new TripPlan(new[] { leg }, false, "", null));
        sim.Run(trip, 10, t => t.Over);
        Assert.DoesNotContain(TripPress.Dismount, sim.Presses);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("0, 0, 120", trip.Failure);
    }

    [Fact]
    public void ALandingOnTheGoalItselfIsBroughtDownOnlyRightOverItsSpot()
    {
        var spot = new Vector3(0, 0, 50);
        var sim = new Sim { Mounted = true, Flying = true, At = spot + new Vector3(0.9f, TripPlanner.Hover, 0), Speed = 6f };
        var r = new TripRequest(sim.At, spot, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false) { LandOnGoal = true };
        var leg = new TripLeg(LegKind.Fly, new[] { sim.At, spot + new Vector3(0, TripPlanner.Hover, 0) }, AirMode.Fly, Land: true);
        var trip = Started(sim, r, new TripPlan(new[] { leg }, false, "", null));
        Vector3? pressedAt = null;
        for (var end = sim.T + 10; sim.T < end && pressedAt == null && !trip.Over; )
        {
            sim.Step(trip);
            if (sim.Presses.Contains(TripPress.Dismount)) pressedAt = sim.At;
        }
        var at = Assert.IsType<Vector3>(pressedAt);
        Assert.True(Vector2.Distance(new(at.X, at.Z), new(spot.X, spot.Z)) <= 0.41f, $"brought down at {at}, too far from {spot}");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8)]
    public void AMountComingInOverABrinkIsBroughtDownOnTheGroundNotShortOfIt(int seed)
    {
        // The spot lies half a yalm in from the edge the flight comes in over; the ground below the edge is far down.
        var spot = new Vector3(0, 0, 100);
        const float edge = 99.5f;
        var sim = new Sim { Mounted = true, Flying = true, Speed = 20, At = new Vector3(0, 20, 0), GroundAt = at => at.Z < edge ? -60 : 0 };
        var r = new TripRequest(sim.At, spot, 1, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var trip = new Trip(r, seed, null, groundTo: (_, to) => to.Z >= edge);
        trip.Planned(new TripPlan([new TripLeg(LegKind.Fly, [sim.At, new Vector3(0, 12, 60), spot + Vector3.UnitY * TripPlanner.Hover], AirMode.Fly, Land: true)], false, "", null), 0);
        sim.Run(trip, 40, t => t.Phase == TripPhase.Land);
        var over = sim.T;
        sim.Run(trip, 40);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(0, sim.At.Y);
        // Getting over the ground takes a moment, no search for the exact spot.
        Assert.InRange(sim.T - over, 0, 4);
    }

    [Fact]
    public void ALandingOnTheGoalItselfThatDriftedAfterTheFirstPressIsNotPressedAgain()
    {
        // Right over the spot, Dismount pressed; the game doesn't bring the mount down and it drifts 1 yalm: no second press there.
        var spot = new Vector3(0, 0, 50);
        var sim = new Sim { Mounted = true, Flying = true, At = spot + new Vector3(0, TripPlanner.Hover, 0), LandWorks = false };
        var r = new TripRequest(sim.At, spot, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false) { LandOnGoal = true };
        var leg = new TripLeg(LegKind.Fly, new[] { sim.At, spot + new Vector3(0, TripPlanner.Hover, 0) }, AirMode.Fly, Land: true);
        var trip = Started(sim, r, new TripPlan(new[] { leg }, false, "", null));
        sim.Run(trip, 2, _ => sim.Presses.Contains(TripPress.Dismount));
        Assert.Single(sim.Presses, p => p == TripPress.Dismount);
        sim.At += new Vector3(1, 0, 0);
        sim.Run(trip, 10, t => t.Over);
        Assert.Single(sim.Presses, p => p == TripPress.Dismount);
        Assert.Equal(TripPhase.Failed, trip.Phase);
    }

    [Fact]
    public void ALandingOnTheGoalItselfThatComesDownAwayEndsTheTripAtOnce()
    {
        // Down off the plank (the mount drifted): there is no way back up on foot, so the trip ends rather than working out a way.
        var landing = new Vector3(0, 0, 120);
        var sim = new Sim { Mounted = true, Flying = true, At = new Vector3(0, 20, 0), Speed = 15f, LandDrift = new Vector3(0, 0, 3), GroundAt = p => p.Z > 121.5f ? 2f : 0f };
        var r = new TripRequest(sim.At, landing + new Vector3(1.5f, 0, 0), 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false)
            { LandOnGoal = true };
        var trip = Started(sim, r, LevelThenDown(landing));
        sim.Run(trip, 60, t => t.Phase is TripPhase.Replanning or TripPhase.Failed);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("Came down away from the landing spot", trip.Failure);
    }

    /// <summary>A flight into an area (a vista's), 5 yalms to each side of the planned spot, that comes down <paramref name="drift"/> beside that spot.</summary>
    private static (Sim Sim, Trip Trip) IntoAnArea(Vector3 drift, float floor = 0)
    {
        var landing = new Vector3(0, 0, 120);
        var sim = new Sim { Mounted = true, Flying = true, At = new Vector3(0, 20, 0), Speed = 15f, LandDrift = drift, GroundAt = _ => floor };
        var r = new TripRequest(sim.At, landing + new Vector3(4, 0.9f, 0), 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false)
            { LandIn = new LandingArea(landing + new Vector3(0, 0.5f, 0), new Vector3(5, 0.5f, 5), 0, Cylinder: false) };
        var trip = Started(sim, r, LevelThenDown(landing) with { Legs = [LevelThenDown(landing).Legs[0]] });
        sim.Run(trip, 60, t => t.Phase == TripPhase.Replanning || t.Over);
        return (sim, trip);
    }

    [Theory]
    [InlineData(3f, 0f)]
    [InlineData(-4.5f, 0f)]
    [InlineData(0f, -0.25f)] // The feet read a little under the area's own bottom.
    public void DownAnywhereInsideTheAreaIsThere(float drift, float floor)
    {
        var (sim, trip) = IntoAnArea(new Vector3(0, 0, drift), floor);
        Assert.Null(trip.Failure);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(drift, sim.At.Z - 120, 0.5);
    }

    [Theory]
    [InlineData(6f, 0f)]
    [InlineData(0f, -1f)]
    public void DownOutsideTheAreaEndsTheTripRatherThanWorkingOutAWay(float drift, float floor)
    {
        var (_, trip) = IntoAnArea(new Vector3(0, 0, drift), floor);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("Came down away from the landing spot", trip.Failure);
    }

    [Fact]
    public void ALandingInTheAreaTheGameRefusesEndsTheTripInTheAir()
    {
        var spot = new Vector3(0, 0, 50);
        var sim = new Sim { Mounted = true, Flying = true, At = spot + new Vector3(0, TripPlanner.Hover, 0), LandWorks = false };
        var r = new TripRequest(sim.At, spot, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false)
            { LandIn = new LandingArea(spot, new Vector3(5, 1, 5), 0, Cylinder: true) };
        var trip = Started(sim, r, new TripPlan(new[] { new TripLeg(LegKind.Fly, new[] { sim.At, sim.At }, AirMode.Fly, Land: true) }, false, "", null));
        sim.Run(trip, 60, t => t.Phase == TripPhase.Replanning || t.Over);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.True(trip.LandingRefused);
        Assert.Equal(spot, trip.RefusedLanding);
        Assert.Equal(2, sim.Presses.Count(p => p == TripPress.Dismount));
    }

    [Fact]
    public void ALandingTheGameRefusesIsTriedOnceElsewhereThenTheTripEndsWithAReason()
    {
        // Dismount pressed twice over the spot and the mount stays up (Heritage Found's aetheryte base): the way is worked out again,
        // with no landing near that spot, not brought down on it once more.
        var sim = new Sim { LandWorks = false };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true), Flight());
        sim.Run(trip, 90, t => t.Phase == TripPhase.Replanning);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(2, sim.Presses.Count(p => p == TripPress.Dismount));
        Assert.Equal(new Vector3(0, 0, 200), trip.Variation.RefusedLanding);
        Assert.Contains("200", trip.Note);

        // The second landing is refused too: the trip ends, naming both.
        var elsewhere = new Vector3(6, 0, 200);
        trip.Planned(new TripPlan(new[] { new TripLeg(LegKind.Fly, new[] { sim.At, elsewhere + new Vector3(0, TripPlanner.Hover, 0) }, AirMode.Fly, Land: true) }, false, "", null), sim.T);
        sim.Run(trip, 60);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Equal(4, sim.Presses.Count(p => p == TripPress.Dismount));
        Assert.Contains("0, 0, 200", trip.Failure);
        Assert.Contains("6, 0, 200", trip.Failure);
        Assert.True(trip.LandingRefused);
        Assert.False(trip.NoHeadway);
    }

    /// <summary>A trip already over its landing spot, high up: the way down is all that is left.</summary>
    private static (Sim Sim, Trip Trip) OverTheSpot(Vector3 spot, float height)
    {
        var sim = new Sim { Mounted = true, Flying = true, At = spot + new Vector3(0, height, 0), LandWorks = false };
        var r = new TripRequest(sim.At, spot, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var leg = new TripLeg(LegKind.Fly, new[] { sim.At, spot + new Vector3(0, TripPlanner.Hover, 0) }, AirMode.Fly, Land: true);
        return (sim, Started(sim, r, new TripPlan(new[] { leg }, false, "", null)));
    }

    [Fact]
    public void ASlowDescentIsNoRefusal()
    {
        // Dismount brings the mount down slowly from 12 yalms up (15 s): the presses run out long before it is down.
        var spot = new Vector3(0, 0, 50);
        var (sim, trip) = OverTheSpot(spot, 12);
        sim.Run(trip, 1, t => t.Phase == TripPhase.Land);
        for (var end = sim.T + 40; sim.T < end && !trip.Over; )
        {
            sim.Step(trip);
            if (sim.Presses.Contains(TripPress.Dismount) && sim.Flying)
            {
                sim.At.Y -= 0.8f * (float)Frame;
                if (sim.At.Y <= 0) (sim.At.Y, sim.Flying) = (0, false);
            }
        }
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Null(trip.Variation.RefusedLanding);
    }

    [Fact]
    public void AMountThatComesDownLateWhileTheWayIsWorkedOutAgainWorksTheWayOutFromTheGround()
    {
        var spot = new Vector3(0, 0, 50);
        var (sim, trip) = OverTheSpot(spot, TripPlanner.Hover);
        sim.Run(trip, 30, t => t.Phase == TripPhase.Replanning);
        Assert.Equal(spot, trip.Variation.RefusedLanding);
        sim.Step(trip);
        Assert.True(sim.Orders[^1].Replan);

        // Down after all: not refused; a new request from the ground replaces the one asked in the air.
        (sim.Flying, sim.At.Y) = (false, 0);
        sim.Step(trip);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Null(trip.Variation.RefusedLanding);
        Assert.True(trip.Landing);
        Assert.Contains("Came down", trip.Note);
        sim.Step(trip);
        Assert.True(sim.Orders[^1].Replan);
        trip.Planned(Walk(sim.At, spot + new Vector3(0, 0, 0.5f)), sim.T);
        sim.Run(trip, 10);
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Fact]
    public void ASpotRefusedOnAnEarlierTripIsOnlyKeptAwayFromAndTheTripStillGetsItsOwnRePlan()
    {
        var earlier = new Vector3(-20, 0, 50);
        var spot = new Vector3(0, 0, 50);
        var sim = new Sim { Mounted = true, Flying = true, At = spot + new Vector3(0, TripPlanner.Hover, 0), LandWorks = false };
        var r = new TripRequest(sim.At, spot, 1f, MayFly: true, MayMount: true, Mounted: true, Flying: true, Diving: false);
        var trip = new Trip(r, seed: 3, openAhead: null, refusedBefore: earlier);
        Assert.Equal(earlier, trip.Variation.RefusedBefore);
        Assert.Null(trip.Variation.RefusedLanding);
        trip.Planned(new TripPlan(new[] { new TripLeg(LegKind.Fly, new[] { sim.At, sim.At }, AirMode.Fly, Land: true) }, false, "", null), sim.T);

        // Refused here too: one re-plan of its own, the earlier spot still kept away from.
        sim.Run(trip, 30, t => t.Phase is TripPhase.Replanning or TripPhase.Failed);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(spot, trip.Variation.RefusedLanding);
        Assert.Equal(earlier, trip.Variation.RefusedBefore);

        // Refused again: the failure names this trip's two spots only.
        var elsewhere = new Vector3(6, 0, 50);
        trip.Planned(new TripPlan(new[] { new TripLeg(LegKind.Fly, new[] { sim.At, elsewhere + new Vector3(0, TripPlanner.Hover, 0) }, AirMode.Fly, Land: true) }, false, "", null), sim.T);
        sim.Run(trip, 30);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("0, 0, 50", trip.Failure);
        Assert.Contains("6, 0, 50", trip.Failure);
        Assert.DoesNotContain("-20", trip.Failure);
    }

    [Fact]
    public void TwoRefusalsAtTheSamePlaceNameItOnce()
    {
        var spot = new Vector3(0, 0, 50);
        var (sim, trip) = OverTheSpot(spot, TripPlanner.Hover);
        sim.Run(trip, 30, t => t.Phase == TripPhase.Replanning);
        var again = spot + new Vector3(0.3f, 0, 0);
        trip.Planned(new TripPlan(new[] { new TripLeg(LegKind.Fly, new[] { sim.At, again + new Vector3(0, TripPlanner.Hover, 0) }, AirMode.Fly, Land: true) }, false, "", null), sim.T);
        sim.Run(trip, 30);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(trip.Failure!, "0, 0, 50"));
    }

    [Fact]
    public void ALandingRefusedOnceAndTakenElsewhereEndsTheTripThere()
    {
        var sim = new Sim { LandWorks = false };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, range: 7f), Flight());
        sim.Run(trip, 90, t => t.Phase == TripPhase.Replanning);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        sim.LandWorks = true;
        var elsewhere = new Vector3(6, 0, 200);
        trip.Planned(new TripPlan(new[] { new TripLeg(LegKind.Fly, new[] { sim.At, elsewhere + new Vector3(0, TripPlanner.Hover, 0) }, AirMode.Fly, Land: true) }, false, "", null), sim.T);
        sim.Run(trip, 60);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.False(sim.Flying);
        Assert.True(Vector3.Distance(sim.At, elsewhere) <= 1.5f, $"came down at {sim.At}");
    }

    [Fact]
    public void StuckOnceStepsAsideAndAsksForANewPathThenAClosedGateIsNamed()
    {
        var sim = new Sim { WallAtZ = 10 };
        var trip = Started(sim, Request(new Vector3(0, 0, 30)), Walk(Vector3.Zero, new Vector3(0, 0, 30)), open: (_, _) => true);
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        // It stepped aside: some frames moved well off the way straight on.
        Assert.Contains(sim.Orders, o => o.Move && MathF.Abs(Heading.Wrap(o.Heading)) > 1f);
        Assert.Contains(sim.Orders, o => o.Replan);
        trip.Planned(Walk(sim.At, new Vector3(0, 0, 30)), sim.T);
        sim.Run(trip, 20);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("gate", trip.Failure);
        Assert.Equal(StuckCause.BlockedWhereOpen, trip.GroundFailure?.Cause);
    }

    /// <summary>Stuck at a wall across the way, on ground that reaches from <paramref name="least"/> to <paramref name="most"/> across it: how far the step aside went.</summary>
    private static (Sim Sim, Trip Trip, float Least, float Most) StepAsideOn(float least, float most, int seed = 3, bool mounted = false, bool exact = false)
    {
        var sim = new Sim { WallAtZ = 10, Mounted = mounted, Speed = mounted ? 16f : 6f };
        var goal = new Vector3(0, 0, 100);
        // For naming a gate the map puts both ends of the line on the ground within a yalm first, so there it says yes up to a yalm past the edge.
        var trip = new Trip(Request(goal, mounted: mounted), seed, (_, to) => to.X >= least - 1 && to.X <= most + 1, exact,
            groundTo: (_, to) => to.X >= least && to.X <= most);
        trip.Planned(Walk(Vector3.Zero, goal), sim.T);
        sim.Run(trip, 20, t => t.Phase == TripPhase.StepAside);
        Assert.Equal(TripPhase.StepAside, trip.Phase);
        var (left, right) = (sim.At.X, sim.At.X);
        sim.Run(trip, 5, t =>
        {
            (left, right) = (MathF.Min(left, sim.At.X), MathF.Max(right, sim.At.X));
            return t.Phase == TripPhase.Replanning;
        });
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(1, trip.Asides);
        return (sim, trip, left, right);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStepAsideGoesToTheSideTheMapHasGroundOn(bool mounted)
    {
        // A cliff path: the ground ends a yalm off the way, whichever side the draw picks.
        for (var seed = 0; seed < 8; seed++)
        {
            var right = StepAsideOn(-1, 50, seed, mounted);
            Assert.True(right.Least >= -1 && right.Most > 3, $"seed {seed}: from {right.Least} to {right.Most}");
            var left = StepAsideOn(-50, 1, seed, mounted);
            Assert.True(left.Most <= 1 && left.Least < -3, $"seed {seed}: from {left.Least} to {left.Most}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStepAsideEndsWhereTheCheckedGroundDoes(bool mounted)
    {
        // A pier or a narrow street, two and a half yalms to either side: a short step, never the whole one.
        for (var seed = 0; seed < 8; seed++)
        {
            var (_, _, least, most) = StepAsideOn(-2.5f, 2.5f, seed, mounted);
            Assert.True(least >= -2.5f && most <= 2.5f && most - least > 0.8f, $"seed {seed}: from {least} to {most}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhereTheLaneHasTheRoomAStepAsideEndsClearOfItsEdge(bool mounted)
    {
        // A new way from right at the edge runs along it, and cuts the first corner over it.
        for (var seed = 0; seed < 8; seed++)
        {
            var (sim, trip, least, most) = StepAsideOn(-3, 3, seed, mounted);
            Assert.True(least >= -2.6f && most <= 2.6f && most - least >= 1.4f, $"seed {seed}: from {least} to {most}");
            // Nor does the step to the other side, after a second stop, end at the edge there.
            var side = MathF.Sign(sim.At.X);
            trip.Planned(Walk(sim.At, new Vector3(0, 0, 100)), sim.T);
            sim.Run(trip, 20, t => t.Phase == TripPhase.StepAside);
            sim.Run(trip, 5, t => t.Phase == TripPhase.Replanning);
            Assert.Equal(2, trip.Asides);
            Assert.InRange(-side * sim.At.X, 0.5f, 2.6f);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStepAsideThatSlidesTowardsAnEdgeEndsClearOfIt(bool mounted)
    {
        // What it is stuck at turns the step itself 45 degrees on towards an edge two yalms further along the way.
        for (var seed = 0; seed < 8; seed++)
        {
            var sim = new Sim
            {
                Mounted = mounted, Speed = mounted ? 12f : 6f,
                Obstacle = (at, step) => at.Z < 10 ? step : MathF.Abs(step.X) < step.Z ? Vector3.Zero
                    : Heading.Direction(MathF.Sign(step.X) * MathF.PI / 4) * step.Length(),
            };
            var goal = new Vector3(0, 0, 60);
            var trip = new Trip(Request(goal, mounted: mounted), seed, (_, _) => true, groundTo: (_, to) => to.Z <= 12);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
            Assert.Equal(TripPhase.Replanning, trip.Phase);
            // 0.4 yalms short along its own way, at 45 degrees to the edge.
            Assert.InRange(sim.At.Z, 10.4f, 11.72f);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterAStepAsideTheNewWaysCornerIsNotCutWhereTheMapHasNoGround(bool mounted)
    {
        // The step ends beside an inside corner the new way turns round: within reach of it, but straight on from there is over the edge,
        // which lies a quarter of a yalm beyond the map's at such a corner.
        for (var seed = 0; seed < 8; seed++)
        {
            Vector3? corner = null;
            bool Within(Vector3 at, float beyond) => corner is not { } c || at.X <= c.X + beyond || at.Z >= c.Z - beyond;
            bool Straight(Vector3 from, Vector3 to) => Enumerable.Range(0, 401).All(i => Within(Vector3.Lerp(from, to, i / 400f), 0.01f));
            var sim = new Sim { WallAtZ = 10, Mounted = mounted, Speed = mounted ? 12f : 6f };
            var goal = new Vector3(0, 0, 60);
            var trip = new Trip(Request(goal, mounted: mounted), seed, Straight, groundTo: (from, to) => to.X >= -0.25f && Straight(from, to));
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
            Assert.Equal(1, trip.Asides);
            sim.WallAtZ = null;
            corner = sim.At + new Vector3(0.4f, 0, 0.3f);
            var end = corner.Value + new Vector3(30, 0, 0);
            trip.Planned(Walk(sim.At, corner.Value, end), sim.T);
            sim.Run(trip, 30, t =>
            {
                Assert.True(Within(sim.At, 0.25f), $"seed {seed}: over the edge at {sim.At - corner.Value} from the corner");
                return Vector3.Distance(sim.At, end) < 2;
            });
            Assert.True(Vector3.Distance(sim.At, end) < 2, $"seed {seed}: ended at {sim.At}");
        }
    }

    [Fact]
    public void InANarrowStreetTheStepAsideIsAShortOne()
    {
        // A yalm and a half to either side, with something in the middle the map doesn't know: half a yalm aside can be enough to get past,
        // and a way worked out again from the very same spot sticks again.
        for (var seed = 0; seed < 8; seed++)
        {
            var (sim, trip, least, most) = StepAsideOn(-1.5f, 1.5f, seed);
            Assert.True(least >= -1.5f && most <= 1.5f && most - least > 0.4f, $"seed {seed}: from {least} to {most}");
            // A side step was tried here, so a second stop at the same wall is one to remember: a closed gate in a passage is learned.
            // The other side gets its turn first: the map can't know which one is open.
            var side = MathF.Sign(sim.At.X);
            trip.Planned(Walk(sim.At, new Vector3(0, 0, 100)), sim.T);
            sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
            Assert.Equal(TripPhase.Replanning, trip.Phase);
            Assert.Equal(2, trip.Asides);
            Assert.True(sim.At.X * side < -0.4f && MathF.Abs(sim.At.X) <= 1.5f, $"seed {seed}: at {sim.At.X}");
            trip.Planned(Walk(sim.At, new Vector3(0, 0, 100)), sim.T);
            sim.Run(trip, 20);
            Assert.True(trip.NoHeadway);
            Assert.NotNull(trip.GroundFailure);
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, -1)]
    [InlineData(true, 1)]
    [InlineData(true, -1)]
    public void ACrateThatLeavesOneSideOfALaneOpenIsPassedWhicheverSideIsDrawn(bool mounted, int open)
    {
        // A lane three yalms wide: the map can't tell the open side from the shut one, so the other one is tried before giving up.
        for (var seed = 0; seed < 8; seed++)
        {
            var goal = new Vector3(0, 0, 60);
            var sim = new Sim
            {
                Mounted = mounted, Speed = mounted ? 12f : 6f,
                Obstacle = (at, step) => (at + step).Z is > 10 and < 11 && (at + step).X * open < 0.5f ? step with { Z = 0 } : step,
            };
            var trip = new Trip(Request(goal, mounted: mounted), seed, (_, to) => MathF.Abs(to.X) <= 1.1f, groundTo: (_, to) => MathF.Abs(to.X) <= 1.1f);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 60, t =>
            {
                Assert.InRange(sim.At.X, -1.1f, 1.1f);
                if (t.Phase == TripPhase.Replanning) t.Planned(Walk(sim.At, goal), sim.T);
                return false;
            });
            Assert.True(trip.Phase == TripPhase.Done, $"seed {seed}: {trip.Failure}");
            Assert.InRange(trip.Asides, 0, 2);
        }
    }

    [Fact]
    public void WhereTheOtherSideHasNoRoomOnlyTheWayIsWorkedOutOnceMore()
    {
        // A cliff path a quarter of a yalm from the edge: only one side to step to. The character may have slid on since the last way was
        // worked out, so another one from here can lead past; a gate across the way is still learned.
        for (var seed = 0; seed < 8; seed++)
        {
            var (sim, trip, _, _) = StepAsideOn(-0.25f, 50, seed);
            for (var ways = 0; ways < 2; ways++)
            {
                Assert.Equal(TripPhase.Replanning, trip.Phase);
                trip.Planned(Walk(sim.At, new Vector3(0, 0, 100)), sim.T);
                sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
            }
            Assert.Equal(TripPhase.Failed, trip.Phase);
            Assert.Equal(1, trip.Asides);
            Assert.NotNull(trip.GroundFailure);
        }
    }

    [Fact]
    public void AStopFurtherOnIsNotTheSameSnag()
    {
        // Past the first obstacle (the side drawn was the open one), a wall eight yalms on: nothing there says the other side was missed.
        var sim = new Sim { WallAtZ = 10 };
        var goal = new Vector3(0, 0, 100);
        var trip = new Trip(Request(goal), 3, (_, _) => true, groundTo: (_, _) => true);
        trip.Planned(Walk(Vector3.Zero, goal), sim.T);
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        sim.WallAtZ = 18;
        trip.Planned(Walk(sim.At, goal), sim.T);
        sim.Run(trip, 20);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Equal(1, trip.Asides);
    }

    /// <summary>A cliff path whose edge is 0.4 yalms beside the way (on the side of <paramref name="edge"/>), and a slanted block on it that turns every stride 45 degrees towards the edge, at a third of the pace.</summary>
    private static Sim BesideAnEdge(int edge, bool mounted, float from = 10, float to = 14) => new()
    {
        Mounted = mounted, Speed = mounted ? 12f : 6f,
        Obstacle = (at, step) => at.Z >= from && at.Z < to && MathF.Abs(at.X) < 1 && step.Z > 0
            ? Heading.Direction(Heading.Of(step) + edge * MathF.PI / 4) * (step.Length() / 3) : step,
    };

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, -1)]
    [InlineData(true, 1)]
    [InlineData(true, -1)]
    public void SomethingThatPushesTheWalkOverAnEdgeIsSteppedAwayFrom(bool mounted, int edge)
    {
        for (var seed = 0; seed < 8; seed++)
        {
            var goal = new Vector3(0, 0, 60);
            var sim = BesideAnEdge(edge, mounted);
            var trip = new Trip(Request(goal, mounted: mounted), seed, (_, _) => true, groundTo: (_, to) => to.X * edge <= 0.4f);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 20, t =>
            {
                Assert.True(sim.At.X * edge <= 0.4f, $"seed {seed}: over the edge at {sim.At}, {t.Phase}");
                return t.Phase == TripPhase.Replanning;
            });
            Assert.Equal(TripPhase.Replanning, trip.Phase);
            Assert.Equal(1, trip.Asides);
            Assert.True(sim.At.X * edge < -1.5f, $"seed {seed}: stepped to {sim.At}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PastWhatPushedItTheWalkRunsOnAlongTheEdge(bool mounted)
    {
        // Pushed aside for a yalm and past it; a little further on the map's border runs ragged across the way for half a yalm.
        for (var seed = 0; seed < 8; seed++)
        {
            var goal = new Vector3(0, 0, 60);
            var sim = BesideAnEdge(1, mounted, 10, 10.8f);
            var trip = new Trip(Request(goal, mounted: mounted), seed, (_, _) => true, groundTo: (_, to) => to.X <= 1.2f && to.Z is < 11.2f or > 11.7f);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 40);
            Assert.True(trip.Phase == TripPhase.Done && trip.Asides == 0, $"seed {seed}: {trip.Phase} at {sim.At}, asides {trip.Asides}: {trip.Failure}");
        }
    }

    [Theory]
    [InlineData(false, 0.33f)]
    [InlineData(false, 0.7f)]
    [InlineData(true, 0.33f)]
    [InlineData(true, 0.7f)]
    public void OnAStripTooNarrowToStepAsideAPushEndsTheWalkShortOfTheEdge(bool mounted, float share)
    {
        // Under 0.6 yalms of ground to either side of the way: a new way would lead straight back into what pushes.
        // For a mount pushed along at most of its pace on 0.45 see the next test.
        foreach (var half in mounted && share > 0.5f ? new[] { 0.3f, 0.55f } : new[] { 0.3f, 0.45f, 0.55f })
            for (var seed = 0; seed < 8; seed++)
            {
                var goal = new Vector3(0, 0, 60);
                var sim = new Sim
                {
                    Mounted = mounted, Speed = mounted ? 12f : 6f,
                    Obstacle = (at, step) => at.Z >= 10 && step.Z > 0 ? Heading.Direction(Heading.Of(step) + MathF.PI / 4) * (step.Length() * share) : step,
                };
                var trip = new Trip(Request(goal, mounted: mounted), seed, (_, _) => true, groundTo: (_, to) => MathF.Abs(to.X) <= half);
                trip.Planned(Walk(Vector3.Zero, goal), sim.T);
                sim.Run(trip, 60, t =>
                {
                    Assert.True(MathF.Abs(sim.At.X) <= half, $"half {half}, seed {seed}: over the edge at {sim.At}, {t.Phase}, asides {t.Asides}");
                    if (t.Phase == TripPhase.Replanning) t.Planned(Walk(sim.At, goal), sim.T);
                    return false;
                });
                Assert.Equal(TripPhase.Failed, trip.Phase);
                Assert.Contains("pushes the character towards the edge of the path", trip.Failure);
                Assert.Null(trip.GroundFailure);
                // Stepped aside or not (on 0.3 it hasn't), Travel backs off first: the same way again would only lead back into the push.
                Assert.Equal(NavEndStep.UnstickPastNewWay, AfterStop(trip));
            }
    }

    [Fact]
    public void PushedOnAShortcutWithNoRoomForAStepAWayWithoutTheShortcutIsAsked()
    {
        var goal = new Vector3(0, 0, 60);
        var sim = BesideAnEdge(1, mounted: false);
        var trip = new Trip(Request(goal), 1, (_, _) => true, groundTo: (_, to) => MathF.Abs(to.X) <= 0.3f);
        var shortcut = new TripLeg(LegKind.Walk, [Vector3.Zero, goal]) { ShortcutLines = [(new(0, 0, 8), new(0, 0, 20))] };
        trip.Planned(new TripPlan(new[] { shortcut }, false, "", null), sim.T);
        sim.Run(trip, 20, t => t.Phase != TripPhase.Walk && t.Phase != TripPhase.StepAside);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.True(trip.HasOwnSnag);
    }

    [Fact]
    public void AtItsOwnPaceAfterSprintRanOutTheWalkIsNotPushed()
    {
        // Sprint runs out at 8 yalms. A few strides at an angle further on (a turn that comes late) are as fast as any other without it.
        var goal = new Vector3(0, 0, 60);
        var trip = new Trip(Request(goal), 1, (_, _) => true, groundTo: (_, to) => to.X <= 0.4f);
        trip.Planned(Walk(Vector3.Zero, goal), 0);
        var (at, facing) = (Vector3.Zero, 0f);
        for (var t = 0.0; t < 30 && !trip.Over; t += Frame)
        {
            var sprinting = at.Z < 8;
            var order = trip.Tick(new TripSense(t, at, facing, false, false, false, false, Sprinting: sprinting));
            if (!order.Move) continue;
            var late = at.Z is >= 10 and < 10.5f ? 40 * MathF.PI / 180 : 0;
            at += Heading.Direction(order.Heading + late) * ((sprinting ? 8.4f : 6f) * (float)Frame);
            facing = order.Heading;
        }
        Assert.True(trip.Phase == TripPhase.Done && trip.Asides == 0, $"{trip.Phase} at {at}, asides {trip.Asides}: {trip.Failure}");
    }

    [Fact]
    public void ThePaceOfALiftIsNotTheWalksOwn()
    {
        // Carried along at 30 yalms a second, the character then walks on at its own pace: a few strides at an angle are no push.
        var goal = new Vector3(0, 0, 60);
        var trip = new Trip(Request(goal), 1, (_, _) => true, groundTo: (_, to) => to.X <= 0.4f);
        trip.Planned(new TripPlan(new[] { new TripLeg(LegKind.Link, [new(0, 0, -15), Vector3.Zero], Link: Lift), new TripLeg(LegKind.Walk, [Vector3.Zero, goal]) }, false, "", null), 0);
        var (at, facing) = (new Vector3(0, 0, -15), 0f);
        for (var t = 0.0; t < 30 && !trip.Over; t += Frame)
        {
            var order = trip.Tick(new TripSense(t, at, facing, false, false, false, false));
            if (trip.Phase == TripPhase.Link)
            {
                at.Z = MathF.Min(0, at.Z + 30 * (float)Frame);
                if (at.Z == 0) trip.LinkTaken(t, at);
            }
            if (!order.Move) continue;
            var late = at.Z is >= 10 and < 10.5f ? 40 * MathF.PI / 180 : 0;
            at += Heading.Direction(order.Heading + late) * (6f * (float)Frame);
            facing = order.Heading;
        }
        Assert.True(trip.Phase == TripPhase.Done && trip.Asides == 0, $"{trip.Phase} at {at}, asides {trip.Asides}: {trip.Failure}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWayThatLeadsBackToThePushNeverGoesOverTheEdgeEither(bool mounted)
    {
        // The first new way leads back to the same place, any other straight on from where the character is.
        for (var seed = 0; seed < 8; seed++)
        {
            var goal = new Vector3(0, 0, 60);
            var sim = BesideAnEdge(1, mounted);
            var trip = new Trip(Request(goal, mounted: mounted), seed, (_, _) => true, groundTo: (_, to) => to.X <= 0.4f);
            var ways = 0;
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 60, t =>
            {
                Assert.True(sim.At.X <= 0.4f, $"seed {seed}: over the edge at {sim.At}, {t.Phase}, asides {t.Asides}");
                if (t.Phase == TripPhase.Replanning) t.Planned(ways++ == 0 ? Walk(sim.At, new Vector3(0, 0, 9), goal) : Walk(sim.At, goal), sim.T);
                return false;
            });
            Assert.True(trip.Phase == TripPhase.Done, $"seed {seed}: {trip.Phase} at {sim.At}: {trip.Failure}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWalkThatKeepsBeingPushedTowardsAnEdgeSaysSoAndMarksNoStuckSpot(bool mounted)
    {
        // Right across the path, so every way leads into it again: the next trip may find it gone.
        for (var seed = 0; seed < 8; seed++)
        {
            var goal = new Vector3(0, 0, 60);
            var sim = new Sim
            {
                Mounted = mounted, Speed = mounted ? 12f : 6f,
                Obstacle = (at, step) => at.Z >= 10 && step.Z > 0 ? Heading.Direction(Heading.Of(step) + MathF.PI / 4) * (step.Length() / 3) : step,
            };
            var trip = new Trip(Request(goal, mounted: mounted), seed, (_, _) => true, groundTo: (_, to) => to.X is <= 0.4f and >= -8);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 60, t =>
            {
                Assert.True(sim.At.X <= 0.4f, $"seed {seed}: over the edge at {sim.At}, {t.Phase}, asides {t.Asides}");
                if (t.Phase == TripPhase.Replanning) t.Planned(Walk(sim.At, goal), sim.T);
                return false;
            });
            Assert.Equal(TripPhase.Failed, trip.Phase);
            Assert.Contains("pushes the character towards the edge of the path", trip.Failure);
            Assert.Null(trip.GroundFailure);
            Assert.Equal(NavEndStep.UnstickPastNewWay, AfterStop(trip));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AfterAStopAtAnEdgeTheNextTripSeesThePushToo(bool mounted)
    {
        // No room to step aside, and the next trip starts where the last one stopped: all it has ever walked is the slide itself. A push shows
        // after a tenth of a second, in which it slides on past the map's border; the real edge is 0.4 yalms further.
        const float half = 0.45f, edge = half + 0.4f;
        for (var seed = 0; seed < 8; seed++)
        {
            var goal = new Vector3(0, 0, 60);
            var sim = new Sim
            {
                Mounted = mounted, Speed = mounted ? 12f : 6f, SpeedUpSeconds = 0.18,
                Obstacle = (at, step) => at.Z >= 10 && step.Z > 0 ? Heading.Direction(Heading.Of(step) + MathF.PI / 4) * (step.Length() / 3) : step,
            };
            for (var trips = 0; trips < 2; trips++)
            {
                var trip = new Trip(Request(goal, mounted: mounted) with { From = sim.At }, seed + trips, (_, _) => true, groundTo: (_, to) => MathF.Abs(to.X) <= half);
                trip.Planned(Walk(sim.At, goal), sim.T);
                sim.Run(trip, 60, t =>
                {
                    Assert.True(MathF.Abs(sim.At.X) <= edge, $"seed {seed}, trip {trips}: over the edge at {sim.At}, {t.Phase}, asides {t.Asides}");
                    if (t.Phase == TripPhase.Replanning) t.Planned(Walk(sim.At, goal), sim.T);
                    return false;
                });
                Assert.Equal(TripPhase.Failed, trip.Phase);
                Assert.Contains("pushes the character towards the edge of the path", trip.Failure);
                // The same way again at once would only lead back into it: Travel backs off first.
                Assert.Equal(NavEndStep.UnstickPastNewWay, AfterStop(trip));
            }
        }
    }

    [Fact]
    public void WhenSprintRunsOutInsideAPushItIsStillSeen()
    {
        for (var seed = 0; seed < 8; seed++)
        {
            var goal = new Vector3(0, 0, 60);
            var sim = BesideAnEdge(1, mounted: false);
            sim.Speed = 8.4f;
            var trip = new Trip(Request(goal), seed, (_, _) => true, groundTo: (_, to) => to.X <= 0.4f);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 20, t =>
            {
                Assert.True(sim.At.X <= 0.4f, $"seed {seed}: over the edge at {sim.At}, {t.Phase}");
                // Two strides into the slide.
                sim.Sprinting = sim.At.X < 0.1f;
                if (!sim.Sprinting) sim.Speed = 6f;
                return t.Phase == TripPhase.Replanning;
            });
            Assert.Equal((TripPhase.Replanning, 1), (trip.Phase, trip.Asides));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingOffRightAtWhatPushesOnUnevenFramesTheWalkNeverGoesOverTheEdge(bool mounted)
    {
        // From standing (full speed after 0.18 seconds), with frames of 8 to 50 milliseconds. The real edge is 0.4 yalms beyond the map's border.
        for (var seed = 0; seed < 20; seed++)
        {
            var frames = new Random(seed);
            var goal = new Vector3(0, 0, 60);
            var trip = new Trip(Request(goal, mounted: mounted), seed, (_, _) => true, groundTo: (_, to) => to.X <= 0.6f);
            trip.Planned(Walk(Vector3.Zero, goal), 0);
            var (at, facing, moving, t) = (Vector3.Zero, 0f, 0.0, 0.0);
            while (t < 60 && !trip.Over)
            {
                var order = trip.Tick(new TripSense(t, at, facing, mounted, false, false, false));
                if (trip.Phase == TripPhase.Replanning) trip.Planned(Walk(at, goal), t);
                var frame = 0.008 + 0.042 * frames.NextDouble();
                moving = order.Move ? moving + frame : 0;
                if (order.Move)
                {
                    var step = Heading.Direction(order.Heading) * ((mounted ? 12f : 6f) * (float)(Math.Min(1, moving / 0.18) * frame));
                    // Something slanted across the way from half a yalm to the left of it on.
                    if (at.Z is >= 0.3f and < 4 && at.X > -0.5f && step.Z > 0) step = Heading.Direction(Heading.Of(step) + MathF.PI / 4) * (step.Length() / 2);
                    (at, facing) = (at + step, order.Heading);
                }
                t += frame;
                Assert.True(at.X <= 0.6f + 0.4f, $"seed {seed}: over the edge at {at}, {trip.Phase}, asides {trip.Asides}");
            }
            Assert.True(trip.Phase == TripPhase.Done, $"seed {seed}: {trip.Phase} at {at}: {trip.Failure}");
        }
    }

    [Theory]
    [InlineData(7.2f, 1f, 40f)]
    [InlineData(7.8f, 1f, 45f)]
    [InlineData(7.8f, 3f, 45f)]
    public void APushRightAfterSettingOffIsSeenWithSprintAndJogToo(float speed, float from, float degrees)
    {
        // Nothing rubs, so the slide keeps the share of the pace that goes along it, and the pace hasn't been measured yet. The real edge is
        // 0.4 yalms beyond the map's border.
        var along = degrees * MathF.PI / 180;
        for (var seed = 0; seed < 8; seed++)
        {
            var goal = new Vector3(0, 0, 60);
            var sim = new Sim
            {
                Speed = speed, Sprinting = speed > 7.5f, Jogging = speed is > 7 and < 7.5f, SpeedUpSeconds = 0.18,
                Obstacle = (at, step) => at.Z >= from && step.Z > 0 ? Heading.Direction(along) * (step.Length() * MathF.Cos(Heading.Wrap(Heading.Of(step) - along))) : step,
            };
            var trip = new Trip(Request(goal), seed, (_, _) => true, groundTo: (_, to) => to.X <= 0.6f);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 40, t =>
            {
                Assert.True(sim.At.X <= 0.6f + 0.4f, $"seed {seed}: over the edge at {sim.At}, {t.Phase}");
                return t.Phase != TripPhase.Walk;
            });
            Assert.Equal(TripPhase.StepAside, trip.Phase);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BetweenTwoWallsNothingIsAPushTowardsAnEdge(bool mounted)
    {
        // The map's ground ends 0.4 yalms from the way either side, at a wall: something slanted slides the walk along towards it and past.
        // The ground goes on behind the map's border, and the game's collision has the wall there.
        for (var seed = 0; seed < 8; seed++)
        {
            var goal = new Vector3(0, 0, 60);
            var sim = BesideAnEdge(1, mounted, 10, 12);
            var trip = new Trip(Request(goal, mounted: mounted), seed, (_, _) => true, groundTo: (_, to) => MathF.Abs(to.X) <= 0.4f,
                solid: (from, way, length) => way.Y < 0 || MathF.Abs(from.X + way.X * length) >= 0.9f);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 40);
            Assert.True(trip.Phase == TripPhase.Done && trip.Asides == 0, $"seed {seed}: {trip.Phase} at {sim.At}, asides {trip.Asides}: {trip.Failure}");
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OffTheMapAndInTheWaterNothingIsAPushTowardsAnEdge(bool mounted, bool swimming)
    {
        // It sets off where the map has no ground (behind a counter, on a crate) and slides along something there; or it swims.
        for (var seed = 0; seed < 8; seed++)
        {
            var goal = new Vector3(0, 0, 40);
            var sim = BesideAnEdge(1, mounted, 0.5f, 2);
            sim.Swimming = swimming;
            var trip = new Trip(Request(goal, mounted: mounted), seed, (_, _) => true, groundTo: (from, to) => (swimming || from.Z > 4) && to.X <= 0.4f);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 40);
            Assert.True(trip.Phase == TripPhase.Done && trip.Asides == 0, $"seed {seed}: {trip.Phase} at {sim.At}, asides {trip.Asides}: {trip.Failure}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PushedOnTheWayToAnExactEndTheWalkStepsAsideLikeAnyOther(bool near)
    {
        // A straight walk to a bank: its last stretch is the whole way. Only right at the end is there no step aside from it.
        var goal = new Vector3(0, 0, near ? 12.6f : 40);
        for (var seed = 0; seed < 8; seed++)
        {
            var sim = BesideAnEdge(1, mounted: false);
            var trip = new Trip(Request(goal, range: 0.1f) with { PreciseEnd = true }, seed, (_, _) => true, groundTo: (_, to) => to.X <= 0.4f);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 40, t =>
            {
                Assert.True(sim.At.X <= 0.4f, $"seed {seed}: over the edge at {sim.At}, {t.Phase}");
                if (t.Phase == TripPhase.Replanning) t.Planned(Walk(sim.At, goal), sim.T);
                return false;
            });
            if (near) Assert.Equal((TripPhase.Failed, 0, "Couldn't stand close enough at the end of the walk."), (trip.Phase, trip.Asides, trip.Failure));
            else Assert.True(trip.Phase == TripPhase.Done, $"seed {seed}: {trip.Phase} at {sim.At}: {trip.Failure}");
        }
    }

    [Theory]
    [InlineData(false, 11)]
    [InlineData(true, 11)]
    [InlineData(false, 9.2f)]
    [InlineData(true, 9.2f)]
    public void WhatBrushesTheWalkOnItsWayOffALedgeIsNoPushTowardsAnEdge(bool mounted, float until)
    {
        // The way drops off a ledge at 10 yalms on purpose. Something turns the last strides before it (and, further on, the first ones in the air).
        var edge = 10 * Vector3.UnitZ;
        var below = new Vector3(0, -2, 11.5f);
        var goal = new Vector3(0, -2, 40);
        for (var seed = 0; seed < 8; seed++)
        {
            var sim = BesideAnEdge(1, mounted, 8.6f, until);
            var trip = new Trip(Request(goal, mounted: mounted), seed, (_, _) => true, groundTo: (_, to) => to.Z <= 10);
            trip.Planned(new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, edge, below, goal], Drop: 1)], false, "", null), sim.T);
            sim.Run(trip, 40, t =>
            {
                Assert.True(t.Phase is TripPhase.Walk or TripPhase.Done, $"seed {seed}: {t.Phase} at {sim.At}");
                if (sim.At.Z > 10.2f) sim.At.Y = -2;
                return false;
            });
            Assert.True(trip.Phase == TripPhase.Done, $"seed {seed}: {trip.Phase} at {sim.At}: {trip.Failure}");
        }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(9)]
    public void ThePaceOfAPadBoardedFromAWalkIsNotTheWalksOwn(float carried)
    {
        // The pad takes the character along before the trip has seen it board. At the other end the walk goes on at its own pace: a few
        // strides at an angle are no push.
        var goal = new Vector3(0, 0, 60);
        var trip = new Trip(Request(goal) with { From = new(0, 0, -30) }, 1, (_, _) => true, groundTo: (_, to) => to.X <= 0.4f);
        trip.Planned(new TripPlan(new[]
        {
            new TripLeg(LegKind.Walk, [new(0, 0, -30), new(0, 0, -20)]), new TripLeg(LegKind.Link, [new(0, 0, -20), Vector3.Zero], Link: Lift),
            new TripLeg(LegKind.Walk, [Vector3.Zero, goal]),
        }, false, "", null), 0);
        var (at, facing) = (new Vector3(0, 0, -30), 0f);
        for (var t = 0.0; t < 40 && !trip.Over; t += Frame)
        {
            var order = trip.Tick(new TripSense(t, at, facing, false, false, false, false));
            if (trip.Phase == TripPhase.Link || at.Z is >= -26 and < 0)
            {
                at.Z = MathF.Min(0, at.Z + carried * (float)Frame);
                if (at.Z == 0 && trip.Phase == TripPhase.Link) trip.LinkTaken(t, at);
                continue;
            }
            if (!order.Move) continue;
            var late = at.Z is >= 0.8f and < 2 ? 40 * MathF.PI / 180 : 0;
            at += Heading.Direction(order.Heading + late) * (6f * (float)Frame);
            facing = order.Heading;
        }
        Assert.True(trip.Phase == TripPhase.Done && trip.Asides == 0, $"{trip.Phase} at {at}, asides {trip.Asides}: {trip.Failure}");
    }

    [Fact]
    public void SetDownBesideTheMapByALiftNothingIsAPushTowardsAnEdge()
    {
        // The walk to the lift was on the map; where the lift sets the character down the map has no ground, and it slides along something there.
        var goal = new Vector3(0, 0, 60);
        var trip = new Trip(Request(goal) with { From = new(0, 0, -30) }, 1, (_, _) => true, groundTo: (from, to) => (from.Z < 0 || from.Z > 4) && to.X <= 0.4f);
        trip.Planned(new TripPlan(new[]
        {
            new TripLeg(LegKind.Walk, [new(0, 0, -30), new(0, 0, -20)]), new TripLeg(LegKind.Link, [new(0, 0, -20), Vector3.Zero], Link: Lift),
            new TripLeg(LegKind.Walk, [Vector3.Zero, goal]),
        }, false, "", null), 0);
        var (at, facing) = (new Vector3(0, 0, -30), 0f);
        for (var t = 0.0; t < 40 && !trip.Over; t += Frame)
        {
            var order = trip.Tick(new TripSense(t, at, facing, false, false, false, false));
            if (trip.Phase == TripPhase.Link)
            {
                at.Z = MathF.Min(0, at.Z + 9 * (float)Frame);
                if (at.Z == 0) trip.LinkTaken(t, at);
                continue;
            }
            if (!order.Move) continue;
            var slides = at.Z is >= 1 and < 2;
            at += Heading.Direction(order.Heading + (slides ? MathF.PI / 4 : 0)) * ((slides ? 2f : 6f) * (float)Frame);
            facing = order.Heading;
        }
        Assert.True(trip.Phase == TripPhase.Done && trip.Asides == 0, $"{trip.Phase} at {at}, asides {trip.Asides}: {trip.Failure}");
    }

    [Fact]
    public void AStrideNoCharacterCanMakeIsNotTheWalksPace()
    {
        // A hitch: half a second's worth of ground in one stride, seen with a short frame time. Soon after it the turn comes late.
        var goal = new Vector3(0, 0, 60);
        var trip = new Trip(Request(goal), 1, (_, _) => true, groundTo: (_, to) => to.X <= 0.4f);
        trip.Planned(Walk(Vector3.Zero, goal), 0);
        var (at, facing) = (Vector3.Zero, 0f);
        for (var t = 0.0; t < 30 && !trip.Over; t += Frame)
        {
            var order = trip.Tick(new TripSense(t, at, facing, false, false, false, false));
            if (!order.Move) continue;
            var late = at.Z is >= 10 and < 10.5f ? 40 * MathF.PI / 180 : 0;
            at += Heading.Direction(order.Heading + late) * (at.Z is >= 6 and < 6.3f ? 3f : 6f * (float)Frame);
            facing = order.Heading;
        }
        Assert.True(trip.Phase == TripPhase.Done && trip.Asides == 0, $"{trip.Phase} at {at}, asides {trip.Asides}: {trip.Failure}");
    }

    [Theory]
    [InlineData(1.5f, true)]
    [InlineData(6.5f, false)]
    public void OnlyWhatWasSeenShutHereIsLearnedAsShut(float half, bool learned)
    {
        // Held in the middle for the whole window. After the step aside something pushes it towards the edge close to one side, beside where
        // it was held or some yalms along, and then holds it there: only the first is a second look at the same place.
        for (var seed = 0; seed < 8; seed++)
        {
            var goal = new Vector3(0, 0, 60);
            var ways = 0;
            var sim = new Sim
            {
                Obstacle = (at, step) => at.Z < 20 || step.Z <= 0 ? step
                    : ways == 1 && step.Z > MathF.Abs(step.X) ? new Vector3(MathF.Sign(at.X) * step.Length() / 10, 0, 0) : step with { Z = 0 },
            };
            var trip = new Trip(Request(goal), seed, (_, _) => true, groundTo: (_, to) => MathF.Abs(to.X) <= half);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 60, t =>
            {
                if (t.Phase != TripPhase.Replanning) return false;
                if (ways++ == 0) sim.At.X = MathF.Sign(sim.At.X) * (half - 0.2f);
                t.Planned(Walk(sim.At, goal), sim.T);
                return false;
            });
            Assert.Equal(TripPhase.Failed, trip.Phase);
            Assert.True(learned == trip.GroundFailure.HasValue, $"seed {seed}: {trip.GroundFailure} asides {trip.Asides} ways {ways}: {trip.Failure}");
        }
    }

    [Fact]
    public void AMountPushedAlongAtMostOfItsPaceIsStoppedJustPastANarrowStripsBorder()
    {
        // 0.42 yalms of the map's ground either side of the way: room for a step aside, but on the way back the slide of a quick mount is over
        // the border before three strides of it tell. It ends short of the real edge, 0.4 yalms further on.
        const float half = 0.42f;
        var furthest = 0f;
        for (var seed = 0; seed < 20; seed++)
        {
            var goal = new Vector3(0, 0, 60);
            var sim = new Sim
            {
                Mounted = true, Speed = 11f + seed * 0.1f, SpeedUpSeconds = 0.18,
                Obstacle = (at, step) => at.Z >= 10 && step.Z > 0 ? Heading.Direction(Heading.Of(step) + MathF.PI / 4) * (step.Length() * 0.7f) : step,
            };
            var trip = new Trip(Request(goal, mounted: true), seed, (_, _) => true, groundTo: (_, to) => MathF.Abs(to.X) <= half);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 60, t =>
            {
                furthest = MathF.Max(furthest, MathF.Abs(sim.At.X));
                if (t.Phase == TripPhase.Replanning) t.Planned(Walk(sim.At, goal), sim.T);
                return false;
            });
            Assert.Equal(TripPhase.Failed, trip.Phase);
            Assert.True(trip.AtAnEdge, $"seed {seed}: {trip.Failure}");
        }
        Assert.InRange(furthest, half, half + 0.4f);
    }

    /// <summary>What Travel does once this trip has ended without arriving.</summary>
    private static NavEndStep AfterStop(Trip trip)
        => NavEndRule.After(new NavFailure(trip.Failure!, trip.FailureRetryable, SteppedAside: trip.SteppedAside, NoHeadway: trip.NoHeadway) { AtAnEdge = trip.AtAnEdge },
            giveUpOnMapAnswer: false, canTeleport: false, unsticking: false, triedLaunch: false);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGateThatPushesTowardsTheEdgeBetweenTwoStopsIsStillLearned(bool mounted)
    {
        // A gate across a bridge three yalms wide: held at it, then slowly pushed along it towards the edge stepped to, then held again.
        for (var seed = 0; seed < 8; seed++)
        {
            var goal = new Vector3(0, 0, 60);
            var ways = 0;
            var sim = new Sim
            {
                Mounted = mounted, Speed = mounted ? 12f : 6f,
                Obstacle = (at, step) => at.Z < 20 || step.Z <= 0 ? step
                    : ways == 1 && step.Z > MathF.Abs(step.X) ? new Vector3(MathF.Sign(at.X) * step.Length() / 10, 0, 0) : step with { Z = 0 },
            };
            var trip = new Trip(Request(goal, mounted: mounted), seed, (_, _) => true, groundTo: (_, to) => MathF.Abs(to.X) <= 1.5f);
            trip.Planned(Walk(Vector3.Zero, goal), sim.T);
            sim.Run(trip, 60, t =>
            {
                Assert.InRange(sim.At.X, -1.5f, 1.5f);
                if (t.Phase == TripPhase.Replanning)
                {
                    if (ways++ == 0) sim.At.X = MathF.Sign(sim.At.X) * 1.3f;
                    t.Planned(Walk(sim.At, goal), sim.T);
                }
                return false;
            });
            Assert.Equal(TripPhase.Failed, trip.Phase);
            Assert.Equal((2, 3), (trip.Asides, ways));
            Assert.Equal(StuckCause.BlockedWhereOpen, trip.GroundFailure?.Cause);
        }
    }

    [Theory]
    [InlineData(false, 1, 12)]
    [InlineData(false, 2, 12)]
    [InlineData(true, 1, 12)]
    [InlineData(true, 2, 12)]
    [InlineData(false, 2, 22)]
    [InlineData(false, 3, 22)]
    [InlineData(true, 2, 22)]
    [InlineData(true, 3, 22)]
    [InlineData(true, 2, 12, true)]
    [InlineData(true, 2, 22, true)]
    [InlineData(true, 2, 22, true, true)]
    [InlineData(true, 1, 12, true, true)]
    [InlineData(false, 2, 22, true, true)]
    [InlineData(true, 3, 22, false, false, true)]
    [InlineData(false, 3, 22, false, false, true)]
    public void ATurnThatComesAFewFramesLateAtAnEdgeIsNoPush(bool mounted, int late, float back, bool hitches = false, bool apart = false, bool slow = false)
    {
        // Corners (sharp ones turned after a pause or a creep, others on the move) on a path with 0.4 yalms of ground beside it, and a
        // character that follows each order some frames later; with hitches every eighth frame is a long one, after which the order jumps; with those, or slow, the character is slower as it turns.
        // The long stride may also show a frame after the long frame's time (apart).
        Vector3[] way = [Vector3.Zero, new(0, 0, 20), new(15, 0, back), new(15, 0, back + 20), new(0, 0, back + 28)];
        float Beside(Vector3 at) => Enumerable.Range(1, way.Length - 1).Min(i =>
        {
            var along = way[i] - way[i - 1];
            return Vector3.Distance(at, way[i - 1] + along * Math.Clamp(Vector3.Dot(at - way[i - 1], along) / along.LengthSquared(), 0, 1));
        });
        for (var seed = 0; seed < 8; seed++)
        {
            var trip = new Trip(Request(way[^1], mounted: mounted), seed, (_, _) => true, groundTo: (_, to) => Beside(to) <= 0.4f);
            trip.Planned(Walk(way), 0);
            var orders = new Queue<TripOrder>();
            var (at, facing, t, frame, frames) = (Vector3.Zero, 0f, 0.0, Frame, seed);
            for (; t < 60 && !trip.Over; t += frame)
            {
                var shown = frame;
                if (hitches) frame = Frame * (++frames % 8 == 0 ? 4 : 1);
                orders.Enqueue(trip.Tick(new TripSense(t, at, facing, mounted, false, false, false)));
                Assert.NotEqual(TripPhase.StepAside, trip.Phase);
                if (orders.Count <= late || orders.Dequeue() is not { Move: true } order) continue;
                var turning = (hitches || slow) && MathF.Abs(Heading.Wrap(order.Heading - facing)) > 0.01f ? 0.6f : 1;
                at += Heading.Direction(order.Heading) * ((mounted ? 12f : 6f) * turning * (order.Creep ? Trip.CreepInput : 1) * (float)(apart ? shown : frame));
                facing = order.Heading;
            }
            Assert.True(trip.Phase == TripPhase.Done, $"seed {seed}: {trip.Phase} {trip.Failure} at {at}");
        }
    }

    [Fact]
    public void AStepAsideOnADiagonalBridgeStaysOnIt()
    {
        var way = Vector3.Normalize(new Vector3(1, 0, 1));
        var across = new Vector3(way.Z, 0, -way.X);
        for (var half = 1.5f; half <= 4; half += 0.5f)
            for (var seed = 0; seed < 8; seed++)
            {
                var sim = new Sim();
                var goal = way * 100;
                var trip = new Trip(Request(goal), seed, (_, to) => MathF.Abs(Vector3.Dot(to, across)) <= half + MathF.Sqrt(2),
                    groundTo: (_, to) => MathF.Abs(Vector3.Dot(to, across)) <= half);
                trip.Planned(Walk(Vector3.Zero, goal), sim.T);
                // Held where it stands until the step aside begins.
                for (var end = sim.T + 20; sim.T < end && trip.Phase != TripPhase.StepAside; sim.At = Vector3.Zero) sim.Step(trip);
                Assert.Equal(TripPhase.StepAside, trip.Phase);
                var furthest = 0f;
                sim.Run(trip, 5, t =>
                {
                    furthest = MathF.Max(furthest, MathF.Abs(Vector3.Dot(sim.At, across)));
                    return t.Phase == TripPhase.Replanning;
                });
                Assert.True(furthest > 0.4f && furthest <= half, $"half {half}, seed {seed}: {furthest} yalms off the way");
            }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1.5f)]
    [InlineData(true, 1.5f)]
    public void AStepAsideNeverGoesOverAnEdgeThatRunsAtASlant(bool mounted, float below)
    {
        // The way runs towards a quay's edge at 15 to 60 degrees off square, so the step to one side meets that edge at a slant.
        var edge = new Vector3(100, 5, 100);
        var steps = 0;
        // Edges along the map's own grid and across it, whose border runs ragged.
        foreach (var turn in new[] { 0, 45, 90, 135, 180, 225, 270, 315, 24, 84, 144, 204, 264, 324 })
        {
            var outwards = Heading.Direction(turn * MathF.PI / 180);
            using var map = NavGroundTests.Deck(edge, outwards, below);
            foreach (var off in new[] { -60, -45, -30, -15, 15, 30, 45, 60 })
                for (var seed = 0; seed < 6; seed++)
                {
                    var way = Heading.Direction((turn + off) * MathF.PI / 180);
                    var from = edge - outwards * (0.5f + 0.8f * seed);
                    var sim = new Sim { At = from, Mounted = mounted, Speed = mounted ? 12f : 6f, Facing = Heading.Of(way) };
                    var goal = from + way * 60;
                    var trip = new Trip(Request(goal, mounted: mounted) with { From = from }, seed, map.Walkable, groundTo: map.WalkableTo);
                    trip.Planned(Walk(from, goal), sim.T);
                    // Held where it stands until the step aside begins.
                    for (var end = sim.T + 20; sim.T < end && trip.Phase != TripPhase.StepAside; sim.At = from) sim.Step(trip);
                    Assert.Equal(TripPhase.StepAside, trip.Phase);
                    var over = float.NegativeInfinity;
                    sim.Run(trip, 5, t =>
                    {
                        over = MathF.Max(over, Vector3.Dot(sim.At - edge, outwards));
                        return t.Phase == TripPhase.Replanning;
                    });
                    Assert.True(over <= 0, $"edge {turn}, way {off}, seed {seed}: {over} yalms past the edge");
                    if (Vector3.Distance(sim.At, from) > 0.4f) steps++;
                }
        }
        Assert.True(steps > 520, $"only {steps} of 672 stepped aside at all");
    }

    [Fact]
    public void AStepAsideKeepsTheSideDrawnWhereThatHasRoomEnough()
    {
        // Three and a half yalms on one side, open ground on the other: always taking the roomier one would step into the same cart on every try.
        var (toNarrow, toWide) = (0, 0);
        for (var seed = 0; seed < 24; seed++)
        {
            var (_, _, least, most) = StepAsideOn(-3.5f, 50, seed);
            Assert.True(least >= -3.5f, $"seed {seed}: to {least}");
            if (most < 0.5f) toNarrow++;
            else toWide++;
        }
        Assert.True(toNarrow >= 6 && toWide >= 6, $"{toNarrow} to the narrow side, {toWide} to the wide one");
    }

    [Fact]
    public void WithNoGroundToEitherSideTheWayIsWorkedOutAgainWithoutAStep()
    {
        var (sim, trip, least, most) = StepAsideOn(-0.5f, 0.5f);
        Assert.Equal(0, most - least, 3);
        Assert.True(sim.Orders[^1].Replan);
        // Nothing was tried here, so a second stop is no proof that a side step doesn't help.
        trip.Planned(Walk(sim.At, new Vector3(0, 0, 100)), sim.T);
        sim.Run(trip, 20);
        Assert.True(trip.NoHeadway);
        Assert.Null(trip.GroundFailure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnOpenGroundTheStepAsideKeepsTheSideDrawn(bool exact)
    {
        for (var seed = 0; seed < 8; seed++)
        {
            var sim = new Sim { WallAtZ = 10 };
            var blind = new Trip(Request(new Vector3(0, 0, 100)), seed, null, exact);
            blind.Planned(Walk(Vector3.Zero, new Vector3(0, 0, 100)), sim.T);
            sim.Run(blind, 20, t => t.Phase == TripPhase.Replanning);
            var open = StepAsideOn(-50, 50, seed, exact: exact).Sim;
            Assert.Equal(MathF.Sign(sim.At.X), MathF.Sign(open.At.X));
            Assert.InRange(MathF.Abs(open.At.X), MathF.Abs(sim.At.X) - 1, MathF.Abs(sim.At.X) + 0.1f);
        }
    }

    [Fact]
    public void AStepAsideInTheAirDoesNotAskForGround()
    {
        var sim = new Sim { Mounted = true, Flying = true, Speed = 15f, WallAtZ = 30, At = new Vector3(0, 30, 0) };
        var goal = new Vector3(0, 30, 200);
        var trip = Started(sim, Request(goal, mayFly: true, mounted: true) with { From = sim.At, Flying = true },
            new TripPlan([new TripLeg(LegKind.Fly, [sim.At, goal])], false, "", null), open: (_, _) => false);
        sim.Run(trip, 30, t => t.Phase == TripPhase.Replanning);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.True(MathF.Abs(sim.At.X) > 3, $"at {sim.At}");
    }

    [Fact]
    public void ANewPathThatCantBeFoundEndsTheTripWithItsReason()
    {
        var sim = new Sim { WallAtZ = 10 };
        var trip = Started(sim, Request(new Vector3(0, 0, 30)), Walk(Vector3.Zero, new Vector3(0, 0, 30)));
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        trip.Planned(TripPlan.Fail("No way there: on foot the map's way ends 20 yalms short of it."), sim.T);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("20 yalms short", trip.Failure);
        Assert.Null(trip.GroundFailure);
    }

    [Fact]
    public void AGuardFailureAfterCombatCannotBecomeALearnedSpotImmediately()
    {
        var sim = new Sim { WallAtZ = 10 };
        var trip = Started(sim, Request(new Vector3(0, 0, 30)), Walk(Vector3.Zero, new Vector3(0, 0, 30)));
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        trip.Planned(Walk(sim.At, new Vector3(0, 0, 30)), sim.T);
        var start = sim.T;
        for (var at = start; !trip.Over && at < start + 15; at += Frame)
            trip.Tick(new TripSense(at, sim.At, 0, false, false, false, false, MayLearn: at > start + 3));
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Null(trip.GroundFailure);
    }

    [Fact]
    public void ARecoveryAtOneWallIsNotEvidenceAgainstTheNextWall()
    {
        var goal = new Vector3(0, 0, 55);
        var sim = new Sim { WallAtZ = 10 };
        var trip = Started(sim, Request(goal), Walk(Vector3.Zero, goal));
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        sim.WallAtZ = 38;
        trip.Planned(Walk(sim.At, goal), sim.T);
        sim.Run(trip, 25);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Null(trip.GroundFailure);
    }

    [Fact]
    public void ASecondSnagFarDownALongWayIsSteppedAsideFromAsWell()
    {
        var goal = new Vector3(0, 0, 200);
        var sim = new Sim { WallAtZ = 10 };
        var trip = Started(sim, Request(goal), Walk(Vector3.Zero, goal));
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        sim.WallAtZ = 100;
        trip.Planned(Walk(sim.At, goal), sim.T);
        sim.Run(trip, 40, t => t.Phase == TripPhase.Replanning);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(2, trip.Asides);
        sim.WallAtZ = null;
        trip.Planned(Walk(sim.At, goal), sim.T);
        sim.Run(trip, 60);
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Fact]
    public void WorkingOutTheWayIsBounded()
    {
        var sim = new Sim();
        var trip = new Trip(Request(new Vector3(0, 0, 30)), 1, null);
        trip.Begin(sim.T);
        Assert.Equal(TripPhase.Planning, trip.Phase);
        sim.Run(trip, 120);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("way", trip.Failure);
    }

    [Fact]
    public void WorkingOutANewWayHasItsOwnLimitNotTheTrips()
    {
        // Eight yalms, stuck half way: the trip's own limit (35 s) runs out before the 38 s a new way may take.
        var goal = new Vector3(0, 0, 8);
        var sim = new Sim { WallAtZ = 4 };
        var trip = Started(sim, Request(goal), Walk(Vector3.Zero, goal));
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        sim.Run(trip, 37);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        sim.WallAtZ = null;
        trip.Planned(Walk(sim.At, goal), sim.T);
        sim.Run(trip, 10);
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Fact]
    public void ANewWayThatNeverComesEndsTheTrip()
    {
        var goal = new Vector3(0, 0, 8);
        var sim = new Sim { WallAtZ = 4 };
        var trip = Started(sim, Request(goal), Walk(Vector3.Zero, goal));
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        sim.Run(trip, 39);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Equal("Working out a new way took too long.", trip.Failure);
    }

    [Fact]
    public void AWholeTripIsBounded()
    {
        // Crawling: a yalm every three seconds is headway (never "stuck"), but 30 yalms take far longer than a trip may.
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 0, 30)), Walk(Vector3.Zero, new Vector3(0, 0, 30)));
        var bound = trip.TimeLimit;
        Assert.InRange(bound, 30, 120);
        var t = 0.0;
        while (!trip.Over && t < 1000)
        {
            var z = (float)(t / 3.0);
            trip.Tick(new TripSense(t, new Vector3(0, 0, z), 0, false, false, false, false));
            t += Frame;
        }
        Assert.False(trip.TakeOffRefused);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("too long", trip.Failure);
    }

    [Fact]
    public void StoppingEndsTheTripWithTheReasonGiven()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 0, 30)), Walk(Vector3.Zero, new Vector3(0, 0, 30)));
        sim.Run(trip, 1);
        trip.Stop("You moved the character yourself.");
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.False(trip.Tick(sim.Sense()).Move);
    }

    [Fact]
    public void WaitingNeitherCountsAsStuckNorUsesUpTheTimeLimit()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 0, 30)), Walk(Vector3.Zero, new Vector3(0, 0, 30)));
        sim.Run(trip, 1);
        // Two minutes talking to someone, standing still: far past the stuck window and the trip's own limit.
        for (var end = sim.T + 120; sim.T < end; sim.T += Frame) Assert.False(trip.Wait(sim.T).Move);
        Assert.Equal(TripPhase.Walk, trip.Phase);
        sim.Run(trip, 20);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.DoesNotContain(sim.Orders, o => o.Replan);
    }

    [Fact]
    public void ANewGoalWhileWalkingKeepsMovingUntilTheNewWayIsThere()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 0, 30)), Walk(Vector3.Zero, new Vector3(0, 0, 30)));
        sim.Run(trip, 1);
        Assert.True(trip.Retarget(new Vector3(2, 0, 32), 1f));
        sim.Run(trip, 0.5);
        Assert.All(sim.Orders.Skip(5), o => Assert.True(o.Move));
        trip.Planned(Walk(sim.At, new Vector3(2, 0, 32)), sim.T);
        sim.Run(trip, 0.5);
        Assert.All(sim.Orders.Skip(5), o => Assert.True(o.Move));
        sim.Run(trip, 20);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.True(Vector3.Distance(sim.At, new Vector3(2, 0, 32)) <= 1f, $"stopped at {sim.At}");
    }

    [Fact]
    public void ANewGoalIsNotTakenWhileTheWayIsStillBeingWorkedOut()
    {
        var trip = new Trip(Request(new Vector3(0, 0, 30)), 1, null);
        trip.Begin(0);
        Assert.False(trip.Retarget(new Vector3(2, 0, 32), 1f));
    }

    [Fact]
    public void AFlightFoundAgainAfterAStepAsideMountsFirst()
    {
        var sim = new Sim { WallAtZ = 10 };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true), Walk(Vector3.Zero, new Vector3(0, 0, 200)));
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        trip.Planned(Flight(mountFirst: true), sim.T);
        Assert.Equal(TripPhase.Mount, trip.Phase);
    }

    [Fact]
    public void AReplanAfterGettingStuckChoosesAfreshWhileAMapChangeKeepsTheKind()
    {
        static TripPlan As(TripPlan plan, RouteKind kind) => plan with { Candidates = [new RouteCandidate(kind, 10, default)], Chosen = 0 };
        var sim = new Sim { WallAtZ = 10 };
        var trip = new Trip(Request(new Vector3(0, 0, 200)), seed: 3, openAhead: null);
        trip.Planned(As(Walk(Vector3.Zero, new Vector3(0, 0, 200)), RouteKind.Ground), sim.T);
        Assert.Equal(RouteKind.Ground, trip.Variation.Keep);
        sim.Run(trip, 20, t => t.Phase == TripPhase.Replanning);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        // Being stuck is evidence against the way taken: the best way now, with the same seed.
        Assert.Null(trip.Variation.Keep);
        Assert.True(trip.Variation.TakeBest);
        Assert.Equal(3, trip.Variation.Seed);
        trip.Planned(As(Walk(sim.At, new Vector3(5, 0, 200)), RouteKind.Links), sim.T);
        Assert.Equal(RouteKind.Links, trip.Variation.Keep);
        Assert.False(trip.Variation.TakeBest);
        // A re-plan for a map change keeps the kind the trip took.
        Assert.True(trip.MapChanged(sim.T));
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Equal(RouteKind.Links, trip.Variation.Keep);
        Assert.False(trip.Variation.TakeBest);
    }

    [Fact]
    public void InExactModeEachRetryStepsAsideToTheOtherSide()
    {
        static float Aside(int before, out int after)
        {
            var sim = new Sim { WallAtZ = 10 };
            var trip = new Trip(Request(new Vector3(0, 0, 200)), seed: 3, openAhead: null, exact: true, asidesBefore: before);
            trip.Planned(Walk(Vector3.Zero, new Vector3(0, 0, 200)), sim.T);
            sim.Run(trip, 20, t => t.Phase == TripPhase.StepAside);
            Assert.Equal(TripPhase.StepAside, trip.Phase);
            var start = sim.At;
            sim.Run(trip, 0.8);
            after = trip.Asides;
            return sim.At.X - start.X;
        }
        var first = Aside(0, out var one);
        var second = Aside(one, out var two);
        var third = Aside(two, out _);
        Assert.True(MathF.Abs(first) > 0.5f && MathF.Abs(second) > 0.5f, $"{first}, {second}");
        Assert.NotEqual(MathF.Sign(first), MathF.Sign(second));
        Assert.Equal(MathF.Sign(first), MathF.Sign(third));
    }

    [Fact]
    public void AFailureCanBeMarkedAsOneToTryAgain()
    {
        var trip = new Trip(Request(new Vector3(0, 0, 30)), 1, null);
        trip.Begin(0);
        trip.Planned(TripPlan.Fail("The map round there is still being built.", retryable: true), 0);
        Assert.True(trip.FailureRetryable);
        var other = new Trip(Request(new Vector3(0, 0, 30)), 1, null);
        other.Begin(0);
        other.Planned(TripPlan.Fail("No way there."), 0);
        Assert.False(other.FailureRetryable);
    }
    /// <summary>
    /// The innkeeper behind a counter (New Gridania, 2026-11-30): the goal itself is out of reach and the way ends on the
    /// floor nearest it, 2 yalms from where the character stands. The trip walks there, not "arrived" at once.
    /// </summary>
    [Fact]
    public void AGoalOutOfReachIsWalkedToTheNearestFloorAndTheGapIsSaid()
    {
        var start = new Vector3(28, -8, 100);
        var end = new Vector3(26, -8, 100);
        var goal = new Vector3(24, -8, 100);
        for (var seed = 0; seed < 12; seed++)
        {
            var sim = new Sim { At = start };
            var trip = new Trip(new TripRequest(start, goal, 2.5f, false, false, false, false, false), seed, null);
            trip.Planned(Walk(start, end), sim.T);
            Assert.Equal(TripPhase.Walk, trip.Phase);
            sim.Run(trip, 10);
            Assert.Equal(TripPhase.Done, trip.Phase);
            // At the way's end, or within the range of the goal itself on the way there: never 4 yalms off where it began.
            Assert.True(Vector3.Distance(sim.At, end) <= 0.6f || Vector3.Distance(sim.At, goal) <= 2.5f, $"seed {seed}: stopped at {sim.At}");
            // 2 yalms off with a range of 2.5: within the trip's reach, so not short.
            Assert.Equal(0f, trip.ShortBy);
        }
    }

    [Fact]
    public void AGoalBeyondTheTripsReachIsWalkedToTheWaysEndAndSaidToBeShort()
    {
        var sim = new Sim { At = new Vector3(30, 0, 0) };
        var end = new Vector3(26, 0, 0);
        var trip = new Trip(new TripRequest(sim.At, new Vector3(22, 0, 0), 1f, false, false, false, false, false), 3, null);
        trip.Planned(Walk(sim.At, end), sim.T);
        sim.Run(trip, 10);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.True(Vector3.Distance(sim.At, end) <= 0.6f, $"stopped at {sim.At}");
        Assert.InRange(trip.ShortBy, 3.9f, 4.1f);
    }

    [Fact]
    public void ANewGoalIsNotSaidToBeShortUntilItsWayIsThere()
    {
        var sim = new Sim { At = new Vector3(30, 0, 0) };
        var trip = new Trip(new TripRequest(sim.At, new Vector3(22, 0, 0), 1f, false, false, false, false, false), 3, null);
        trip.Planned(Walk(sim.At, new Vector3(26, 0, 0)), sim.T);
        Assert.True(trip.ShortBy > 3);
        sim.Run(trip, 0.2);
        Assert.True(trip.Retarget(new Vector3(30, 0, 10), 1f));
        Assert.Equal(0f, trip.ShortBy);
    }

    [Fact]
    public void AFlightThatLandsBesideTheGoalIsNotShort()
    {
        var goal = new Vector3(0, 0, 100);
        var leg = new TripLeg(LegKind.Fly, new[] { Vector3.Zero, new Vector3(0, 20, 50), new Vector3(0, 1, 99) }, AirMode.Fly, Land: true);
        var trip = new Trip(new TripRequest(Vector3.Zero, goal, 1f, true, true, true, false, false), 3, null);
        trip.Planned(new TripPlan(new[] { leg }, false, "", null), 0);
        Assert.Equal(0f, trip.ShortBy);
    }

    [Fact]
    public void AGoalWithinReachIsNotShort()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 0, 30), range: 2.5f), Walk(Vector3.Zero, new Vector3(0, 0, 30)));
        sim.Run(trip, 20);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(0f, trip.ShortBy);
    }

    /// <summary>A way that ends beside the goal (within its range) still stops within the range of the goal itself.</summary>
    [Fact]
    public void AWayEndingBesideTheGoalStopsWithinTheRangeOfTheGoal()
    {
        for (var seed = 0; seed < 12; seed++)
        {
            var sim = new Sim();
            var goal = new Vector3(0, 0, 31.5f);
            var trip = new Trip(new TripRequest(Vector3.Zero, goal, 2.5f, false, false, false, false, false), seed, null);
            trip.Planned(Walk(Vector3.Zero, new Vector3(0, 0, 30)), 0);
            sim.Run(trip, 20);
            Assert.Equal(TripPhase.Done, trip.Phase);
            Assert.True(Vector3.Distance(sim.At, goal) <= 2.5f, $"seed {seed}: stopped at {sim.At}");
        }
    }

    // ---- Links ----

    [Theory]
    [InlineData(3.5f, false)]
    [InlineData(3f, false)]
    [InlineData(9f, true)]
    public void SolutionNinePadStartsBeforeTheWalkReachesItsCentre(float distance, bool missedRide)
    {
        var pad = Assert.Single(ZoneLinks.Of(new LinkTable([], []), 1186), p => p.Id == 10611851);
        var sim = new Sim { At = pad.From - Vector3.UnitX * 10 };
        var goal = pad.To + Vector3.UnitX * 10;
        var trip = Started(sim, Request(goal), new TripPlan([
            new TripLeg(LegKind.Walk, [sim.At, pad.From]), TripLeg.Taking(pad),
            new TripLeg(LegKind.Walk, [pad.To, goal])], false, "", null));
        Assert.True(sim.Step(trip).Move);
        sim.At = pad.From - Vector3.UnitX * distance;
        var step = sim.Step(trip);
        if (distance > 3.2f)
        {
            sim.At = missedRide ? pad.To + new Vector3(3, 3, 0) : pad.From + Vector3.UnitY * 4;
            step = sim.Step(trip);
        }
        Assert.False(step.Move);
        Assert.Equal(TripPhase.Link, trip.Phase);
        sim.At = pad.To;
        Assert.Same(pad, sim.Step(trip).Take);
        trip.LinkTaken(sim.T, sim.At);
        sim.Run(trip, 10);
        Assert.Equal(TripPhase.Done, trip.Phase);
    }

    [Theory]
    [InlineData(10611851u, 3.4f, 3.1f)]
    [InlineData(10611868u, 1.7f, 1.4f)] // its trigger reaches 1.9 yalms from the centre: 3.2 away nothing would happen
    public void AtASolutionNinePadTheWalkGoesOnUntilItIsInsideTheTrigger(uint id, float outside, float inside)
    {
        var pad = Assert.Single(ZoneLinks.Of(new LinkTable([], []), 1186), p => p.Id == id);
        var sim = new Sim { At = pad.From - Vector3.UnitX * 10 };
        var goal = pad.To + Vector3.UnitX * 10;
        var trip = Started(sim, Request(goal), new TripPlan([
            new TripLeg(LegKind.Walk, [sim.At, pad.From]), TripLeg.Taking(pad),
            new TripLeg(LegKind.Walk, [pad.To, goal])], false, "", null));
        Assert.True(sim.Step(trip).Move);
        sim.At = pad.From - Vector3.UnitX * outside;
        Assert.True(sim.Step(trip).Move);
        sim.At = pad.From - Vector3.UnitX * inside;
        Assert.False(sim.Step(trip).Move);
        Assert.Equal(TripPhase.Link, trip.Phase);
    }

    private static readonly NavLink Lift = new(131092, 128, LinkTableKind.Lift, new LinkHolder(LinkTrigger.Npc, 1003597), new Vector3(0, 0, 10), new Vector3(0, 90, 10),
        131092, 0, 0, 0, Array.Empty<uint>(), false, 0, false, 0, "");

    /// <summary>Walk to the lift, ride it, walk on at the top.</summary>
    private static TripPlan ByLift(bool mountFirst = false)
        => new(new[]
        {
            new TripLeg(LegKind.Walk, new[] { Vector3.Zero, new Vector3(0, 0, 10) }),
            TripLeg.Taking(Lift),
            new TripLeg(LegKind.Walk, new[] { new Vector3(0, 90, 10), new Vector3(0, 90, 30) }),
        }, mountFirst, "", null);

    [Fact]
    public void AtALinkTheTripStandsStillAndAsksForItToBeTakenThenWalksOnFromItsFarEnd()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        Assert.Equal(TripPhase.Link, trip.Phase);
        var o = sim.Step(trip);
        Assert.False(o.Move);
        Assert.Same(Lift, o.Take);
        // Taking it takes a while (a talk, a ride): the trip waits, its clocks with it.
        sim.Run(trip, 30, t => t.Over);
        Assert.Equal(TripPhase.Link, trip.Phase);

        sim.At = new Vector3(0, 90, 10);
        trip.LinkTaken(sim.T);
        Assert.Equal(TripPhase.Walk, trip.Phase);
        sim.Run(trip, 20);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.True(Vector3.Distance(sim.At, new Vector3(0, 90, 30)) <= 1f, $"stopped at {sim.At}");
    }

    [Fact]
    public void ALinkIsTakenOnFootTheMountSentAwayFirst()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift(mountFirst: true));
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        Assert.True(sim.Mounted);
        var o = sim.Step(trip);
        Assert.Equal(TripPress.Dismount, o.Press);
        Assert.Null(o.Take);
        sim.Mounted = false;
        sim.Step(trip);
        Assert.Same(Lift, sim.Step(trip).Take);
    }

    [Fact]
    public void A_link_waits_until_getting_off_the_mount_has_finished()
    {
        // Seen at a cosmoliner: the mount flag went before the getting-off had finished, and the holder said no to the talk.
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift(mountFirst: true));
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        sim.Step(trip);
        sim.Mounted = false;
        for (var i = 0; i < 10; i++) Assert.Null(trip.Tick(sim.Sense() with { Time = sim.T += 0.05, Busy = true }).Take);
        Assert.Same(Lift, trip.Tick(sim.Sense() with { Time = sim.T += 0.05 }).Take);
    }

    [Fact]
    public void A_link_stops_waiting_for_a_busy_character_after_a_while()
    {
        // A cast that goes on and on (the player's, another plugin's) doesn't keep the character at the link for minutes:
        // the link is handed over and the take deals with the holder's answer.
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        TripOrder o = default;
        for (var i = 0; i < 400 && o.Take == null; i++) o = trip.Tick(sim.Sense() with { Time = sim.T += 0.05, Busy = true });
        Assert.Same(Lift, o.Take);
        Assert.InRange(sim.T, 0, 30);
    }

    [Fact]
    public void A_link_already_handed_over_stays_handed_over_through_a_busy_frame()
    {
        // Busy after the talk (a cast, a mount flag during the ride) must not drop the take under way: a new one starts over.
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        Assert.Same(Lift, trip.Tick(sim.Sense() with { Time = sim.T += 0.05 }).Take);
        Assert.Same(Lift, trip.Tick(sim.Sense() with { Time = sim.T += 0.05, Busy = true }).Take);
    }

    [Fact]
    public void ALinkThatFailsAsksOnceForAWayWithoutItThenTheReasonEndsTheTrip()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        trip.LinkFailed("The lift's attendant isn't there.", sim.T);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Contains(sim.Orders.Concat(new[] { sim.Step(trip) }), o => o.Replan);

        trip.Planned(ByLift(), sim.T);
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        trip.LinkFailed("The lift's attendant isn't there.", sim.T);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Equal("The lift's attendant isn't there.", trip.Failure);
    }

    [Fact]
    public void ATripThatEndsOverAFailedLinkSaysSoAndOneThatFoundAnotherWayFirstDoesNot()
    {
        var sim = new Sim();
        var noWay = new TripPlan([], false, "", "No way there.") { MapAnswer = true };
        Trip AtTheLift()
        {
            sim = new Sim();
            var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
            sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
            return trip;
        }

        var lost = AtTheLift();
        lost.LinkFailed("The lift opened nothing.", sim.T);
        lost.Planned(noWay, sim.T);
        Assert.Equal((TripPhase.Failed, true), (lost.Phase, lost.FailedAtLink));

        var refused = AtTheLift();
        refused.LinkFailed("The lift's menu has no such entry.", sim.T, bad: false);
        Assert.Equal((TripPhase.Failed, true), (refused.Phase, refused.FailedAtLink));

        var round = AtTheLift();
        round.LinkFailed("The lift opened nothing.", sim.T);
        round.Planned(Walk(sim.At, new Vector3(0, 0, 60)), sim.T);
        Assert.False(round.FailedAtLink);
    }

    [Fact]
    public void ALongWayRoundAfterAFailedLinkGetsTheTimeItsOwnLengthNeeds()
    {
        // The first way is short (a few steps to the lift, a few from it), the way without the lift is 600 yalms on foot.
        var goal = new Vector3(0, 0, 30);
        var sim = new Sim();
        var trip = Started(sim, Request(goal), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        trip.LinkFailed("The lift's attendant isn't there.", sim.T);
        sim.Step(trip);
        trip.Planned(Walk(sim.At, new Vector3(300, 0, 10), new Vector3(300, 0, 30), goal), sim.T);
        sim.Run(trip, 200);
        Assert.True(trip.Phase == TripPhase.Done, $"{trip.Failure} Stopped at {sim.At}.");
    }

    [Fact]
    public void A_new_route_after_a_failed_link_does_not_inherit_the_map_change()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        trip.MapChanged(sim.T);
        trip.LinkFailed("Lift unavailable.", sim.T);
        sim.Step(trip);
        trip.Planned(ByLift(), sim.T);
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        trip.LinkTaken(sim.T);
        Assert.Equal(TripPhase.Walk, trip.Phase);
    }

    [Fact]
    public void ASlowTakeWithinItsOwnBoundsIsWaitedForAndTheTripGoesOn()
    {
        // Another question left up, the whole take's own time, a scene at the far end: all of it the take's to bound.
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        sim.Run(trip, LinkTake.Longest - 1);
        Assert.Equal(TripPhase.Link, trip.Phase);
        sim.At = Lift.To;
        trip.LinkTaken(sim.T, sim.At);
        Assert.Equal(TripPhase.Walk, trip.Phase);
    }

    [Fact]
    public void The_trip_accepts_a_take_using_both_scene_allowances()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        Assert.Same(Lift, sim.Step(trip).Take);
        var take = new LinkTake(Lift, sim.T, sim.At);
        var scene = new LinkSense(sim.T, sim.At, false, true, true, LinkWindow.None, false, false, false);
        Assert.Equal(LinkStep.Wait, take.Tick(scene));
        sim.T += LinkTake.SceneWait;
        sim.At = Lift.To;
        Assert.Equal(LinkStep.Wait, take.Tick(scene with { Time = sim.T, Position = sim.At, Occupied = true }));
        sim.T += LinkTake.SceneWait;
        Assert.Same(Lift, sim.Step(trip).Take);
        Assert.True(take.Tick(scene with { Time = sim.T, Position = sim.At }).Done);
        trip.LinkTaken(sim.T, sim.At);
        Assert.Equal(TripPhase.Walk, trip.Phase);
    }

    [Fact]
    public void TakingALinkIsBounded()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        sim.Run(trip, Trip.LinkLimit.TotalSeconds + 5);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("lift", trip.Failure);
    }

    [Fact]
    public void ALinksFarEndCountsForNothingInTheTimeLimit()
    {
        var far = Lift with { To = new Vector3(0, 0, 5000) };
        var trip = new Trip(Request(new Vector3(0, 0, 5010)), seed: 3, openAhead: null);
        trip.Planned(new TripPlan(new[] { TripLeg.Taking(far), new TripLeg(LegKind.Walk, new[] { far.To, new Vector3(0, 0, 5010) }) }, false, "", null), 0);
        // Its own time is bounded on its own (LinkLimit) and held out of the trip's.
        Assert.InRange(trip.TimeLimit, 30, 100);
    }

    [Fact]
    public void PutDownAwayFromWhereTheWayGoesOnTheRestIsWorkedOutAgain()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        sim.At = new Vector3(25, 90, 10);
        trip.LinkTaken(sim.T, sim.At);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.True(sim.Step(trip).Replan);
    }

    [Fact]
    public void ALinkInterruptedByAFightEndsTheTripAsOneToTryAgainWithoutANewWay()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        trip.LinkFailed("A fight started at the lift; it wasn't taken.", sim.T, bad: false, retryable: true);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.True(trip.FailureRetryable);
    }

    [Fact]
    public void PutDownAwayFromTheWayIsWorkedOutAgainTwiceAtMost()
    {
        var sim = new Sim();
        var trip = Started(sim, Request(new Vector3(0, 90, 30)), ByLift());
        for (var i = 0; i < 2; i++)
        {
            sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
            sim.At = new Vector3(25, 90, 10);
            trip.LinkTaken(sim.T, sim.At);
            Assert.Equal(TripPhase.Replanning, trip.Phase);
            sim.Step(trip);
            sim.At = Vector3.Zero;
            trip.Planned(ByLift(), sim.T);
        }
        sim.Run(trip, 20, t => t.Phase == TripPhase.Link);
        sim.At = new Vector3(25, 90, 10);
        trip.LinkTaken(sim.T, sim.At);
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("away from the way", trip.Failure);
    }

    [Fact]
    public void A_cruise_retarget_returning_on_an_older_map_keeps_the_landing_replan()
    {
        var landing = new Vector3(0, 0, 120);
        var goal = landing + Vector3.UnitX * 5;
        var sim = new Sim { Mounted = true, Flying = true, At = new(0, 20, 0), Speed = 15f };
        var trip = Started(sim, Request(landing, mayFly: true, mounted: true) with { From = sim.At, Flying = true },
            LevelThenDown(landing));
        sim.Run(trip, 2, t => t.Phase == TripPhase.Cruise);
        Assert.True(trip.Retarget(goal, 1));
        sim.Run(trip, 60, t => t.Phase == TripPhase.Land);
        Assert.Equal(TripPhase.Land, trip.Phase);
        Assert.True(trip.MapChanged(sim.T));

        trip.Planned(Walk(landing, goal), sim.T);
        Assert.Equal(TripPhase.Land, trip.Phase);
        sim.Run(trip, 20, _ => sim.Orders[^1].Replan);
        Assert.False(sim.Flying);
        Assert.True(sim.Orders[^1].Replan);
        trip.Planned(Walk(sim.At, goal), sim.T);
        sim.Run(trip, 10);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Single(sim.Orders, order => order.Replan);
    }

    [Fact]
    public void AMapChangeDuringTheTakeOffHopIsReplannedOnceTheMountFlies()
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 1, 200), mayFly: true, mounted: true), Chosen(Flight(mountFirst: false), RouteKind.Flight));
        sim.Run(trip, 5, _ => sim.Presses.Contains(TripPress.Jump));
        Assert.Equal(TripPhase.TakeOff, trip.Phase);

        // Asked now, the new way would be worked out as if on the ground, but the mount is already lifting off.
        Assert.True(trip.MapChanged(sim.T));
        Assert.Equal(TripPhase.TakeOff, trip.Phase);
        sim.Run(trip, 5, t => t.Phase != TripPhase.TakeOff);
        Assert.True(sim.Flying);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Contains("ground on the way changed", trip.Note);
        // A map change is no evidence against the way: the kind is kept.
        Assert.Equal(RouteKind.Flight, trip.Variation.Keep);
        Assert.False(trip.Variation.TakeBest);
    }

    private static TripPlan Chosen(TripPlan plan, RouteKind kind) => plan with { Candidates = [new RouteCandidate(kind, 10, default)], Chosen = 0 };

    [Fact]
    public void AMapChangeHeldOverAHopThatDoesNotFlyIsReplannedFromTheGround()
    {
        var sim = new Sim { Mounted = true, TakeOffWorks = false };
        var trip = Started(sim, Request(new Vector3(0, 1, 200), mayFly: true, mounted: true), Flight(mountFirst: false));
        sim.Run(trip, 5, _ => sim.Presses.Contains(TripPress.Jump));
        Assert.True(trip.MapChanged(sim.T));
        sim.Run(trip, 10, t => t.Phase != TripPhase.TakeOff);
        Assert.False(sim.Flying);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.Contains("ground on the way changed", trip.Note);
        Assert.Single(sim.Presses, p => p == TripPress.Jump);
    }

    [Fact]
    public void AMapChangeInTheTakeOffBeforeTheJumpIsReplannedAtOnce()
    {
        var sim = new Sim { Mounted = true };
        var trip = Started(sim, Request(new Vector3(0, 1, 200), mayFly: true, mounted: true), Flight(mountFirst: false));
        Assert.Equal(TripPhase.TakeOff, trip.Phase);
        Assert.True(trip.MapChanged(sim.T));
        Assert.Equal(TripPhase.Replanning, trip.Phase);
    }

    private static (Trip Trip, Sim Sim) WalkingInTheAir()
    {
        var sim = new Sim { Mounted = true, Flying = true, At = new Vector3(0, 20, 0), Speed = 15f };
        var trip = Started(sim, Request(new Vector3(0, 0, 200), mayFly: true, mounted: true) with { From = sim.At, Flying = true },
            Chosen(Walk(sim.At, new Vector3(0, 0, 100), new Vector3(0, 0, 200)), RouteKind.Ground));
        return (trip, sim);
    }

    [Fact]
    public void AWalkLegFollowedWhileTheMountFliesIsReplannedFromTheAirWithinASecondOrSo()
    {
        var (trip, sim) = WalkingInTheAir();
        var start = sim.T;
        sim.Run(trip, 5, t => t.Phase == TripPhase.Replanning);
        Assert.Equal(TripPhase.Replanning, trip.Phase);
        Assert.InRange(sim.T - start, 0.9, 1.5);
        // Being in the air is no evidence against the way: the kind is kept.
        Assert.Equal(RouteKind.Ground, trip.Variation.Keep);
        Assert.False(trip.Variation.TakeBest);
    }

    [Fact]
    public void WalkLegsThatKeepComingBackWhileTheMountFliesEndTheTrip()
    {
        var (trip, sim) = WalkingInTheAir();
        for (var i = 0; i < 6 && !trip.Over; i++)
        {
            sim.Run(trip, 5, t => t.Phase == TripPhase.Replanning);
            if (trip.Over) break;
            Assert.Equal(TripPhase.Replanning, trip.Phase);
            trip.Planned(Walk(sim.At, new Vector3(0, 0, 100), new Vector3(0, 0, 200)), sim.T);
        }
        Assert.Equal(TripPhase.Failed, trip.Phase);
        Assert.Contains("kept flying while a walking route was followed", trip.Failure);
    }

    [Fact]
    public void WalkLegsInTheAirAtSeparateMomentsOfALongTripDoNotEndIt()
    {
        // Each time the walk is followed on the ground for a while in between: the re-plans from the air count only in a row.
        var (trip, sim) = WalkingInTheAir();
        for (var i = 0; i < 5; i++)
        {
            sim.Run(trip, 5, t => t.Phase == TripPhase.Replanning);
            Assert.Equal(TripPhase.Replanning, trip.Phase);
            (sim.Flying, sim.At.Y) = (false, 0);
            trip.Planned(Walk(sim.At, new Vector3(0, 0, 400)), sim.T);
            sim.Run(trip, 0.5);
            Assert.Equal(TripPhase.Walk, trip.Phase);
            (sim.Flying, sim.At.Y) = (true, 20);
            trip.Planned(Walk(sim.At, new Vector3(0, 0, 400)), sim.T);
        }
        Assert.False(trip.Over, trip.Failure);
    }

}
