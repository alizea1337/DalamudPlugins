using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public class NodeTourTimeTests
{
    private static readonly Vector3[] Stops = [Vector3.UnitX, Vector3.UnitZ];
    private static readonly DateTime Now = DateTime.UnixEpoch;

    [Fact]
    public void TheMapIsAskedOncePerDestinationWithoutPricingSelfTrips()
    {
        var calls = 0;
        var ask = new NodeTourAsk(Vector3.Zero, Stops, Now, (goal, from, _) =>
        {
            calls++;
            Assert.DoesNotContain(goal, from);
            Assert.Equal(Vector3.Zero, from[0]);
            return Task.FromResult<IReadOnlyList<float?>?>(goal == Stops[0] ? [1, 2] : [5, 60]);
        });

        Assert.True(ask.TryOrder(Now, Vector3.Zero, Stops, out var order));
        Assert.Equal(new[] { 1, 0 }, order);
        Assert.Equal(2, calls);
    }

    [Fact]
    public void LateOrStaleAnswersLeaveTheExistingOrderAlone()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<float?>?>();
        CancellationToken token = default;
        NodeTourAsk Start() => new(Vector3.Zero, Stops, Now, (_, _, cancel) => { token = cancel; return pending.Task; });
        var ask = Start();
        Assert.True(ask.Waiting(Now));
        Assert.False(ask.Waiting(Now.AddSeconds(1)));
        Assert.False(ask.TryOrder(Now, Vector3.Zero, Stops, out _));
        Assert.True(ask.TryOrder(Now.AddSeconds(1), Vector3.Zero, Stops, out var late));
        Assert.Null(late);
        Assert.True(token.IsCancellationRequested);

        ask = Start();
        Assert.True(ask.TryOrder(Now, Vector3.Zero, [Stops[1], Stops[0]], out var changed));
        Assert.Null(changed);
        Assert.True(token.IsCancellationRequested);
        ask = Start();
        Assert.True(ask.TryOrder(Now, Vector3.UnitZ * 10, Stops, out var moved));
        Assert.Null(moved);
        Assert.True(token.IsCancellationRequested);
    }

    [Fact]
    public void ADisconnectedTourStillDefersAnImpossibleFirstLegWithoutDiscardingTheStop()
    {
        var ask = new NodeTourAsk(Vector3.Zero, Stops, Now, (goal, _, _) =>
            Task.FromResult<IReadOnlyList<float?>?>(goal == Stops[0] ? [float.PositiveInfinity, null] : [5, 6]));

        Assert.True(ask.TryOrder(Now, Vector3.Zero, Stops, out var order));
        Assert.Equal(new[] { 1, 0 }, order);
    }

    [Fact]
    public void MissingMapDataNeverRulesOutAStop()
    {
        var ask = new NodeTourAsk(Vector3.Zero, Stops, Now, (_, _, _) => Task.FromResult<IReadOnlyList<float?>?>([null, 1]));
        Assert.True(ask.TryOrder(Now, Vector3.Zero, Stops, out var order));
        Assert.Null(order);
    }

    [Fact]
    public void TheQuickestTourCanStartFurtherAwayAndUsesOneWayCosts()
    {
        // Start -> A costs one second, but getting back up the cliff from A takes a minute.
        float[,] seconds = { { 1, 4, 8 }, { 0, 60, 60 }, { 2, 0, 1 }, { 1, 20, 0 } };
        Assert.Equal(new[] { 1, 2, 0 }, NodeTour.ByTime(seconds));
    }

    [Fact]
    public void AnImpossibleCrossingCanBeAvoidedAndAnImpossibleTourHasNoOrder()
    {
        float[,] seconds = { { 1, 5 }, { 0, float.PositiveInfinity }, { 2, 0 } };
        Assert.Equal(new[] { 1, 0 }, NodeTour.ByTime(seconds));
        seconds[2, 0] = float.PositiveInfinity;
        Assert.Null(NodeTour.ByTime(seconds));
    }
}
