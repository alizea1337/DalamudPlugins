using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Into a zone from outside it (<see cref="WaysIn"/>): by a town's aethernet to a gate, or over a zone line from next door, held against
/// the zone's own aetherytes by time. Only where it plainly saves time, and never where nothing is known to hold it against.
/// </summary>
public class WaysInTests
{
    private const uint Field = 141, Town = 130, NextDoor = 145;
    private static readonly TripTimeModel Times = new() { TeleportSeconds = 9f };
    private static readonly ZoneBorder Line = new(NextDoor, Field, new Vector3(-100, 0, 0), new Vector3(900, 0, 0));

    private static TeleportOption Own(uint id, long gil = 100) => new(id, $"Aetheryte {id}", new Vector3(id, 0, 0), gil);
    private static TeleportOption Gate(uint id, long gil = 100) => Own(id, gil) with { Then = new WayOn(40, null, 12) };
    private static TeleportOption OverLine(uint id) => Own(id) with { Then = new WayOn(0, Line, 30) };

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
    public void AZoneLineHasToSaveMoreAndIsHeldAgainstTheHopsWhereTheZoneHasNoAetheryte()
    {
        Assert.Equal(1u, Choose([Own(1), OverLine(8)], (1, 60), (8, 16)).Chosen!.Id);
        Assert.Equal(8u, Choose([Own(1), OverLine(8)], (1, 60), (8, 15)).Chosen!.Id);
        Assert.Equal(9u, Choose([Gate(9), OverLine(8)], (9, 60), (8, 28)).Chosen!.Id);
        Assert.Equal(8u, Choose([Gate(9), OverLine(8)], (9, 60), (8, 27)).Chosen!.Id);
        Assert.Equal(7u, Choose([Gate(9), Gate(7)], (9, 60), (7, 50)).Chosen!.Id);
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
        Assert.Equal(1u, Choose([Own(1, gil: 500), Gate(9), OverLine(8)], (9, 10), (8, 1)).Chosen!.Id);
        // Known to have no way, it is no match for a gate that has one.
        Assert.Equal(9u, Choose([Own(1), Gate(9)], (1, float.PositiveInfinity), (9, 200)).Chosen!.Id);
    }

    [Fact]
    public void FromTheTownItselfTheHopNeedsNoTeleport()
    {
        Assert.Equal(Times.Link(Provenance.Core.Logic.Nav.Ground.LinkKind.Shard) + AethernetChoice.HopOverhead, WaysIn.ByHop(40, Times, null).Seconds, 0.01f);
        Assert.Equal(WaysIn.ByHop(40, Times, null).Seconds + 60 * TravelTimes.Winding / 6 - 9, WaysIn.ByHop(40, Times, 60).Seconds, 0.01f);
    }

    [Fact]
    public async Task OnlyAnAetheryteKnownToHaveAWayToTheLineLeadsOverIt()
    {
        List<TeleportOption> nextDoor = [Own(1), Own(2), Own(3)];
        Func<TeleportOption, TravelTime?> toLine = o => o.Id switch { 1 => new TravelTime(25, TravelSource.Table), 2 => new TravelTime(float.PositiveInfinity, TravelSource.Table), _ => null };
        var ways = await WaysIn.WithLines([Gate(9)], [(Line, nextDoor, Task.FromResult<Func<TeleportOption, TravelTime?>?>(toLine)), (Line, nextDoor, Task.FromResult<Func<TeleportOption, TravelTime?>?>(null))]);

        Assert.Equal(2, ways.Count);
        Assert.Equal((1u, Line.Arrival), (ways[1].Id, ways[1].At!.Value));
        Assert.Equal(new WayOn(0, Line, 25 + WaysIn.CrossingSeconds), ways[1].Then);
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

    [Fact]
    public void OnTheGroundAnUnmeasuredWayFromAGateCountsAsAWindingOne()
    {
        var straight = TravelTimes.StraightTo(new Vector3(1000, 0, 0), Times, mayFly: false);
        var own = straight(Own(1) with { At = default(Vector3) })!.Value.Seconds;
        Assert.Equal(own * TravelTimes.Winding, straight(Gate(9) with { At = default(Vector3) })!.Value.Seconds, 0.01f);
        var flown = TravelTimes.StraightTo(new Vector3(1000, 0, 0), Times, mayFly: true);
        Assert.Equal(flown(Own(1) with { At = default(Vector3) }), flown(Gate(9) with { At = default(Vector3) }));
    }
}
