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
/// hop and the walk on from the stop it lands at, against walking all the way, each by the best time known (the zone's map, else the straight
/// line). A hop is taken only when it saves at least <see cref="AethernetChoice.MinSaving"/> seconds; a quicker hop that needs a stop the
/// character hasn't attuned is named in the log.
/// </summary>
public class AethernetChoiceTests
{
    private const float Run = 6f, Hop = 10f;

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

    [Fact]
    public void SolutionNinesAppraiserIsReachedOverTheMesaShard()
    {
        // The old rule (entry and exit distances plus 60 yalms under 0.7 of the straight walk) came to 124 against 122 and walked.
        var pick = AethernetChoice.Choose(SolutionNine, Arrived, StraightFrom(Appraiser), mapWalk: null, Straight(Arrived, Appraiser), Hop, Run);
        Assert.NotNull(pick.Hop);
        Assert.Equal(217u, pick.Hop!.From.Id);
        Assert.Equal(235u, pick.Hop.To.Id);
        Assert.True(pick.Hop.Saving >= AethernetChoice.MinSaving, pick.Line);
        Assert.Contains("-> hop", pick.Line);

        // By the map, as in game: the walk 197 yalms, from the Mesa 57.
        var map = AethernetChoice.Choose(SolutionNine, Arrived, s => s.Id == 235 ? new TravelTime(57.2f / Run, TravelSource.Map) : Straight(s.At, Appraiser),
            mapWalk: new TravelTime(197f / Run, TravelSource.Map), Straight(Arrived, Appraiser), Hop, Run);
        Assert.Equal(235u, map.Hop!.To.Id);
        Assert.Contains("(map)", map.Line);
    }

    [Fact]
    public void AShortWalkIsWalked()
    {
        // 60 yalms west of the plaza: the hop and the walk on save nothing worth a loading screen.
        var goal = new Vector3(-55, 0, 0);
        var pick = AethernetChoice.Choose(SolutionNine, Arrived, StraightFrom(goal), null, Straight(Arrived, goal), Hop, Run);
        Assert.Null(pick.Hop);
        Assert.Contains("-> walking", pick.Line);
    }

    [Fact]
    public void AHopThatSavesUnderTheMarginIsWalked()
    {
        // Built so the best hop saves 3 seconds: under the margin, walked.
        var here = Vector3.Zero;
        var a = new AethernetStop(1, "A", new Vector3(6, 0, 0), 1, Main: true, Attuned: true);
        var b = new AethernetStop(2, "B", new Vector3(200, 0, 0), 1, Main: false, Attuned: true);
        var walk = new TravelTime(10 + Hop + 3, TravelSource.Map);
        var pick = AethernetChoice.Choose([a, b], here, s => s.Id == 2 ? new TravelTime(10, TravelSource.Map) : null, walk, walk, Hop, Run);
        Assert.Null(pick.Hop);
        Assert.Contains("under 5", pick.Line);
        // Saving 6: taken.
        var longer = new TravelTime(10 + Hop + 6, TravelSource.Map);
        Assert.NotNull(AethernetChoice.Choose([a, b], here, s => s.Id == 2 ? new TravelTime(10, TravelSource.Map) : null, longer, longer, Hop, Run).Hop);
    }

    [Fact]
    public void TheMeasuredHopTimeCounts()
    {
        // A hop that takes 25 seconds on this PC no longer pays for the appraiser's walk.
        var pick = AethernetChoice.Choose(SolutionNine, Arrived, StraightFrom(Appraiser), null, Straight(Arrived, Appraiser), hopSeconds: 25f, Run);
        Assert.Null(pick.Hop);
    }

    [Fact]
    public void AQuickerHopOverAStopNotAttunedIsNamed()
    {
        var stops = SolutionNine.Select(s => s.Id == 235 ? s with { Attuned = false } : s).ToList();
        var pick = AethernetChoice.Choose(stops, Arrived, StraightFrom(Appraiser), null, Straight(Arrived, Appraiser), Hop, Run);
        Assert.Null(pick.Hop);
        Assert.Equal(235u, pick.Unattuned!.To.Id);
        Assert.Contains("The Mesa would save", pick.Line);
        Assert.Contains("isn't attuned", pick.Line);
        // Leaving from a stop not attuned is just as useless (the aethernet opens only at attuned crystals).
        var fromLocked = SolutionNine.Select(s => s.Id == 217 ? s with { Attuned = false } : s).ToList();
        var locked = AethernetChoice.Choose(fromLocked, Arrived, StraightFrom(Appraiser), null, Straight(Arrived, Appraiser), Hop, Run);
        Assert.Null(locked.Hop);
        Assert.Equal(217u, locked.Unattuned!.From.Id);
        Assert.Contains("Aetheryte Plaza would save", locked.Line);
    }

    [Fact]
    public void TheWalkToTheFirstStopCountsAndAStopInReachCostsNothing()
    {
        // Standing 5 yalms from the plaza's crystal (inside its reach): nothing to walk. Standing 100 yalms off it: the walk there counts.
        var near = new Vector3(5, 9, 0);
        var pick = AethernetChoice.Choose(SolutionNine, near, StraightFrom(Appraiser), null, Straight(near, Appraiser), Hop, Run);
        Assert.Equal(Hop + Straight(Mesa.At, Appraiser).Seconds, pick.Hop!.Seconds, 2);
        var far = new Vector3(100, 9, -60);
        var fromFar = AethernetChoice.Choose(SolutionNine, far, StraightFrom(Appraiser), null, Straight(far, Appraiser), Hop, Run);
        Assert.True(fromFar.Hop!.Seconds > (Across(far, Plaza.At) - AethernetChoice.MainReach) / Run + Hop);
    }

    [Fact]
    public void AMapTimeIsWeighedAgainstTheMapsWalkAndAStraightLineAgainstTheStraightWalk()
    {
        // The walk is long by the map (round a wall: 60 s), short in a straight line (20 s). The stop's time from the map (8 s) is weighed
        // against the map's walk: a hop. Without a map time for the stop, the straight lines are weighed: no hop.
        var here = Vector3.Zero;
        var a = new AethernetStop(1, "A", new Vector3(3, 0, 0), 1, Main: true, Attuned: true);
        var b = new AethernetStop(2, "B", new Vector3(110, 0, 40), 1, Main: false, Attuned: true);
        var goal = new Vector3(120, 0, 0);
        var mapWalk = new TravelTime(60, TravelSource.Map);
        var straightWalk = new TravelTime(20, TravelSource.Straight);
        Assert.NotNull(AethernetChoice.Choose([a, b], here, s => new TravelTime(8, TravelSource.Map), mapWalk, straightWalk, Hop, Run).Hop);
        Assert.Null(AethernetChoice.Choose([a, b], here, StraightFrom(goal), mapWalk, straightWalk, Hop, Run).Hop);
    }

    [Fact]
    public void OnlyStopsOfOneNetworkAreJoined()
    {
        var a = new AethernetStop(1, "A", new Vector3(3, 0, 0), 1, Main: true, Attuned: true);
        var b = new AethernetStop(2, "B", new Vector3(300, 0, 0), 2, Main: false, Attuned: true);
        var goal = new Vector3(302, 0, 0);
        var pick = AethernetChoice.Choose([a, b], Vector3.Zero, StraightFrom(goal), null, Straight(Vector3.Zero, goal), Hop, Run);
        Assert.Null(pick.Hop);
        Assert.Null(pick.Unattuned);
    }

    /// <summary>Map times as the navigator would hand them: the given seconds per place asked, in the order asked.</summary>
    private sealed class Estimator(Func<Vector3, float?> seconds, bool hold = false)
    {
        public readonly List<IReadOnlyList<Vector3>> Asked = new();
        public readonly TaskCompletionSource<IReadOnlyList<float?>?> Answer = new();
        public CancellationToken Cancel;

        public Task<IReadOnlyList<float?>?>? Ask(IReadOnlyList<Vector3> froms, CancellationToken cancel)
        {
            Asked.Add(froms);
            Cancel = cancel;
            if (!hold) Answer.SetResult(froms.Select(seconds).ToList());
            return Answer.Task;
        }
    }

    [Fact]
    public void TheAskTakesTheMapsTimesForEveryStopAndTheWalk()
    {
        var times = TripTimeModel.Starting;
        // The map: 197 yalms on foot from where the character stands, 57 from the Mesa, nothing known from the rest.
        var map = new Estimator(p => p == Arrived ? 197f / Run : p == Mesa.At ? 57.2f / Run : null);
        var ask = AethernetAsk.Start(SolutionNine, Arrived, Appraiser, times, mayMount: false, map.Ask, now: 0)!;
        Assert.Equal(SolutionNine.Select(s => s.At).Append(Arrived), map.Asked.Single());
        var pick = ask.Tick(0.1)!;
        Assert.Equal(235u, pick.Hop!.To.Id);
        Assert.Equal(TravelSource.Map, pick.Hop.Exit.Source);
        Assert.Equal(TravelSource.Map, pick.Hop.Without.Source);
        Assert.Equal(times.Link(LinkKind.Shard), pick.HopSeconds);
    }

    [Fact]
    public void TheAskWaitsABoundedTimeThenGoesByTheStraightLine()
    {
        var map = new Estimator(_ => 1f, hold: true);
        var ask = AethernetAsk.Start(SolutionNine, Arrived, Appraiser, TripTimeModel.Starting, mayMount: false, map.Ask, now: 0)!;
        Assert.Null(ask.Tick(1));
        var pick = ask.Tick(AethernetAsk.MapWait + 0.1)!;
        Assert.True(map.Cancel.IsCancellationRequested);
        Assert.Equal(TravelSource.Straight, pick.Hop!.Without.Source);
        Assert.Contains("didn't answer", ask.Line);
        // No navigator with maps (vnavmesh): the straight line at once.
        Assert.Equal(235u, AethernetAsk.Start(SolutionNine, Arrived, Appraiser, TripTimeModel.Starting, false, null, 0)!.Tick(0)!.Hop!.To.Id);
    }

    [Fact]
    public void NothingIsAskedWhereNoHopCouldHelp()
    {
        // A walk shorter than a hop and the margin, a town with a single stop, a zone with none.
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
