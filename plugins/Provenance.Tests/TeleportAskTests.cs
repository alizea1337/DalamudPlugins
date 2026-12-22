using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The teleport choice as the travel code asks it (<see cref="TeleportAsk"/>): for a trip into another zone, which aetheryte; for a trip
/// inside the zone the character is in, whether to teleport at all. The map's times are waited for a bounded time (the frame never
/// waits), then the choice is made with what has come, the straight line standing in for the rest.
/// </summary>
public class TeleportAskTests
{
    private static readonly TripTimeModel Times = new() { InZoneTeleportSeconds = 6f, TeleportSeconds = 9f };

    private static TeleportOption At(uint id, float x, float z, long gil = 100) => new(id, $"Aetheryte {id}", new Vector3(x, 0, z), gil);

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

        public void Release(IReadOnlyList<Vector3> froms) => Answer.SetResult(froms.Select(seconds).ToList());
    }

    [Fact]
    public void IntoAnotherZoneTheMapsTimesDecideWhenTheyComeInTime()
    {
        // The goal 300 yalms east. Aetheryte 1 stands nearest it on the map, but behind a mountain: 90 seconds by the map; aetheryte 2 is
        // further across, 40 seconds by the map.
        var goal = new Vector3(300, 0, 0);
        var options = new[] { At(1, 280, 40), At(2, 100, 0) };
        var map = new Estimator(p => p.X > 200 ? 90f : 40f);
        var ask = TeleportAsk.ToAnotherZone(options, goal, Times, mayFly: true, map.Ask, table: null, now: 0);
        Assert.Equal(new[] { options[0].At!.Value, options[1].At!.Value }, map.Asked.Single());
        var pick = ask.Tick(0.1)!;
        Assert.Equal(2u, pick.Chosen!.Id);
        Assert.Contains("map", pick.Line);
        // The straight line alone would have taken the nearer one.
        var straight = TeleportAsk.ToAnotherZone(options, goal, Times, mayFly: true, estimate: null, table: null, now: 0);
        Assert.Equal(1u, straight.Tick(0)!.Chosen!.Id);
    }

    [Fact]
    public void ADisconnectedCrystalNeverBeatsOneWithAMappedRoute()
    {
        var goal = new Vector3(300, 0, 0);
        var options = new[] { At(1, 299, 0), At(2, 100, 0) };
        var map = new Estimator(p => p.X > 200 ? float.PositiveInfinity : 40f);
        var ask = TeleportAsk.ToAnotherZone(options, goal, Times, false, map.Ask, null, 0);

        var pick = ask.Tick(0)!;
        Assert.Equal(2u, pick.Chosen!.Id);
        Assert.Contains("no way from there", pick.Considered[0].LeftOut);
    }

    [Fact]
    public void WarnBeforeTeleportingOnlyIfEveryUnlockedCrystalHasAnExplicitNoRoute()
    {
        var options = new[] { At(1, 299, 0), At(2, 100, 0) };
        var goal = new Vector3(300, 0, 0);
        TeleportAsk Check(IReadOnlyList<TeleportOption> places, params float?[] estimates)
        {
            var ask = TeleportAsk.ToAnotherZone(places, goal, Times, false,
                (_, _) => Task.FromResult<IReadOnlyList<float?>?>(estimates), null, 0);
            Assert.False(ask.NoMappedRoute);
            Assert.NotNull(ask.Tick(0)!.Chosen);
            return ask;
        }

        // A saved map can lack a ferry or a new entrance. Warn, but allow a check in the live zone.
        var blocked = Check(options, float.PositiveInfinity, float.PositiveInfinity);
        Assert.True(blocked.NoMappedRoute);
        Assert.False(Check(options, float.PositiveInfinity, null).NoMappedRoute);
        Assert.False(Check(options, float.PositiveInfinity, 4f).NoMappedRoute);
        Assert.False(Check(options, float.PositiveInfinity).NoMappedRoute);
        Assert.False(Check([options[0], options[1] with { At = null }], float.PositiveInfinity).NoMappedRoute);
    }

    [Fact]
    public void DontPayForAShortcutTheMapCannotConnect()
    {
        var map = new Estimator(p => p.X < 1 ? 70f : float.PositiveInfinity);
        var ask = TeleportAsk.InThisZone([At(1, 650, 0)], Vector3.Zero, new Vector3(600, 0, 0), Times,
            false, null, map.Ask, null, 0)!;

        Assert.Null(ask.Tick(0)!.Chosen);
        Assert.False(ask.NoMappedRoute);
    }

    [Fact]
    public void AResultDuringCancellationCanChooseACrystalButCannotTriggerAWarning()
    {
        TeleportAsk Race(params float?[] values)
        {
            var answer = new TaskCompletionSource<IReadOnlyList<float?>?>();
            return TeleportAsk.ToAnotherZone([At(1, 299, 0), At(2, 100, 0)], new(300, 0, 0), Times, false,
                (_, token) =>
                {
                    token.Register(() => answer.SetResult(values));
                    return answer.Task;
                }, null, 0);
        }

        Assert.Equal(2u, Race(90, 4).Tick(TeleportAsk.MapWait)!.Chosen!.Id);
        var completed = TeleportAsk.ToAnotherZone([At(1, 299, 0)], new(300, 0, 0), Times, false,
            (_, _) => Task.FromResult<IReadOnlyList<float?>?>([float.PositiveInfinity]), null, 0);
        Assert.NotNull(completed.Tick(TeleportAsk.MapWait + 1)!.Chosen);
        Assert.False(completed.NoMappedRoute);
        var blocked = Race(float.PositiveInfinity, float.PositiveInfinity);
        Assert.NotNull(blocked.Tick(TeleportAsk.MapWait)!.Chosen);
        Assert.False(blocked.NoMappedRoute);
    }

    [Fact]
    public void TheMapsTimesAreWaitedForABoundedTimeThenTheStraightLineDecides()
    {
        var goal = new Vector3(300, 0, 0);
        var options = new[] { At(1, 280, 40), At(2, 100, 0) };
        var map = new Estimator(p => p.X > 200 ? 90f : 40f, hold: true);
        var ask = TeleportAsk.ToAnotherZone(options, goal, Times, mayFly: true, map.Ask, table: null, now: 10);
        // Still loading the zone's saved map: no answer yet, the trip waits (the frame doesn't).
        Assert.Null(ask.Tick(10.5));
        Assert.Null(ask.Tick(10 + TeleportAsk.MapWait - 0.1));
        // The wait is over: the straight line decides, the search is let go, and the log says the map didn't answer in time.
        var pick = ask.Tick(10 + TeleportAsk.MapWait + 0.01)!;
        Assert.Equal(1u, pick.Chosen!.Id);
        Assert.True(map.Cancel.IsCancellationRequested);
        Assert.Contains("straight", ask.Line);
        Assert.Contains("didn't answer", ask.Line);
        // The answer coming later changes nothing: the choice stands.
        map.Release(map.Asked.Single());
        Assert.Same(pick, ask.Tick(20));
    }

    [Fact]
    public void InsideTheZoneATeleportWhenItSavesTwentySecondsAndTheGilAllows()
    {
        // Riding 600 yalms there (no flying here); an aetheryte 50 yalms from the goal.
        var here = new Vector3(0, 0, 0);
        var goal = new Vector3(600, 0, 0);
        var options = new[] { At(1, 650, 0, gil: 120) };
        var map = new Estimator(p => p.X < 1 ? 70f : 8f);
        var ask = TeleportAsk.InThisZone(options, here, goal, Times, mayFly: false, gilLeft: null, map.Ask, table: null, now: 0)!;
        // Asked from each aetheryte and from where the character stands (last).
        Assert.Equal(new[] { options[0].At!.Value, here }, map.Asked.Single());
        var pick = ask.Tick(0)!;
        Assert.Equal(1u, pick.Chosen!.Id);
        Assert.Contains("without a teleport 70 s", pick.Line);
        // 6 + 8 = 14 against 30 without: saves 16, not enough.
        var close = TeleportAsk.InThisZone(options, here, goal, Times, mayFly: false, gilLeft: null, new Estimator(p => p.X < 1 ? 30f : 8f).Ask, null, 0)!;
        Assert.Null(close.Tick(0)!.Chosen);
        // The run may spend 100 gil more: the aetheryte costs 120, so nothing is asked at all.
        Assert.Null(TeleportAsk.InThisZone(options, here, goal, Times, mayFly: false, gilLeft: 100, new Estimator(p => p.X < 1 ? 70f : 8f).Ask, null, 0));
        // Two aetherytes, the nearer one too dear: the other, if it still saves enough.
        var two = new[] { At(1, 650, 0, gil: 120), At(2, 560, 0, gil: 90) };
        var cheaper = TeleportAsk.InThisZone(two, here, goal, Times, mayFly: false, gilLeft: 100, new Estimator(p => p.X < 1 ? 70f : p.X > 600 ? 8f : 12f).Ask, null, 0)!;
        Assert.Equal(2u, cheaper.Tick(0)!.Chosen!.Id);
    }

    [Fact]
    public void InsideTheZoneATeleportATicketPaysForIsAskedAboutWithNoGilLeft()
    {
        var goal = new Vector3(600, 0, 0);
        var dear = At(1, 650, 0, gil: 300);
        TeleportAsk? Ask(TeleportOption option, long gilLeft)
            => TeleportAsk.InThisZone([option], Vector3.Zero, goal, Times, mayFly: false, gilLeft, new Estimator(p => p.X < 1 ? 70f : 8f).Ask, null, 0);

        Assert.Equal(1u, Ask(dear with { ByTicket = true }, gilLeft: 0)!.Tick(0)!.Chosen!.Id);
        Assert.Null(Ask(dear, gilLeft: 299));
    }

    [Fact]
    public void InsideTheZoneNothingIsAskedWhereNoTeleportCouldHelp()
    {
        var options = new[] { At(1, 650, 0) };
        var map = new Estimator(_ => 1f);
        // A short trip: its straight line takes less than the saving a teleport must make.
        Assert.Null(TeleportAsk.InThisZone(options, Vector3.Zero, new Vector3(150, 0, 0), Times, mayFly: false, gilLeft: null, map.Ask, null, 0));
        // Every aetheryte further from the goal than the character.
        Assert.Null(TeleportAsk.InThisZone([At(1, -900, 0)], Vector3.Zero, new Vector3(600, 0, 0), Times, mayFly: false, gilLeft: null, map.Ask, null, 0));
        // No gil left for any of them.
        Assert.Null(TeleportAsk.InThisZone(options, Vector3.Zero, new Vector3(600, 0, 0), Times, mayFly: false, gilLeft: 0, map.Ask, null, 0));
        Assert.Empty(map.Asked);
        // Without the map's times the straight lines decide: 600 yalms ridden against a teleport and 50.
        var straight = TeleportAsk.InThisZone(options, Vector3.Zero, new Vector3(600, 0, 0), Times, mayFly: false, gilLeft: null, estimate: null, null, 0)!;
        Assert.Equal(1u, straight.Tick(0)!.Chosen!.Id);
    }

    [Fact]
    public void TheTableAnswersWhereTheMapHasNoTimeBeforeTheStraightLine()
    {
        var goal = new Vector3(300, 0, 0);
        var options = new[] { At(1, 280, 40), At(2, 100, 0) };
        // No saved map (null for all); the table knows aetheryte 1 is slow (behind the mountain).
        var map = new Estimator(_ => null);
        Func<TeleportOption, TravelTime?> table = o => o.Id == 1 ? new TravelTime(90, TravelSource.Table) : null;
        var pick = TeleportAsk.ToAnotherZone(options, goal, Times, mayFly: true, map.Ask, Task.FromResult<Func<TeleportOption, TravelTime?>?>(table), now: 0).Tick(0)!;
        Assert.Equal(2u, pick.Chosen!.Id);
        Assert.Equal(TravelSource.Table, pick.Considered.Single(c => c.Option.Id == 1).Time!.Value.Source);
        Assert.Equal(TravelSource.Straight, pick.Considered.Single(c => c.Option.Id == 2).Time!.Value.Source);
    }

    [Fact]
    public void InsideTheZoneTheTimeWithoutATeleportIsTheStraightLineWhenAnAetherytesIs()
    {
        // The map answers from where the character stands (a real plan, 70 s) but not from the aetheryte (its tiles not built in time): its
        // straight line would be weighed against a real plan, which leans towards paying for a slower teleport. Both go by the straight line.
        var here = new Vector3(0, 0, 0);
        var goal = new Vector3(600, 0, 0);
        var options = new[] { At(1, 650, 0) };
        var map = new Estimator(p => p.X < 1 ? 70f : null);
        var pick = TeleportAsk.InThisZone(options, here, goal, Times, mayFly: false, gilLeft: null, map.Ask, table: null, now: 0)!.Tick(0)!;
        Assert.Equal(TravelSource.Straight, pick.Without!.Value.Source);
        Assert.Equal(TravelTimes.Straight(600, Times, mayFly: false), pick.Without.Value.Seconds, 3);
        Assert.Contains("without a teleport 52 s, straight", pick.Line);
        // With the map's time from the aetheryte too, the real plan stands for both.
        var both = TeleportAsk.InThisZone(options, here, goal, Times, mayFly: false, gilLeft: null, new Estimator(p => p.X < 1 ? 70f : 8f).Ask, null, 0)!.Tick(0)!;
        Assert.Equal(new TravelTime(70f, TravelSource.Map), both.Without);
    }

    [Fact]
    public void TheTablesNoWayCountsOnlyWhereAnotherUnlockedAetheryteHasATime()
    {
        var goal = new Vector3(300, 0, 0);
        var options = new[] { At(1, 280, 40), At(2, 100, 0) };
        var map = new Estimator(_ => null);
        // The table has no way from aetheryte 1 (a locked aetheryte's ground lay next to the goal) and nothing for aetheryte 2: the "no way"
        // can't be trusted, so both go by the straight line, and the nearer is taken.
        Func<TeleportOption, TravelTime?> onlyNoWay = o => o.Id == 1 ? new TravelTime(float.PositiveInfinity, TravelSource.Table) : null;
        var unknown = TeleportAsk.ToAnotherZone(options, goal, Times, mayFly: true, map.Ask, Task.FromResult<Func<TeleportOption, TravelTime?>?>(onlyNoWay), 0).Tick(0)!;
        Assert.Equal(1u, unknown.Chosen!.Id);
        Assert.All(unknown.Considered, c => Assert.Equal(TravelSource.Straight, c.Time!.Value.Source));
        // Aetheryte 2 (unlocked) has a time in the table: the goal's ground is its, and aetheryte 1 has no way from there.
        Func<TeleportOption, TravelTime?> joined = o => new TravelTime(o.Id == 1 ? float.PositiveInfinity : 60f, TravelSource.Table);
        var noWay = TeleportAsk.ToAnotherZone(options, goal, Times, mayFly: true, map.Ask, Task.FromResult<Func<TeleportOption, TravelTime?>?>(joined), 0).Tick(0)!;
        Assert.Equal(2u, noWay.Chosen!.Id);
        Assert.Contains("no way from there", noWay.Considered.Single(c => c.Option.Id == 1).LeftOut);
    }
}
