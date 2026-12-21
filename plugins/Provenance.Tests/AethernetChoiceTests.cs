using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Whether a trip inside a town takes its aethernet first (<see cref="AethernetChoice"/>, <see cref="AethernetAsk"/>): the walk to a stop, the
/// hop (with what comes with it) and the walk on from the stop it lands at, against walking all the way, each by the best time known (the
/// zone's map, else the straight line, priced as the trip walks). A hop is taken only when it saves at least
/// <see cref="AethernetChoice.MinSaving"/> seconds; a stop the map finds no way from or to is left out; a quicker hop that needs a stop the
/// character hasn't attuned is named in the log.
/// </summary>
public class AethernetChoiceTests
{
    private const float Run = 6f, Hop = 10f, Round = AethernetChoice.HopOverhead;

    // Solution Nine (zone 1186), as the shipped links table and the Aetheryte sheet have it: the aetheryte plaza's crystal and its shards.
    private static readonly AethernetStop Plaza = new(217, "Aetheryte Plaza", new Vector3(0, 9, 0), 15, Main: true, Attuned: true);
    private static readonly AethernetStop Recollection = new(230, "Recollection", new Vector3(-30.4f, -6.1f, 209.3f), 15, Main: false, Attuned: true);
    private static readonly AethernetStop NexusArcade = new(231, "Nexus Arcade", new Vector3(382.7f, 60, 76.7f), 15, Main: false, Attuned: true);
    private static readonly AethernetStop Resolution = new(232, "Resolution", new Vector3(258.3f, 50.8f, 148.7f), 15, Main: false, Attuned: true);
    private static readonly AethernetStop Prosperity = new(233, "Prosperity", new Vector3(374.8f, 60, 325.7f), 15, Main: false, Attuned: true);
    private static readonly AethernetStop Grand = new(234, "Grand Theatre", new Vector3(-32.0f, 38.1f, -345.2f), 15, Main: false, Attuned: true);
    private static readonly AethernetStop Mesa = new(235, "The Mesa", new Vector3(-160.0f, 0, 21.6f), 15, Main: false, Attuned: true);
    private static readonly AethernetStop Residential = new(236, "Residential", new Vector3(-378.1f, 14, 136.5f), 15, Main: false, Attuned: true);
    private static readonly AethernetStop[] SolutionNine = [Plaza, Recollection, NexusArcade, Resolution, Prosperity, Grand, Mesa, Residential];

    // The player's report (0.37.1): teleported to the plaza, the collectable appraiser 176 yalms west; walked 197 yalms in 30 s.
    private static readonly Vector3 Arrived = new(9.74f, 8.49f, 0.05f);
    private static readonly Vector3 Appraiser = new(-161.96f, 1f, -32.9f);

    private static TravelTime Straight(Vector3 a, Vector3 b) => new(Across(a, b) / Run, TravelSource.Straight);
    private static float Across(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));
    private static Func<AethernetStop, TravelTime?> StraightFrom(Vector3 goal) => s => Straight(s.At, goal);
    private static Func<AethernetStop, float?> StraightTo(Vector3 here) => s => AethernetChoice.StraightToStop(here, s, y => y / Run);

    private static AethernetPick Choose(IReadOnlyList<AethernetStop> stops, Vector3 here, Vector3 goal, float hop = Hop)
        => AethernetChoice.Choose(stops, StraightTo(here), StraightFrom(goal), mapWalk: null, Straight(here, goal), hop);

    [Fact]
    public void SolutionNinesAppraiserIsReachedOverTheMesaShard()
    {
        // The old rule (entry and exit distances plus 60 yalms under 0.7 of the straight walk) came to 124.9 against 123.0 and walked.
        var pick = Choose(SolutionNine, Arrived, Appraiser);
        Assert.NotNull(pick.Hop);
        Assert.Equal(217u, pick.Hop!.From.Id);
        Assert.Equal(235u, pick.Hop.To.Id);
        Assert.True(pick.Hop.Saving >= AethernetChoice.MinSaving, pick.Line);
        Assert.Contains("-> hop", pick.Line);

        // By the map, as in game: the walk 197 yalms, from the Mesa 57.
        var map = AethernetChoice.Choose(SolutionNine, StraightTo(Arrived),
            s => s.Id == 235 ? new TravelTime(57.2f / Run, TravelSource.Map) : Straight(s.At, Appraiser),
            mapWalk: new TravelTime(197f / Run, TravelSource.Map), Straight(Arrived, Appraiser), Hop);
        Assert.Equal(235u, map.Hop!.To.Id);
        Assert.Contains("(map)", map.Line);
    }

    [Fact]
    public void ACityGateIsArrivedAtButNeverStartedFrom()
    {
        // A gate to the fields has no crystal: a hop can end there, not begin.
        var gate = new AethernetStop(1, "Gate", new Vector3(5, 0, 0), 1, Main: false, Attuned: true, ArrivalOnly: true);
        var plaza = new AethernetStop(2, "Plaza", new Vector3(300, 0, 0), 1, Main: true, Attuned: true);
        Assert.Null(Choose([gate, plaza], Vector3.Zero, new Vector3(310, 0, 0)).Hop);
        Assert.NotNull(Choose([gate with { ArrivalOnly = false }, plaza], Vector3.Zero, new Vector3(310, 0, 0)).Hop);
        Assert.Equal(1u, Choose([gate, plaza], new Vector3(305, 0, 0), Vector3.Zero).Hop!.To.Id);
    }

    [Fact]
    public void AShortWalkIsWalked()
    {
        // 60 yalms west of the plaza: the hop and the walk on save nothing worth a loading screen.
        var pick = Choose(SolutionNine, Arrived, new Vector3(-55, 0, 0));
        Assert.Null(pick.Hop);
        Assert.Contains("-> walking", pick.Line);
    }

    [Fact]
    public void AHopThatSavesUnderTheMarginIsWalked()
    {
        // Built so the best hop, with what comes with it, saves 3 seconds: under the margin, walked.
        var a = new AethernetStop(1, "A", new Vector3(6, 0, 0), 1, Main: true, Attuned: true);
        var b = new AethernetStop(2, "B", new Vector3(200, 0, 0), 1, Main: false, Attuned: true);
        TravelTime? FromB(AethernetStop s) => s.Id == 2 ? new TravelTime(10, TravelSource.Map) : null;
        var walk = new TravelTime(10 + Hop + Round + 3, TravelSource.Map);
        var pick = AethernetChoice.Choose([a, b], StraightTo(Vector3.Zero), FromB, walk, walk, Hop);
        Assert.Null(pick.Hop);
        Assert.Contains("under 5", pick.Line);
        // Saving 6: taken.
        var longer = new TravelTime(10 + Hop + Round + 6, TravelSource.Map);
        Assert.NotNull(AethernetChoice.Choose([a, b], StraightTo(Vector3.Zero), FromB, longer, longer, Hop).Hop);
    }

    [Fact]
    public void TheMeasuredHopTimeCounts()
    {
        // A hop that takes 25 seconds on this PC no longer pays for the appraiser's walk.
        Assert.Null(Choose(SolutionNine, Arrived, Appraiser, hop: 25f).Hop);
    }

    [Fact]
    public void AQuickerHopOverAStopNotAttunedIsNamed()
    {
        var stops = SolutionNine.Select(s => s.Id == 235 ? s with { Attuned = false } : s).ToList();
        var pick = Choose(stops, Arrived, Appraiser);
        Assert.Null(pick.Hop);
        Assert.Equal(235u, pick.Unattuned!.To.Id);
        Assert.Contains("The Mesa would save", pick.Line);
        Assert.Contains("isn't attuned", pick.Line);
        // Leaving from a stop not attuned is just as useless (the aethernet opens only at attuned crystals).
        var fromLocked = SolutionNine.Select(s => s.Id == 217 ? s with { Attuned = false } : s).ToList();
        var locked = Choose(fromLocked, Arrived, Appraiser);
        Assert.Null(locked.Hop);
        Assert.Equal(217u, locked.Unattuned!.From.Id);
        Assert.Contains("Aetheryte Plaza would save", locked.Line);
    }

    [Fact]
    public void TheWalkToTheFirstStopCountsWithItsHeightAndAStopInReachCostsNothing()
    {
        // Standing 5 yalms from the plaza's crystal (inside its reach): nothing to walk.
        var near = new Vector3(5, 9, 0);
        Assert.Equal(Hop + Round + Straight(Mesa.At, Appraiser).Seconds, Choose(SolutionNine, near, Appraiser).Hop!.Seconds, 2);
        // Right below it, 30 yalms down: the climb counts (across alone it would be in reach).
        Assert.Equal((30f - AethernetChoice.MainReach) / Run, AethernetChoice.StraightToStop(new Vector3(0, -21, 0), Plaza, y => y / Run), 3);
        // A crystal the map finds no way to (or knows nothing to give, +infinity or null from the caller) isn't left from.
        var pick = AethernetChoice.Choose(SolutionNine, s => s.Id == 217 ? float.PositiveInfinity : StraightTo(Arrived)(s), StraightFrom(Appraiser), null,
            Straight(Arrived, Appraiser), Hop);
        Assert.NotEqual(217u, pick.Best?.From.Id);
        Assert.Null(pick.Hop);
    }

    [Fact]
    public void AMapTimeIsWeighedAgainstTheMapsWalkAndAStraightLineAgainstTheStraightWalk()
    {
        // The walk is long by the map (round a wall: 60 s), short in a straight line (20 s). The stop's time from the map (8 s) is weighed
        // against the map's walk: a hop. Without a map time for the stop, the straight lines are weighed: no hop.
        var a = new AethernetStop(1, "A", new Vector3(3, 0, 0), 1, Main: true, Attuned: true);
        var b = new AethernetStop(2, "B", new Vector3(110, 0, 40), 1, Main: false, Attuned: true);
        var goal = new Vector3(120, 0, 0);
        var mapWalk = new TravelTime(60, TravelSource.Map);
        var straightWalk = new TravelTime(20, TravelSource.Straight);
        Assert.NotNull(AethernetChoice.Choose([a, b], StraightTo(Vector3.Zero), _ => new TravelTime(8, TravelSource.Map), mapWalk, straightWalk, Hop).Hop);
        Assert.Null(AethernetChoice.Choose([a, b], StraightTo(Vector3.Zero), StraightFrom(goal), mapWalk, straightWalk, Hop).Hop);
    }

    [Fact]
    public void OnlyStopsOfOneNetworkAreJoined()
    {
        var a = new AethernetStop(1, "A", new Vector3(3, 0, 0), 1, Main: true, Attuned: true);
        var b = new AethernetStop(2, "B", new Vector3(300, 0, 0), 2, Main: false, Attuned: true);
        var pick = Choose([a, b], Vector3.Zero, new Vector3(302, 0, 0));
        Assert.Null(pick.Hop);
        Assert.Null(pick.Unattuned);
    }

    [Fact]
    public void AWalkIsPricedAsTheTripGoesIt()
    {
        var times = new TripTimeModel { SprintSeconds = TripTimeModel.SprintDuration, Jogging = true };
        // Short of where Sprint is pressed: jogged. Long: sprinted for its 20 seconds, jogged after.
        Assert.Equal(30f / times.JogSpeed, times.Walked(30), 3);
        Assert.Equal(20f + (197f - 20f * times.SprintSpeed) / times.JogSpeed, times.Walked(197), 3);
        // Nobody says Sprint or Jog (a plan in the lab): run.
        Assert.Equal(197f / TripTimeModel.Starting.RunSpeed, TripTimeModel.Starting.Walked(197), 3);
    }

    /// <summary>Map times as the navigator would hand them: the given seconds per goal and place asked, in the order asked.</summary>
    private sealed class Estimator(Func<Vector3, Vector3, float?> seconds, bool hold = false)
    {
        public readonly List<(Vector3 Goal, IReadOnlyList<Vector3> Froms, TripTimeModel Times)> Asked = new();
        public readonly List<TaskCompletionSource<IReadOnlyList<float?>?>> Answers = new();
        public CancellationToken Cancel;

        public Task<IReadOnlyList<float?>?>? Ask(Vector3 goal, IReadOnlyList<Vector3> froms, TripTimeModel times, CancellationToken cancel)
        {
            Asked.Add((goal, froms, times));
            Cancel = cancel;
            var answer = new TaskCompletionSource<IReadOnlyList<float?>?>();
            Answers.Add(answer);
            if (!hold) answer.SetResult(froms.Select(f => seconds(goal, f)).ToList());
            return answer.Task;
        }
    }

    /// <summary>As in game: 197 yalms on foot from where the character stands, 57 from the Mesa; the rest the map can't tell.</summary>
    private static float? InGame(Vector3 goal, Vector3 from) => goal == Appraiser ? (from == Arrived ? 197f / Run : from == Mesa.At ? 57.2f / Run : null) : null;

    [Fact]
    public void TheAskTakesTheMapsTimesFromEveryStopAndToThem()
    {
        var times = TripTimeModel.Starting;
        var map = new Estimator(InGame);
        var ask = AethernetAsk.Start(SolutionNine, Arrived, Appraiser, times, mayMount: false, map.Ask, now: 0)!;
        // To the goal from every crystal and from here; to here from every crystal (the walk to one, walked the other way).
        Assert.Equal(2, map.Asked.Count);
        Assert.Equal(Appraiser, map.Asked[0].Goal);
        Assert.Equal(SolutionNine.Select(s => s.At).Append(Arrived), map.Asked[0].Froms);
        Assert.Equal(Arrived, map.Asked[1].Goal);
        Assert.Equal(SolutionNine.Select(s => s.At), map.Asked[1].Froms);
        var pick = ask.Tick(0.1)!;
        Assert.Equal(235u, pick.Hop!.To.Id);
        Assert.Equal(TravelSource.Map, pick.Hop.Exit.Source);
        Assert.Equal(TravelSource.Map, pick.Hop.Without.Source);
        Assert.Equal(times.Link(LinkKind.Shard), pick.HopSeconds);
    }

    [Fact]
    public void AStopTheMapFindsNoWayFromIsLeftOutOneItCantTellAboutGoesByTheStraightLine()
    {
        // The Mesa on another level, the map's plan from it failing for good (+infinity): not hopped to, the walk taken.
        var noWay = new Estimator((goal, from) => goal == Appraiser && from == Mesa.At ? float.PositiveInfinity : InGame(goal, from));
        var pick = AethernetAsk.Start(SolutionNine, Arrived, Appraiser, TripTimeModel.Starting, false, noWay.Ask, 0)!.Tick(0)!;
        Assert.NotEqual(235u, pick.Best?.To.Id);
        Assert.Null(pick.Hop);
        // The map can't tell about the Mesa (its crystal didn't land on the map's ground: null): its straight line stands in, and it is hopped to.
        var unknown = new Estimator((goal, from) => goal == Appraiser && from == Arrived ? 197f / Run : null);
        var straight = AethernetAsk.Start(SolutionNine, Arrived, Appraiser, TripTimeModel.Starting, false, unknown.Ask, 0)!.Tick(0)!;
        Assert.Equal(235u, straight.Hop!.To.Id);
        Assert.Equal(TravelSource.Straight, straight.Hop.Exit.Source);
    }

    [Fact]
    public void TheMapsWalkToACrystalCountsAndNoWayThereLeavesItOut()
    {
        // The plaza's crystal 20 s away by the map (round its base): no longer worth it.
        var far = new Estimator((goal, from) => goal == Arrived && from == Plaza.At ? 20f : InGame(goal, from));
        Assert.Null(AethernetAsk.Start(SolutionNine, Arrived, Appraiser, TripTimeModel.Starting, false, far.Ask, 0)!.Tick(0)!.Hop);
        // No way to it at all: not left from.
        var none = new Estimator((goal, from) => goal == Arrived && from == Plaza.At ? float.PositiveInfinity : InGame(goal, from));
        var pick = AethernetAsk.Start(SolutionNine, Arrived, Appraiser, TripTimeModel.Starting, false, none.Ask, 0)!.Tick(0)!;
        Assert.Null(pick.Hop);
        Assert.NotEqual(217u, pick.Best?.From.Id);
    }

    [Fact]
    public void SprintAndJogMakeTheWalkQuickerAndAMeasuredHopMakesTheHopQuicker()
    {
        // By straight lines (no map): at a run the hop pays; with Sprint ready and Jog on, the walk is quick enough to keep.
        Assert.NotNull(AethernetAsk.Start(SolutionNine, Arrived, Appraiser, TripTimeModel.Starting, false, null, 0)!.Tick(0)!.Hop);
        var sprinting = new TripTimeModel { SprintSeconds = TripTimeModel.SprintDuration, Jogging = true };
        Assert.Null(AethernetAsk.Start(SolutionNine, Arrived, Appraiser, sprinting, false, null, 0)?.Tick(0)?.Hop);
        // Hops measured at 6 seconds on this PC: worth it again.
        var measured = sprinting with { LinkSeconds = new Dictionary<LinkKind, float> { [LinkKind.Shard] = 6f } };
        Assert.Equal(235u, AethernetAsk.Start(SolutionNine, Arrived, Appraiser, measured, false, null, 0)!.Tick(0)!.Hop!.To.Id);
    }

    [Fact]
    public void ACrystalInReachCostsNothingWhateverTheMapMakesOfItsBase()
    {
        // Standing beside the plaza's crystal, the map's way from it (off the top of its base) failing: still left from at once.
        var near = new Vector3(5, 9, 0);
        var map = new Estimator((goal, from) => goal == near && from == Plaza.At ? float.PositiveInfinity
            : goal == Appraiser ? (from == near ? 190f / Run : from == Mesa.At ? 57.2f / Run : null) : null);
        var pick = AethernetAsk.Start(SolutionNine, near, Appraiser, TripTimeModel.Starting, false, map.Ask, 0)!.Tick(0)!;
        Assert.Equal(217u, pick.Hop!.From.Id);
        Assert.Equal(Hop + Round + 57.2f / Run, pick.Hop.Seconds, 2);
    }

    [Fact]
    public void SprintIsCountedOnceUnlessItsRecastHasPassed()
    {
        // 64 yalms from the plaza's crystal: Sprint goes on the walk there, so the walk on from the Mesa is jogged.
        var sprinting = new TripTimeModel { SprintSeconds = TripTimeModel.SprintDuration, Jogging = false };
        var here = new Vector3(70, 9, 0);
        var pick = AethernetAsk.Start(SolutionNine, here, Appraiser, sprinting, false, null, 0)!.Tick(0)!;
        Assert.Equal(235u, pick.Best!.To.Id);
        var mesa = Across(Mesa.At, Appraiser);
        Assert.Equal(mesa / sprinting.JogSpeed, pick.Best.Exit.Seconds, 2);
        // The map is asked a third time for those walks on, jogged without Sprint.
        var map = new Estimator((_, _) => null);
        AethernetAsk.Start(SolutionNine, here, Appraiser, sprinting, false, map.Ask, 0)!.Tick(0);
        Assert.Equal(3, map.Asked.Count);
        Assert.Equal(0, map.Asked[2].Times.SprintSeconds);
        Assert.True(map.Asked[2].Times.Jogging);
        // 104 yalms to the crystal and a hop of 50 s put a minute between the two walks: Sprint is ready again for the walk on (a goal far
        // enough off to ask at all).
        var slow = sprinting with { LinkSeconds = new Dictionary<LinkKind, float> { [LinkKind.Shard] = 50f } };
        var farGoal = new Vector3(-420, 0, 0);
        var later = AethernetAsk.Start(SolutionNine, new Vector3(110, 9, 0), farGoal, slow, false, null, 0)!.Tick(0)!;
        Assert.Equal(sprinting.Walked(Across(later.Best!.To.At, farGoal)), later.Best.Exit.Seconds, 2);
        // Standing at the plaza (no Sprint on the walk to it), the walk on from the Mesa has it.
        var atPlaza = AethernetAsk.Start(SolutionNine, Arrived, Appraiser, sprinting, false, null, 0)!.Tick(0)!;
        Assert.Equal(217u, atPlaza.Best!.From.Id);
        Assert.Equal(sprinting.Walked(mesa), atPlaza.Best.Exit.Seconds, 2);
    }

    [Fact]
    public void TheAskWaitsABoundedTimeThenGoesByTheStraightLine()
    {
        var map = new Estimator((_, _) => 1f, hold: true);
        var ask = AethernetAsk.Start(SolutionNine, Arrived, Appraiser, TripTimeModel.Starting, mayMount: false, map.Ask, now: 0)!;
        Assert.Null(ask.Tick(1));
        var pick = ask.Tick(AethernetAsk.MapWait + 0.1)!;
        Assert.True(map.Cancel.IsCancellationRequested);
        Assert.Equal(TravelSource.Straight, pick.Hop!.Without.Source);
        Assert.Contains("didn't answer", ask.Line);
        // No navigator with maps (none set up yet): the straight line at once.
        Assert.Equal(235u, AethernetAsk.Start(SolutionNine, Arrived, Appraiser, TripTimeModel.Starting, false, null, 0)!.Tick(0)!.Hop!.To.Id);
    }

    [Fact]
    public void NothingIsAskedWhereNoHopCouldHelp()
    {
        // A walk shorter than a hop, what comes with it and the margin; a town with a single stop; a zone with none.
        Assert.Null(AethernetAsk.Start(SolutionNine, Arrived, new Vector3(-30, 8, 0), TripTimeModel.Starting, false, null, 0));
        Assert.Null(AethernetAsk.Start([Plaza], Arrived, Appraiser, TripTimeModel.Starting, false, null, 0));
        Assert.Null(AethernetAsk.Start([], Arrived, Appraiser, TripTimeModel.Starting, false, null, 0));
    }

    [Fact]
    public void WhereMountingIsAllowedTheStraightWalkIsRidden()
    {
        // Ridden, the 175 yalms take far less than on foot: the hop no longer saves enough.
        var times = TripTimeModel.Starting;
        Assert.Null(AethernetAsk.Start(SolutionNine, Arrived, Appraiser, times, mayMount: true, null, 0)?.Tick(0)?.Hop);
        Assert.NotNull(AethernetAsk.Start(SolutionNine, Arrived, Appraiser, times, mayMount: false, null, 0)?.Tick(0)?.Hop);
    }
}
