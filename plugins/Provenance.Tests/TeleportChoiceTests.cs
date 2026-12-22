using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The teleport choice: which aetheryte a teleport goes to, or none. The quickest way to the goal wins (the teleport and the time from the
/// aetheryte); within 5 seconds of it the cheaper aetheryte; no draw. Inside the zone the character is in, a teleport only when it saves at
/// least 20 seconds over the trip without one and the run's gil limit allows it. The time from each aetheryte comes from the best source
/// that answers: the zone's saved map, the shipped table, the straight line.
/// </summary>
public class TeleportChoiceTests
{
    private const float Teleport = 8.5f;

    private static TeleportOption Aetheryte(uint id, float x, long gil) => new(id, $"Aetheryte {id}", new Vector3(x, 0, 0), gil);

    /// <summary>Times from each aetheryte by its id, all from one source.</summary>
    private static Func<TeleportOption, TravelTime?> Times(params (uint Id, float Seconds)[] times)
        => o => times.FirstOrDefault(t => t.Id == o.Id) is { Id: not 0 } t ? new TravelTime(t.Seconds, TravelSource.Map) : null;

    [Fact]
    public void TheQuickestWayWins()
    {
        var options = new[] { Aetheryte(1, 0, 100), Aetheryte(2, 50, 100), Aetheryte(3, 90, 100) };
        var pick = TeleportChoice.Choose(options, Times((1, 60), (2, 31), (3, 44)), Teleport);
        Assert.Equal(2u, pick.Chosen!.Id);
    }

    [Fact]
    public void WithinFiveSecondsTheCheaperOneIsTakenBeyondThatTheQuickest()
    {
        var options = new[] { Aetheryte(1, 0, 400), Aetheryte(2, 50, 150) };
        // 4.9 seconds slower but 250 gil cheaper: the cheaper.
        Assert.Equal(2u, TeleportChoice.Choose(options, Times((1, 30), (2, 34.9f)), Teleport).Chosen!.Id);
        // 5.5 seconds slower: the quicker, whatever it costs.
        Assert.Equal(1u, TeleportChoice.Choose(options, Times((1, 30), (2, 35.5f)), Teleport).Chosen!.Id);
        // Two equally cheap within the window: the quicker of them.
        var same = new[] { Aetheryte(1, 0, 100), Aetheryte(2, 50, 100), Aetheryte(3, 90, 300) };
        Assert.Equal(2u, TeleportChoice.Choose(same, Times((1, 33), (2, 31), (3, 30)), Teleport).Chosen!.Id);
    }

    [Fact]
    public void InTheCurrentZoneATeleportOnlyWhenItSavesTwentySeconds()
    {
        var options = new[] { Aetheryte(1, 0, 100) };
        var without = new TravelTime(60, TravelSource.Map);
        // 8.5 + 31 = 39.5: saves 20.5 seconds.
        Assert.Equal(1u, TeleportChoice.Choose(options, Times((1, 31)), Teleport, without).Chosen!.Id);
        // 8.5 + 32 = 40.5: saves 19.5, not enough.
        var close = TeleportChoice.Choose(options, Times((1, 32)), Teleport, without);
        Assert.Null(close.Chosen);
        Assert.Contains("under 20", close.Line);
    }

    [Fact]
    public void NothingIsChosenWhenTheTripIsQuickerWithout()
    {
        var options = new[] { Aetheryte(1, 0, 100), Aetheryte(2, 50, 80) };
        var pick = TeleportChoice.Choose(options, Times((1, 25), (2, 40)), Teleport, new TravelTime(20, TravelSource.Map));
        Assert.Null(pick.Chosen);
        Assert.Contains("none", pick.Line);
    }

    [Fact]
    public void InTheCurrentZoneTheRunsGilLimitDecidesWhatMayBeTaken()
    {
        var options = new[] { Aetheryte(1, 0, 300), Aetheryte(2, 50, 120) };
        var without = new TravelTime(120, TravelSource.Map);
        var times = Times((1, 20), (2, 40));
        // No limit: the quickest (20 seconds quicker, beyond the 5-second window).
        Assert.Equal(1u, TeleportChoice.Choose(options, times, Teleport, without, gilLeft: null).Chosen!.Id);
        // 200 gil left: the quickest costs more, the other still saves enough.
        var limited = TeleportChoice.Choose(options, times, Teleport, without, gilLeft: 200);
        Assert.Equal(2u, limited.Chosen!.Id);
        Assert.Contains("200 gil left", limited.Line);
        // 100 left: neither.
        Assert.Null(TeleportChoice.Choose(options, times, Teleport, without, gilLeft: 100).Chosen);
        // Another zone: the limit isn't the choice's to apply (the trip can't get there otherwise).
        Assert.Equal(1u, TeleportChoice.Choose(options, times, Teleport, without: null, gilLeft: 100).Chosen!.Id);
    }

    [Fact]
    public void ToAnotherZoneAnAetheryteTheBagsCanPayForIsPreferred()
    {
        var options = new[] { Aetheryte(1, 0, 300), Aetheryte(2, 50, 120) };
        var times = Times((1, 20), (2, 60));
        // Enough for either: the quickest.
        Assert.Equal(1u, TeleportChoice.Choose(options, times, Teleport, gilInBags: 300).Chosen!.Id);
        // Enough only for the slower one: that one, and the log says why.
        var short_ = TeleportChoice.Choose(options, times, Teleport, gilInBags: 299);
        Assert.Equal(2u, short_.Chosen!.Id);
        Assert.Contains("299 gil in the bags", short_.Line);
        // For neither: the quickest as before, since a ticket may still pay for it.
        Assert.Equal(1u, TeleportChoice.Choose(options, times, Teleport, gilInBags: 100).Chosen!.Id);
        // One without a way to the goal is never taken for its price.
        Assert.Equal(1u, TeleportChoice.Choose(options, Times((1, 20), (2, float.PositiveInfinity)), Teleport, gilInBags: 200).Chosen!.Id);
        // No time known for any: the cheapest, as before.
        Assert.Equal(2u, TeleportChoice.Choose(options, _ => null, Teleport, gilInBags: 10).Chosen!.Id);
    }

    [Fact]
    public void TheRescueTakesTheNearestAetheryteTheTableDoesNotRuleOut()
    {
        var goal = new Vector3(100, 0, 0);
        var near = Aetheryte(1, 90, 100);
        var far = Aetheryte(2, 10, 100);
        TravelTime Table(float seconds) => new(seconds, TravelSource.Table);
        // The nearer one has no way to the goal on the ground, the other has.
        Assert.Equal(2u, TeleportChoice.Rescue([near, far], goal, o => Table(o.Id == 1 ? float.PositiveInfinity : 40), long.MaxValue)!.Id);
        // Both have a way: the nearer, however long the table says it takes.
        Assert.Equal(1u, TeleportChoice.Rescue([near, far], goal, o => Table(o.Id == 1 ? 90 : 40), long.MaxValue)!.Id);
        // A no-way that stands alone may be the table's mistake, and no table says nothing: the nearer.
        Assert.Equal(1u, TeleportChoice.Rescue([near, far], goal, o => o.Id == 1 ? Table(float.PositiveInfinity) : null, long.MaxValue)!.Id);
        Assert.Equal(1u, TeleportChoice.Rescue([near, far], goal, null, long.MaxValue)!.Id);
        // One whose place isn't known comes last.
        Assert.Equal(2u, TeleportChoice.Rescue([new TeleportOption(3, "C", null, 1), far], goal, null, long.MaxValue)!.Id);
        Assert.Null(TeleportChoice.Rescue([], goal, null, long.MaxValue));
    }

    [Fact]
    public void ATeleportHeldBackIsLeftOutOnlyWhereTheTableKnowsNoWayFromIt()
    {
        var held = Aetheryte(1, 90, 100);
        var other = Aetheryte(2, 10, 100);
        TravelTime Table(float seconds) => new(seconds, TravelSource.Table);
        Assert.True(TeleportChoice.NoWay(held, [held, other], o => Table(o.Id == 1 ? float.PositiveInfinity : 40)));
        Assert.False(TeleportChoice.NoWay(other, [held, other], o => Table(o.Id == 1 ? float.PositiveInfinity : 40)));
        // A long way is still a way; no way from any may be the table's mistake; no table says nothing.
        Assert.False(TeleportChoice.NoWay(held, [held, other], o => Table(o.Id == 1 ? 900 : 40)));
        Assert.False(TeleportChoice.NoWay(held, [held, other], _ => Table(float.PositiveInfinity)));
        Assert.False(TeleportChoice.NoWay(held, [held, other], _ => null));
        Assert.False(TeleportChoice.NoWay(held, [held, other], null));
    }

    [Fact]
    public void TheRescueTakesNoAetheryteThatCostsMoreThanMayBeSpent()
    {
        var goal = new Vector3(100, 0, 0);
        var near = Aetheryte(1, 90, 300);
        var far = Aetheryte(2, 10, 200);
        TravelTime Table(float seconds) => new(seconds, TravelSource.Table);
        Assert.Equal(1u, TeleportChoice.Rescue([near, far], goal, null, spendable: 300)!.Id);
        // 200 gil to spend: the nearest costs more, so the next one that doesn't.
        Assert.Equal(2u, TeleportChoice.Rescue([near, far], goal, null, spendable: 200)!.Id);
        Assert.Null(TeleportChoice.Rescue([near, far], goal, null, spendable: 199));
        // One that is cheap enough but known to have no way to the goal isn't paid for because the one that has a way is too dear.
        Assert.Null(TeleportChoice.Rescue([near, far], goal, o => Table(o.Id == 2 ? float.PositiveInfinity : 40), spendable: 200));
    }

    [Fact]
    public void ATeleportATicketPaysForIsHeldBackByNoGil()
    {
        var goal = new Vector3(100, 0, 0);
        var near = Aetheryte(1, 90, 300) with { ByTicket = true };
        var far = Aetheryte(2, 10, 200);
        // The rescue: nothing left to spend, and the ticket pays the nearest.
        Assert.Equal(1u, TeleportChoice.Rescue([near, far], goal, null, spendable: 0)!.Id);
        // Within the zone, with nothing left under the limit; the log says what paid.
        var inZone = TeleportChoice.Choose([near, far], Times((1, 10), (2, 12)), Teleport, new TravelTime(90, TravelSource.Map), gilLeft: 0);
        Assert.Equal(1u, inZone.Chosen!.Id);
        Assert.Contains("300 gil by ticket", inZone.Line);
        // To another zone, with gil for the other one only: the quicker one isn't left out for its price.
        Assert.Equal(1u, TeleportChoice.Choose([near, far], Times((1, 10), (2, 30)), Teleport, gilInBags: 200).Chosen!.Id);
    }

    [Fact]
    public void OfTwoAboutAsQuickTheOnePaidInGilGoesBeforeATicketAndOfTwoTicketsTheQuicker()
    {
        // A ticket pays from the player's own gil allowance on: 400 gil is less to them than the ticket the dearer one takes.
        var gil = Aetheryte(1, 0, 400);
        var ticket = Aetheryte(2, 50, 600) with { ByTicket = true };
        Assert.Equal(1u, TeleportChoice.Choose([gil, ticket], Times((1, 34), (2, 30)), Teleport).Chosen!.Id);
        Assert.Equal(2u, TeleportChoice.Choose([gil, ticket], Times((1, 36), (2, 30)), Teleport).Chosen!.Id);
        // Either costs one ticket, whatever its price in gil.
        Assert.Equal(2u, TeleportChoice.Choose([gil with { ByTicket = true }, ticket], Times((1, 34), (2, 30)), Teleport).Chosen!.Id);
    }

    [Fact]
    public void WithoutAnyTravelTimeAnotherZoneTakesTheCheapestAndTheCurrentZoneNone()
    {
        var options = new[] { new TeleportOption(1, "A", null, 300), new TeleportOption(2, "B", null, 120) };
        Assert.Equal(2u, TeleportChoice.Choose(options, Times(), Teleport).Chosen!.Id);
        Assert.Null(TeleportChoice.Choose(options, Times(), Teleport, new TravelTime(500, TravelSource.Straight)).Chosen);
        // An aetheryte with no time (no known place, no table entry) is never preferred to one with a time.
        var mixed = new[] { new TeleportOption(1, "A", null, 50), Aetheryte(2, 50, 400) };
        Assert.Equal(2u, TeleportChoice.Choose(mixed, Times((2, 40)), Teleport).Chosen!.Id);
    }

    [Fact]
    public void TheTimeComesFromTheSavedMapThenTheTableThenTheStraightLine()
    {
        var goal = new Vector3(400, 0, 0);
        var times = new TripTimeModel();
        var options = new[] { Aetheryte(1, 0, 100), Aetheryte(2, 100, 100), Aetheryte(3, 200, 100) };
        Func<TeleportOption, TravelTime?> map = o => o.Id == 1 ? new TravelTime(70, TravelSource.Map) : null;
        Func<TeleportOption, TravelTime?> table = o => o.Id <= 2 ? new TravelTime(55, TravelSource.Table) : null;
        var inOrder = TravelTimes.InOrder(map, table, TravelTimes.StraightTo(goal, times, mayFly: true));
        Assert.Equal(new TravelTime(70, TravelSource.Map), inOrder(options[0]));
        Assert.Equal(new TravelTime(55, TravelSource.Table), inOrder(options[1]));
        var straight = inOrder(options[2])!.Value;
        Assert.Equal(TravelSource.Straight, straight.Source);
        // 200 yalms flown at 20 a second, after mounting, taking off and landing.
        Assert.Equal(times.MountSeconds + times.TakeOffSeconds + times.LandSeconds + 200 / times.FlySpeed, straight.Seconds, 3);
        // Where flying isn't unlocked, the riding speed; a short way, run.
        Assert.Equal(times.MountSeconds + 200 / times.RideSpeed, TravelTimes.StraightTo(goal, times, mayFly: false)(options[2])!.Value.Seconds, 3);
        Assert.Equal(30 / times.RunSpeed, TravelTimes.StraightTo(new Vector3(30, 0, 0), times, mayFly: true)(options[0])!.Value.Seconds, 3);
        // No source at all, or no place to measure from: none.
        Assert.Null(TravelTimes.InOrder(null, null)(options[0]));
        Assert.Null(TravelTimes.StraightTo(goal, times, true)(new TeleportOption(9, "X", null, 1)));
        // The log names the source of each time.
        var line = TeleportChoice.Choose(options, inOrder, Teleport).Line;
        Assert.Contains("map", line);
        Assert.Contains("table", line);
        Assert.Contains("straight", line);
    }

    [Fact]
    public void TheLogLineNamesEachAetheryteWithItsTimeSourceAndPriceAndTheChoice()
    {
        var options = new[] { Aetheryte(1, 0, 400), Aetheryte(2, 50, 150) };
        var line = TeleportChoice.Choose(options, Times((1, 30), (2, 34)), Teleport).Line;
        Assert.Contains("Aetheryte 1 39 s (map, 400 gil)", line);
        Assert.Contains("Aetheryte 2 43 s (map, 150 gil)", line);
        Assert.EndsWith("-> Aetheryte 2", line);
    }
}
