using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.SavedPlaces;

namespace Provenance.Core.Workers;

/// <summary>Saved Place floor checks for this ward visit. The framework thread polls; map searches run in the background.</summary>
internal sealed class YardPlaces(NavMaps maps) : IDisposable
{
    private static readonly NavAnswer<Vector3?> Waiting = new(NavStatus.NotReady, null);
    private readonly Dictionary<int, Search> searches = new();
    private CancellationTokenSource lifetime = new();
    private long revision = -1, groundRevision = -1;

    private sealed record Search(Vector3 Saved, float Radius, Vector3 From, DateTime Started, CancellationToken Token, Task<NavAnswer<Vector3?>> Task);

    internal NavAnswer<Vector3?> Resolve(SavedPlace place, Vector3 from)
        => Resolve(place, from, out _);

    internal NavAnswer<Vector3?> Resolve(SavedPlace place, Vector3 from, out DateTime? searchDeadline)
    {
        searchDeadline = null;
        var current = maps.YardRevision;
        var ground = maps.Ground?.Revision ?? -1;
        if (revision != current || groundRevision != ground)
        {
            lifetime.Cancel();
            lifetime.Dispose();
            lifetime = new();
            searches.Clear();
            revision = current;
            groundRevision = ground;
        }
        var saved = new Vector3(place.X, place.Y, place.Z);
        var radius = YardSpot.Radius(place.Radius, SavedPlace.DefaultRadius);
        var ready = maps.YardReady(Services.ClientState.TerritoryType, saved, radius + YardSpot.Step);
        if (ready != NavStatus.Ready) return new(ready, null);
        if (PlaceReach.WardHere() != maps.CurrentYard) return Waiting;
        if (searches.TryGetValue(place.Id, out var last) && last.Saved == saved && last.Radius == radius)
        {
            if (!last.Task.IsCompleted)
            {
                searchDeadline = last.Token.IsCancellationRequested ? DateTime.MinValue : last.Started + YardSpot.SearchLimit;
                return Waiting;
            }
            var found = last.Task.GetAwaiter().GetResult();
            if (found.Status == NavStatus.NotReady && last.Token.IsCancellationRequested)
            {
                searches.Remove(place.Id);
                searchDeadline = DateTime.MinValue;
                return Waiting;
            }
            if (found.Value is { } floor && YardSpot.At(floor, from)) return found;
            if (Vector3.DistanceSquared(last.From, from) <= 1f
                && (found.Status != NavStatus.NotReady || DateTime.UtcNow - last.Started < TimeSpan.FromMilliseconds(350)))
                return found;
        }
        var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var started = DateTime.UtcNow;
        searchDeadline = started + YardSpot.SearchLimit;
        stop.CancelAfter(YardSpot.SearchLimit);
        var token = stop.Token;
        var query = Task.Run(async () =>
        {
            using (stop)
            {
                try
                {
                    return await YardSpot.Find(saved, radius, p => maps.NearestJoined(p, YardSpot.Step, GroundSettings.Game.PlacedClimb, from),
                        async floor => YardSpot.Reaches(await maps.FindTripPath(from, floor, TimeSpan.Zero, token).ConfigureAwait(false), from, floor),
                        token, p => maps.Nearest(p, YardSpot.Step, GroundSettings.Game.PlacedClimb)).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return Waiting; }
                catch (Exception e)
                {
                    Services.Log.Warning(e, "Could not check the furnished ground at a saved place");
                    return Waiting;
                }
            }
        });
        searches[place.Id] = new Search(saved, radius, from, started, token, query);
        return Waiting;
    }

    internal bool KnownBlocked(SavedPlace place, Vector3 from)
        => revision == maps.YardRevision && groundRevision == maps.Ground?.Revision
            && searches.TryGetValue(place.Id, out var last) && last.Saved == new Vector3(place.X, place.Y, place.Z)
            && last.Radius == YardSpot.Radius(place.Radius, SavedPlace.DefaultRadius) && Vector3.DistanceSquared(last.From, from) <= 1f
            && last.Task is { IsCompletedSuccessfully: true, Result: { IsReady: true, Value: null } };

    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
        searches.Clear();
    }
}
