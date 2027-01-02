using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Into a zone from outside it (<see cref="WaysIn"/>): by a town's aethernet to a gate, held against the zone's own aetherytes by time. Only
/// where it plainly saves time, never where nothing is known to hold it against, and never past the run's gil limit.
/// </summary>
public class WaysInTests
{
    private static readonly TripTimeModel Times = new() { TeleportSeconds = 9f };

    private static TeleportOption Own(uint id, long gil = 100) => new(id, $"Aetheryte {id}", new Vector3(id, 0, 0), gil);
    private static TeleportOption Gate(uint id, long gil = 100) => Own(id, gil) with { Then = new WayOn(40, 12) };

    private static TeleportPick Choose(TeleportOption[] options, params (uint Id, float Seconds)[] times)
        => TeleportChoice.Choose(options, o => times.FirstOrDefault(t => t.Id == o.Id) is { Id: not 0 } t ? new TravelTime(t.Seconds, TravelSource.Map) : null, 9);

    [Fact]
    public void AGateTownIsTakenWhereItSavesFiveSecondsWithItsHopCounted()
    {
        // From the field's own aetheryte 45 s; the hop's 12 s and 28 s from the gate: 5 s less.
        Assert.Equal(9u, Choose([Own(1), Gate(9)], (1, 45), (9, 28)).Chosen!.Id);
        // Two seconds quicker, or cheaper and hardly slower, isn't worth another loading screen.
        Assert.Equal(1u, Choose([Own(1), Gate(9)], (1, 45), (9, 31)).Chosen!.Id);
        Assert.Equal(1u, Choose([Own(1, gil: 400), Gate(9, gil: 50)], (1, 45), (9, 34)).Chosen!.Id);
    }

    [Fact]
    public void AGateIsHeldToTheGilLimitWithTheUsualWayToFallBackOn()
    {
        TeleportPick Left(long? gil) => TeleportChoice.Choose([Own(1, gil: 300), Gate(9, gil: 200)], o => new TravelTime(o.Id == 1 ? 60 : 10, TravelSource.Map), 9, gilLeft: gil);

        Assert.Equal(9u, Left(null).Chosen!.Id);
        Assert.Equal(9u, Left(500).Chosen!.Id);
        // The gate alone would fit, but not the zone's own aetheryte after it, should the gate let the trip down.
        Assert.Equal(1u, Left(499).Chosen!.Id);
        // The trip can't do without that one: it isn't held to the limit here.
        Assert.Equal(1u, Left(0).Chosen!.Id);
    }

    [Fact]
    public void WithNoWayInAtAllTheChoiceIsNoneAndSaysSo()
    {
        var ask = TeleportAsk.ToAnotherZone([], Vector3.Zero, TripTimeModel.Starting, mayFly: false, null, null, now: 0);
        Assert.Null(ask.Tick(0)!.Chosen);
        Assert.EndsWith("-> none", ask.Line);
    }

    [Fact]
    public void WithNoTimeKnownFromAnAetheryteOfItsOwnTheUsualTeleportIsTaken()
    {
        Assert.Equal(1u, Choose([Own(1, gil: 500), Gate(9)], (9, 10)).Chosen!.Id);
        // Known to have no way, it is no match for a gate that has one.
        Assert.Equal(9u, Choose([Own(1), Gate(9)], (1, float.PositiveInfinity), (9, 200)).Chosen!.Id);
    }

    [Fact]
    public void FromTheTownItselfTheHopNeedsNoTeleport()
    {
        Assert.Equal(Times.Link(Provenance.Core.Logic.Nav.Ground.LinkKind.Shard) + AethernetChoice.HopOverhead, WaysIn.ByHop(40, Times, null).Seconds, 0.01f);
        Assert.Equal(WaysIn.ByHop(40, Times, null).Seconds + 60 * WaysIn.Winding / 6 - 9, WaysIn.ByHop(40, Times, 60).Seconds, 0.01f);
    }

    [Fact]
    public void WhereTheMapAnsweredAWayInItFoundNoWayOnFromIsLeftOut()
    {
        var goal = new Vector3(300, 0, 0);
        TeleportOption own = Own(1) with { At = new Vector3(0, 0, 0) }, gate = Gate(9) with { At = new Vector3(290, 0, 0) };
        TeleportPick Pick(float? fromGate) => TeleportAsk.ToAnotherZone([own, gate], goal, Times, mayFly: true,
            (_, _) => Task.FromResult<IReadOnlyList<float?>?>([60f, fromGate]), table: null, now: 0).Tick(0)!;

        Assert.Equal(gate, Pick(5f).Chosen);
        // By the straight line it would have won.
        Assert.Equal(own, Pick(null).Chosen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhereTheMapDoesntAnswerInTimeNoWayInFromOutsideIsTaken(bool mayFly)
    {
        var goal = new Vector3(300, 0, 0);
        TeleportOption own = Own(1) with { At = new Vector3(0, 0, 0) }, gate = Gate(9) with { At = new Vector3(290, 0, 0) };
        Func<TeleportOption, TravelTime?> table = o => o.Id == 1 ? new TravelTime(90, TravelSource.Table) : null;
        var ask = TeleportAsk.ToAnotherZone([own, gate], goal, Times, mayFly,
            (_, _) => new TaskCompletionSource<IReadOnlyList<float?>?>().Task, Task.FromResult<Func<TeleportOption, TravelTime?>?>(table), now: 0);

        Assert.Null(ask.Tick(2.9));
        // By the straight line the gate would have won, though nothing says a way leads on from it.
        Assert.Equal(own, ask.Tick(3.1)!.Chosen);
    }
}
