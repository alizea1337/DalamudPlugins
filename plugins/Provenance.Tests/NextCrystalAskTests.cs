using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Move;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>Another crystal of the zone after the map's "no way there" at the one just used (<see cref="NextCrystalAsk"/>).</summary>
public class NextCrystalAskTests
{
    private static readonly TeleportOption Dome = new(1, "Dome", new Vector3(10, 0, 0), 287);
    private static readonly TeleportOption Shore = new(2, "Shore", new Vector3(500, 0, 0), 300);
    private static readonly TeleportOption Hill = new(3, "Hill", new Vector3(-500, 0, 0), 300);

    private List<Vector3> asked = new();

    private NextCrystalAsk? Ask(Task<IReadOnlyList<float?>?>? answer, long spendable = long.MaxValue, params TeleportOption[] options)
        => NextCrystalAsk.Start(options, id => id == Dome.Id, spendable, (froms, _) => { asked = new(froms); return answer; }, now: 100);

    private static Task<IReadOnlyList<float?>?> Times(params float?[] seconds) => Task.FromResult<IReadOnlyList<float?>?>(seconds);

    [Fact]
    public void TheCrystalJustUsedIsLeftOutAndTheOneWithTheQuickestWayIsTaken()
    {
        var ask = Ask(Times(60, 44), options: [Dome, Shore, Hill]);
        Assert.Equal([Shore.At!.Value, Hill.At!.Value], asked);
        Assert.True(ask!.Tick(100, out var next));
        Assert.Equal(Hill, next);
    }

    [Fact]
    public void WithNoWayOnTheMapFromAnyOtherCrystalNothingIsOffered()
    {
        Assert.True(Ask(Times(float.PositiveInfinity, null), options: [Dome, Shore, Hill])!.Tick(100, out var next));
        Assert.Null(next);
        Assert.True(Ask(Task.FromResult<IReadOnlyList<float?>?>(null), options: [Dome, Shore])!.Tick(100, out next));
        Assert.Null(next);
        Assert.True(Ask(null, options: [Dome, Shore])!.Tick(100, out next));
        Assert.Null(next);
    }

    [Fact]
    public void NothingIsAskedWithoutAnotherCrystalOrForOneThatCostsMoreThanMayBeSpent()
    {
        Assert.Null(Ask(Times(1), options: [Dome]));
        Assert.Null(Ask(Times(1), spendable: 299, Dome, Shore));
        Assert.NotNull(Ask(Times(1), spendable: 300, Dome, Shore));
        Assert.Null(Ask(Times(1), options: [Dome, Shore with { At = null }]));
    }

    [Fact]
    public void AnAnswerThatDoesNotComeIsWaitedForOnlySoLong()
    {
        var ask = Ask(new TaskCompletionSource<IReadOnlyList<float?>?>().Task, options: [Dome, Shore])!;
        Assert.False(ask.Tick(100 + TeleportAsk.MapWait - 0.1, out _));
        Assert.True(ask.Tick(100 + TeleportAsk.MapWait, out var next));
        Assert.Null(next);
    }
}
