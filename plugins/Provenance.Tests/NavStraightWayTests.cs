using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

/// <summary>Straight on over open ground and through open air: no seed bends a long straight stretch.</summary>
public class NavStraightWayTests
{
    private sealed class OpenMaps : ITripMaps
    {
        public Task<NavAnswer<GroundPath?>> Walk(Vector3 from, Vector3 to, CancellationToken cancel)
            => Task.FromResult(new NavAnswer<GroundPath?>(NavStatus.Ready, new GroundPath(PathEnd.Complete, [from, to], polygons: 2)));
        public Task<NavStatus> FlightReady(CancellationToken cancel) => Task.FromResult(NavStatus.Ready);
        public Vector3? Lift(Vector3 point, AirMode mode) => point with { Y = MathF.Max(point.Y, 30) };
        public Vector3? AirNear(Vector3 point, AirMode mode, Vector3 from) => point with { Y = MathF.Max(point.Y, 30) };
        /// <summary>A flight's first corners and the one over its landing stay as they are whatever is done to it: a long stretch lies between them.</summary>
        public AirPath Fly(Vector3 from, Vector3 to, AirMode mode)
            => new(AirEnd.Complete, AirReason.None, [.. new[] { 0, 0.1f, 0.2f, 0.8f, 1 }.Select(at => new AirPoint(Vector3.Lerp(from, to, at), AirMedium.Air))], Vector3.Distance(from, to), 5);
        public NavAnswer<float?> GroundUnder(Vector3 point, float depth) => new(NavStatus.Ready, 0f);
        public bool? SmallIsland(Vector3 point) => false;
        public bool GroundTurnClear(Vector3 from, Vector3 to) => true;
        public bool GroundPathClear(IReadOnlyList<Vector3> points) => true;
        public bool AirTurnClear(Vector3 from, Vector3 to) => true;
        public WallRoom? WallDistance(Vector3 point, float reach) => new WallRoom(point, reach);
        public SideRoom? FreeWidth(Vector3 from, Vector3 to, float reach) => new SideRoom(reach, reach);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ALongStraightStretchStaysStraightWithEverySeed(bool mounted, bool flying)
    {
        var height = flying ? 30 : 0;
        Vector3 from = new(0, height, 0), to = new(0, flying ? 0 : height, 300);
        var request = new TripRequest(from, to, 1f, MayFly: flying, MayMount: mounted, Mounted: mounted, Flying: flying, Diving: false);
        for (var seed = 1; seed <= 20; seed++)
        {
            var plan = await TripPlanner.Plan(new OpenMaps(), request, CancellationToken.None, [], new TripVariation(seed));
            Assert.Null(plan.Failure);
            Assert.Equal(flying ? RouteKind.Flight : RouteKind.Ground, plan.Kind);
            Assert.All(plan.Legs.SelectMany(l => l.Points), p => Assert.InRange(MathF.Abs(p.X), 0, 0.001f));
        }
    }
}
