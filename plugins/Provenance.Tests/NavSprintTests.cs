using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Sprint on long walks: pressed once, on foot, when the game says it is ready, no mount is coming and at least 50 yalms of walking
/// remain (not counting the last 10 of an exact end); never in a fight or swimming; a refused press is tried again a bounded number of
/// times, never in a loop. The time model counts it for as long as it lasts, and the speed book never takes a sprinting stretch.
/// </summary>
public class NavSprintTests
{
    private const double Frame = 1 / 30.0;

    /// <summary>A character that does what it is told, with Sprint: ready until pressed, then 20 seconds at 7.8 y/s on foot.</summary>
    private sealed class Sim
    {
        public double T;
        public Vector3 At;
        public float Facing;
        public bool Mounted, InCombat, Swimming, SprintReady = true, Sprinting, Jogging;
        /// <summary>The game takes the press (false: it says no every time, though it said Sprint was ready).</summary>
        public bool SprintWorks = true;
        public double SprintUntil;
        public readonly List<(double At, TripPress Press)> Presses = new();
        public float Walked;

        public TripSense Sense() => new(T, At, Facing, Mounted, Flying: false, Diving: false, Busy: false, InCombat: InCombat,
            Swimming: Swimming, SprintReady: SprintReady, Sprinting: Sprinting, Jogging: Jogging);

        public void Step(Trip trip)
        {
            var o = trip.Tick(Sense());
            if (o.Press != TripPress.None) Presses.Add((T, o.Press));
            if (o.Press == TripPress.Sprint && SprintWorks && SprintReady)
            {
                Sprinting = true;
                SprintReady = false;
                SprintUntil = T + 20;
            }
            if (Sprinting && T >= SprintUntil) Sprinting = false;
            if (o.Move)
            {
                var dir = Heading.Direction(o.Heading);
                var speed = Mounted ? 12f : Sprinting ? 7.8f : 6f;
                var step = new Vector3(dir.X, 0, dir.Z) * (speed * (float)Frame);
                At += step;
                Walked += step.Length();
                Facing = o.Heading;
            }
            T += Frame;
        }

        public void Run(Trip trip, double seconds, Func<Sim, bool>? until = null)
        {
            for (var end = T + seconds; T < end && !trip.Over;)
            {
                Step(trip);
                if (until?.Invoke(this) == true) return;
            }
        }

        public int Sprints => Presses.Count(p => p.Press == TripPress.Sprint);
    }

    private static TripRequest OnFoot(Vector3 to, float range = 1f)
        => new(Vector3.Zero, to, range, MayFly: false, MayMount: false, Mounted: false, Flying: false, Diving: false);

    private static TripPlan Walk(params Vector3[] points) => new([new TripLeg(LegKind.Walk, points)], false, "", null);

    private static Trip Started(TripRequest r, TripPlan plan, bool exact = false)
    {
        var trip = new Trip(r, seed: 3, openAhead: null, exact: exact);
        trip.Planned(plan, 0);
        return trip;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALongWalkOnFootPressesSprintOnceAndGetsThereSooner(bool exact)
    {
        var goal = new Vector3(0, 0, 120);
        var sim = new Sim();
        var trip = Started(OnFoot(goal), Walk(Vector3.Zero, new Vector3(0, 0, 60), goal), exact);

        sim.Run(trip, 60);

        Assert.Equal(TripPhase.Done, trip.Phase);
        // Once, at the start of the walk (behaviour, not variation: exact mode too).
        Assert.Equal(1, sim.Sprints);
        Assert.True(sim.Presses[0].At < 0.2, $"pressed at {sim.Presses[0].At:0.00} s");
        // 120 yalms at 7.8 instead of 6: about 15.4 s, not 20.
        Assert.InRange(sim.T, 14.5, 17);
    }

    [Fact]
    public void AWalkUnderFiftyYalmsDoesNotSprint()
    {
        var sim = new Sim();
        var trip = Started(OnFoot(new Vector3(0, 0, 45)), Walk(Vector3.Zero, new Vector3(0, 0, 45)));
        sim.Run(trip, 30);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(0, sim.Sprints);
    }

    [Fact]
    public void AWalkThatEndsInAFlightDoesNotSprint()
    {
        // 80 yalms to where the mount is called and takes off: the mount is coming.
        var takeOff = new Vector3(0, 0, 80);
        var plan = new TripPlan([
            new TripLeg(LegKind.Walk, [Vector3.Zero, takeOff]),
            new TripLeg(LegKind.Fly, [takeOff, new Vector3(0, 20, 120), new Vector3(0, 1, 300)], AirMode.Fly, Land: true),
        ], false, "", null);
        var sim = new Sim();
        var trip = Started(OnFoot(new Vector3(0, 0, 300)) with { MayFly = true, MayMount = true }, plan);
        sim.Run(trip, 20, s => s.Walked > 70);
        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.Equal(0, sim.Sprints);
    }

    [Theory]
    [InlineData(220, 1)]
    [InlineData(150, 0)] // it would still run at the exit, and nobody knows yet whether a jump follows there
    public void AWalkOutWithoutTheMountSprintsOnceTheFightIsOver(float way, int sprints)
    {
        // No mount in a fight: the way out is walked, and the flight from there is off.
        var exit = new Vector3(0, 0, way);
        var plan = new TripPlan([
            new TripLeg(LegKind.Walk, [Vector3.Zero, exit]),
            new TripLeg(LegKind.Fly, [exit, new Vector3(0, 20, 200), new Vector3(0, 1, 400)], AirMode.Fly, Land: true),
        ], true, "", null);
        var sim = new Sim { InCombat = true };
        var trip = Started(OnFoot(new Vector3(0, 0, 400)) with { MayFly = true, MayMount = true }, plan);
        sim.Run(trip, 20, s => s.Walked > 20);
        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.Equal(0, sim.Sprints);
        sim.InCombat = false;
        sim.Run(trip, 20, s => s.Walked > 100);
        Assert.Equal(sprints, sim.Sprints);
    }

    [Fact]
    public void AnExactEndKeepsItsLastTenYalmsOutOfTheWalkingThatCounts()
    {
        // 55 yalms: enough to sprint to an ordinary end, not to a measured standing position (45 count before its last 10).
        var stand = new Vector3(0, 0, 55);
        var exact = new Sim();
        var precise = Started(OnFoot(stand, 0.3f) with { PreciseEnd = true }, Walk(Vector3.Zero, stand));
        exact.Run(precise, 30);
        Assert.Equal(TripPhase.Done, precise.Phase);
        Assert.Equal(0, exact.Sprints);

        var ordinary = new Sim();
        var trip = Started(OnFoot(stand), Walk(Vector3.Zero, stand));
        ordinary.Run(trip, 30);
        Assert.Equal(1, ordinary.Sprints);
    }

    [Fact]
    public void SprintComingReadyNearAnExactEndIsNotPressed()
    {
        // Ready only once 50 of the 65 yalms are walked: within the last 15, never pressed on the way to the standing position.
        var stand = new Vector3(0, 0, 65);
        var sim = new Sim { SprintReady = false };
        var trip = Started(OnFoot(stand, 0.3f) with { PreciseEnd = true }, Walk(Vector3.Zero, stand));
        sim.Run(trip, 30, s => s.Walked > 50);
        sim.SprintReady = true;
        sim.Run(trip, 30);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(0, sim.Sprints);
    }

    private static TripLeg Leap(Vector3 from, Vector3 to, LinkKind kind = LinkKind.Jump)
    {
        var link = new GroundLink(from, to, kind, false, 37);
        return new TripLeg(LegKind.Crossing, [link.From, link.To], Crossing: link);
    }

    [Fact]
    public void AJumpWithinSprintsReachIsNeverSprintedInto()
    {
        // 100 yalms to a jump: Sprint (156 yalms) would still run at the jump, whose arc is checked at running speed.
        var edge = new Vector3(0, 0, 100);
        var far = new Vector3(0, 0, 104);
        var plan = new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, edge]), Leap(edge, far), new TripLeg(LegKind.Walk, [far, new Vector3(0, 0, 164)])],
            false, "", null);
        var sim = new Sim();
        var trip = Started(OnFoot(new Vector3(0, 0, 164)), plan);
        sim.Run(trip, 30, s => s.Walked > 95);
        Assert.Equal(TripPhase.Walk, trip.Phase);
        Assert.Equal(0, sim.Sprints);

        // 200 yalms to it: Sprint runs out 44 yalms before the jump, so it is pressed.
        var further = new Vector3(0, 0, 200);
        var beyond = new Vector3(0, 0, 204);
        var longWay = new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, further]), Leap(further, beyond), new TripLeg(LegKind.Walk, [beyond, new Vector3(0, 0, 264)])],
            false, "", null);
        var early = new Sim();
        var second = Started(OnFoot(new Vector3(0, 0, 264)), longWay);
        early.Run(second, 2);
        Assert.Equal(1, early.Sprints);
    }

    [Fact]
    public void AWalkOffALedgeWithinSprintsReachIsNeverSprintedInto()
    {
        // A roof's edge 80 yalms on: the drop's corner is the walk's second.
        var walk = new TripLeg(LegKind.Walk, [Vector3.Zero, new Vector3(0, 0, 80), new Vector3(0, -2, 82), new Vector3(0, -2, 160)], Drop: 1);
        var sim = new Sim();
        var trip = Started(OnFoot(new Vector3(0, -2, 160)), new TripPlan([walk], false, "", null));
        sim.Run(trip, 30, s => s.Walked > 75);
        Assert.Equal(0, sim.Sprints);
    }

    [Theory]
    [InlineData(100f, 0)]
    [InlineData(200f, 1)]
    public void AnExactEndIsSprintedTowardsOnlyWhenSprintRunsOutBeforeIt(float yalms, int presses)
    {
        // Sprint must have run out before the standing position: its reach and the last 10 yalms.
        var stand = new Vector3(0, 0, yalms);
        var sim = new Sim();
        var trip = Started(OnFoot(stand, 0.3f) with { PreciseEnd = true }, Walk(Vector3.Zero, stand));
        sim.Run(trip, 60);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(presses, sim.Sprints);
    }

    [Fact]
    public void AWalkOutWithARideToFollowIsNotSprinted()
    {
        var goal = new Vector3(0, 0, 150);
        var sim = new Sim();
        var trip = Started(OnFoot(goal) with { RideFollows = true }, Walk(Vector3.Zero, goal));
        sim.Run(trip, 40);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(0, sim.Sprints);
    }

    [Theory]
    [InlineData("not ready (its recast is running)")]
    [InlineData("in a fight")]
    [InlineData("swimming")]
    [InlineData("already sprinting")]
    public void SprintIsNotPressedWhenItCantOrNeedntBe(string why)
    {
        var sim = why switch
        {
            "not ready (its recast is running)" => new Sim { SprintReady = false },
            "in a fight" => new Sim { InCombat = true },
            "swimming" => new Sim { Swimming = true },
            _ => new Sim { Sprinting = true, SprintUntil = 100 },
        };
        var goal = new Vector3(0, 0, 100);
        var trip = Started(OnFoot(goal), Walk(Vector3.Zero, goal));
        sim.Run(trip, 40);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.True(sim.Sprints == 0, $"{why}: pressed {sim.Sprints} times");
    }

    [Fact]
    public void OnTheMountSprintIsNotPressed()
    {
        var goal = new Vector3(0, 0, 150);
        var sim = new Sim { Mounted = true };
        var trip = Started(OnFoot(goal) with { Mounted = true, MayMount = true }, Walk(Vector3.Zero, goal));
        sim.Run(trip, 40);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(0, sim.Sprints);
    }

    [Fact]
    public void ARefusedPressIsTriedAgainOnceNotInALoop()
    {
        var goal = new Vector3(0, 0, 150);
        var sim = new Sim { SprintWorks = false };
        var trip = Started(OnFoot(goal), Walk(Vector3.Zero, goal));
        sim.Run(trip, 40);
        Assert.Equal(TripPhase.Done, trip.Phase);
        var sprints = sim.Presses.Where(p => p.Press == TripPress.Sprint).Select(p => p.At).ToList();
        Assert.Equal(2, sprints.Count);
        Assert.True(sprints[1] - sprints[0] >= 1, $"pressed again after {sprints[1] - sprints[0]:0.00} s");
    }

    [Fact]
    public void AfterALinkTheWalkOnIsAStretchOfItsOwn()
    {
        // 70 yalms, a lift, 70 more: Sprint is ready again at the far end (another stretch), so it is pressed there too.
        var holder = new Vector3(0, 0, 70);
        var far = new Vector3(0, 40, 70);
        var goal = new Vector3(0, 40, 140);
        var lift = new NavLink(131092, 128, LinkTableKind.Lift, new LinkHolder(LinkTrigger.Npc, 1003597), holder, far,
            131092, 0, 0, 0, Array.Empty<uint>(), false, 0, false, 0, "");
        var plan = new TripPlan([
            new TripLeg(LegKind.Walk, [Vector3.Zero, holder]),
            TripLeg.Taking(lift),
            new TripLeg(LegKind.Walk, [far, goal]),
        ], false, "", null);
        var sim = new Sim();
        var trip = Started(OnFoot(goal), plan);
        sim.Run(trip, 30, _ => trip.Phase == TripPhase.Link);
        Assert.Equal(1, sim.Sprints);
        sim.At = far;
        sim.Sprinting = false;
        sim.SprintReady = true;
        trip.LinkTaken(sim.T, far);
        sim.Run(trip, 30);
        Assert.Equal(TripPhase.Done, trip.Phase);
        Assert.Equal(2, sim.Sprints);
    }

    // The time model.

    private static TripRequest Asked(Vector3 to) => OnFoot(to);

    [Fact]
    public void TheEstimateCountsSprintForAsLongAsItLasts()
    {
        var goal = new Vector3(0, 0, 200);
        var plan = Walk(Vector3.Zero, goal);
        var ready = new TripTimeModel { SprintSeconds = TripTimeModel.SprintDuration };
        // 20 s at 7.8 (156 yalms), the 44 left at Jog's speed, which the game gives as Sprint runs out.
        Assert.Equal(20f + 44f / TripTimeModel.StartingJogSpeed, ready.Estimate(plan, Asked(goal)).Seconds, 2);
        // Not ready: all of it at 6.
        Assert.Equal(200f / 6f, TripTimeModel.Starting.Estimate(plan, Asked(goal)).Seconds, 2);
        // A walk shorter than Sprint lasts is sprinted all the way.
        var shortWalk = Walk(Vector3.Zero, new Vector3(0, 0, 60));
        Assert.Equal(60f / 7.8f, ready.Estimate(shortWalk, Asked(new Vector3(0, 0, 60))).Seconds, 2);
    }

    [Fact]
    public void TheEstimateCountsNoSprintWhereTheTripWouldntPressIt()
    {
        var ready = new TripTimeModel { SprintSeconds = TripTimeModel.SprintDuration };
        // Under 50 yalms.
        var shortGoal = new Vector3(0, 0, 40);
        Assert.Equal(40f / 6f, ready.Estimate(Walk(Vector3.Zero, shortGoal), Asked(shortGoal)).Seconds, 2);
        // An exact end 55 yalms off: 45 count.
        var stand = new Vector3(0, 0, 55);
        Assert.Equal(55f / 6f, ready.Estimate(Walk(Vector3.Zero, stand), Asked(stand) with { PreciseEnd = true }).Seconds, 2);
        // Ridden.
        var far = new Vector3(0, 0, 200);
        Assert.Equal(200f / ready.RideSpeed, ready.Estimate(Walk(Vector3.Zero, far), Asked(far) with { Mounted = true }).Estimate![TripTimeKind.Ride], 2);
        // A walk to where the mount is called for a flight.
        var takeOff = new Vector3(0, 0, 80);
        var flight = new TripPlan([
            new TripLeg(LegKind.Walk, [Vector3.Zero, takeOff]),
            new TripLeg(LegKind.Fly, [takeOff, new Vector3(0, 20, 120), new Vector3(0, 1, 300)], AirMode.Fly, Land: true),
        ], false, "", null);
        Assert.Equal(80f / 6f, ready.Estimate(flight, Asked(new Vector3(0, 0, 300))).Estimate![TripTimeKind.Walk], 2);
    }

    [Fact]
    public void TheEstimateSprintsAfterAJumpNotIntoIt()
    {
        var ready = new TripTimeModel { SprintSeconds = TripTimeModel.SprintDuration };
        var edge = new Vector3(0, 0, 100);
        var far = new Vector3(0, 0, 104);
        var goal = new Vector3(0, 0, 164);
        var plan = new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, edge]), Leap(edge, far), new TripLeg(LegKind.Walk, [far, goal])], false, "", null);

        // Run to the jump, sprint the 60 yalms after it.
        Assert.Equal(100f / 6f + 60f / 7.8f, ready.Estimate(plan, Asked(goal)).Estimate![TripTimeKind.Walk], 2);
        // An exact end 100 yalms off, and a walk with a ride to follow: no Sprint.
        var stand = new Vector3(0, 0, 100);
        Assert.Equal(100f / 6f, ready.Estimate(Walk(Vector3.Zero, stand), Asked(stand) with { PreciseEnd = true }).Seconds, 2);
        var door = new Vector3(0, 0, 200);
        Assert.Equal(200f / 6f, ready.Estimate(Walk(Vector3.Zero, door), Asked(door) with { RideFollows = true }).Seconds, 2);
    }

    // Jog: the game's own text (Action 3 in ActionTransient, December 2026): Sprint "grants Jog when the effect expires", Jog's status
    // (4209) "Movement speed is increased. Effect ends upon entering battle.", no timer.

    [Fact]
    public void TheEstimateJogsAfterSprintOnEveryLaterWalkOnFoot()
    {
        var ready = new TripTimeModel { SprintSeconds = TripTimeModel.SprintDuration };
        var holder = new Vector3(0, 0, 200);
        var far = new Vector3(500, 0, 0);
        var goal = new Vector3(500, 0, 60);
        var lift = new NavLink(131092, 128, LinkTableKind.Lift, new LinkHolder(LinkTrigger.Npc, 1003597), holder, far,
            131092, 0, 0, 0, Array.Empty<uint>(), false, 0, false, 0, "");
        var plan = new TripPlan([
            new TripLeg(LegKind.Walk, [Vector3.Zero, holder]),
            TripLeg.Taking(lift),
            new TripLeg(LegKind.Walk, [far, goal]),
        ], false, "", null);
        // Sprinted 156 yalms, jogged the 44 to the lift and the 60 after it.
        Assert.Equal(20f + 104f / TripTimeModel.StartingJogSpeed, ready.Estimate(plan, Asked(goal)).Estimate![TripTimeKind.Walk], 2);
        // Without Sprint nothing grants Jog: all at running speed.
        Assert.Equal(260f / 6f, TripTimeModel.Starting.Estimate(plan, Asked(goal)).Estimate![TripTimeKind.Walk], 2);
    }

    [Fact]
    public void TheEstimateJogsFromTheStartWhenJogIsAlreadyOn()
    {
        var jogging = new TripTimeModel { Jogging = true };
        var goal = new Vector3(0, 0, 40);
        // A short walk too: Jog needs no press.
        Assert.Equal(40f / TripTimeModel.StartingJogSpeed, jogging.Estimate(Walk(Vector3.Zero, goal), Asked(goal)).Seconds, 2);
        // Sprint ready as well: sprinted while it lasts, jogged after.
        var both = jogging with { SprintSeconds = TripTimeModel.SprintDuration };
        var far = new Vector3(0, 0, 200);
        Assert.Equal(20f + 44f / TripTimeModel.StartingJogSpeed, both.Estimate(Walk(Vector3.Zero, far), Asked(far)).Seconds, 2);
        // A measured or replayed speed is used instead of the starting one.
        Assert.Equal(40f / 7.5f, (jogging with { JogSpeed = 7.5f }).Estimate(Walk(Vector3.Zero, goal), Asked(goal)).Seconds, 2);
    }

    [Fact]
    public void JogNeverSpeedsARideOrChangesACrossingsTime()
    {
        var jogging = new TripTimeModel { Jogging = true };
        var far = new Vector3(0, 0, 200);
        Assert.Equal(200f / jogging.RideSpeed, jogging.Estimate(Walk(Vector3.Zero, far), Asked(far) with { Mounted = true }).Estimate![TripTimeKind.Ride], 2);
        var edge = new Vector3(0, 0, 100);
        var landing = new Vector3(0, 0, 104);
        var plan = new TripPlan([new TripLeg(LegKind.Walk, [Vector3.Zero, edge]), Leap(edge, landing)], false, "", null);
        // The crossing keeps its own time in the estimate. (Whether its arc still holds at Jog's pace is the map's matter, JumpFinder, which checks the running pace only.)
        Assert.Equal(TripTimeModel.Starting.Estimate(plan, Asked(landing)).Estimate![TripTimeKind.Crossing],
            jogging.Estimate(plan, Asked(landing)).Estimate![TripTimeKind.Crossing], 3);
    }

    [Fact]
    public void JogsValuesGoIntoTheReplay()
    {
        var times = new TripTimeModel { Jogging = true, JogSpeed = 7.4f };
        var request = OnFoot(new Vector3(0, 0, 80));
        var read = TripReplay.Read(TripReplay.Arguments(132, request, new TripVariation(3), null, times).Split(' ')).Times;
        Assert.True(read.Jogging);
        Assert.Equal(7.4f, read.JogSpeed);
        Assert.False(TripReplay.Read(TripReplay.Arguments(132, request, new TripVariation(3), null, TripTimeModel.Starting).Split(' ')).Times.Jogging);
    }

    // The speed book.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnFootOnlyJogIsMeasured(bool sprinting)
    {
        var goal = new Vector3(0, 0, 100);
        var player = new Sim { Jogging = true, SprintReady = false, Sprinting = sprinting, SprintUntil = 100 };
        var trip = Started(OnFoot(goal), Walk(Vector3.Zero, goal));
        player.Run(trip, 30);
        Assert.Equal(TripPhase.Done, trip.Phase);
        if (sprinting) Assert.Empty(trip.SpeedSamples);
        else
        {
            Assert.NotEmpty(trip.SpeedSamples);
            Assert.All(trip.SpeedSamples, s => Assert.Equal(SpeedKind.Jog, s.Kind));
        }
    }

    [Fact]
    public void TheSpeedBookTakesNoSprintingStretch()
    {
        var goal = new Vector3(0, 0, 150);
        var riding = new Sim { Mounted = true, SprintReady = false };
        var ride = Started(OnFoot(goal) with { Mounted = true, MayMount = true }, Walk(Vector3.Zero, goal));
        riding.Run(ride, 30);
        Assert.NotEmpty(ride.SpeedSamples);

        // The same ride with Sprint's status on the character all along (its speed isn't the mount's).
        var sprinting = new Sim { Mounted = true, SprintReady = false, Sprinting = true, SprintUntil = 100 };
        var fast = Started(OnFoot(goal) with { Mounted = true, MayMount = true }, Walk(Vector3.Zero, goal));
        sprinting.Run(fast, 30);
        Assert.Equal(TripPhase.Done, fast.Phase);
        Assert.Empty(fast.SpeedSamples);
    }

    [Fact]
    public void ARideWithJogOnIsSampledApartAndTheBookPrefersRidesWithout()
    {
        // Whether Jog lasts onto the mount, and whether it speeds the mount, isn't known (and no session measures it): a ride with its
        // status on is still sampled, kept apart, and the debug log shows both kinds, so reports can tell later.
        var goal = new Vector3(0, 0, 150);
        var jogging = new Sim { Mounted = true, SprintReady = false, Jogging = true };
        var ride = Started(OnFoot(goal) with { Mounted = true, MayMount = true }, Walk(Vector3.Zero, goal));
        jogging.Run(ride, 30);
        Assert.Equal(TripPhase.Done, ride.Phase);
        Assert.NotEmpty(ride.SpeedSamples);
        Assert.All(ride.SpeedSamples, s => Assert.Equal(SpeedKind.RideJogging, s.Kind));

        var book = new SpeedBook();
        var line = book.Record(7, 132, ride.SpeedSamples);
        Assert.Contains("ride with Jog", line);
        // Only rides with Jog measured: those stand for the zone's riding speed.
        Assert.Equal(12f, book.Measured(7, 132).Ride!.Value, 1);
        // A ride without Jog too: its value is the zone's, whatever the rides with Jog said.
        book.Add(7, 132, SpeedKind.RideJogging, 14f, 2);
        book.Add(7, 132, SpeedKind.RideJogging, 14f, 2);
        book.Add(7, 132, SpeedKind.Ride, 9f, 2);
        book.Add(7, 132, SpeedKind.Ride, 9f, 2);
        Assert.Equal(9f, book.Measured(7, 132).Ride!.Value, 1);
        Assert.Contains("ride with Jog", book.Line(7, 132));
    }
}
