using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Links;
using Provenance.Core.Logic.Nav.Maps;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The teleport choice's map times (<see cref="MapTravelTimes"/>) in game: on the live map for the zone the character is in (on the tiles
/// already built, <see cref="NavMaps.AskBuiltTilesOnly"/>, its waits held short, <see cref="LiveWait"/>), on the zone's saved map for another zone (<see cref="NavMaps.SavedMaps"/>, loaded within its budget and
/// kept for the session). Everything runs on the thread pool, one question at a time (a saved map loaded for one is never let go under
/// another); the caller waits for the answer a bounded time and goes on without it.
/// </summary>
public sealed class ZoneTravelTimes(NavMaps maps, Action<string> log)
{
    /// <summary>On the live map, all the plans of one question wait this long at most for tiles (unbuilt ground far off: no time from there).</summary>
    public static readonly TimeSpan LiveWait = TimeSpan.FromSeconds(2);

    /// <summary>A place is put on the ground within this across and this up or down (a map marker's height isn't known).</summary>
    private const float SnapAcross = 6f, SnapRise = 300f;

    private readonly SemaphoreSlim gate = new(1, 1);
    /// <summary>Questions waiting for their turn: they go before a map loaded ahead.</summary>
    private int waiting;
    /// <summary>The zone whose map was last asked for ahead: an earlier one not begun yet is dropped.</summary>
    private volatile uint ahead;

    /// <summary>
    /// The next stop's zone is known before the trip there begins: its saved map is loaded now, while the character still works, so the
    /// teleport choice doesn't wait for it. One zone, in the same queue as the questions, and only once none of them waits: a question is
    /// never held up by more than a load already running, and the map it uses is never let go for this one. Not while this zone's own map
    /// is being built (the two together would take more memory than either does today).
    /// </summary>
    public Task LoadAhead(uint zone)
    {
        ahead = zone;
        if (zone == 0 || zone == maps.Territory) return Task.CompletedTask;
        if (maps.Progress is { Phase: MapPhase.Reading or MapPhase.Building } or { Flight: FlightState.Waiting or FlightState.Building }) return Task.CompletedTask;
        return Task.Run(async () =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (ahead != zone || Volatile.Read(ref waiting) > 0 || zone == maps.Territory) return;
                log($"zone {zone}: its saved map ahead of the trip there");
                maps.SavedMaps.Get(zone);
            }
            catch (Exception e)
            {
                log($"zone {zone}: loading its saved map ahead failed ({e.GetType().Name})");
            }
            finally
            {
                gate.Release();
            }
        });
    }

    /// <summary>
    /// The planned seconds from each of <paramref name="froms"/> to <paramref name="goal"/> in <paramref name="zone"/> (null for one with no
    /// way found), or null for all when the zone has no map to plan on (not saved, too big, damaged, or saved without the flight map a trip
    /// with <paramref name="mayFly"/> needs). <paramref name="mayMount"/>: the zone allows riding (a town doesn't: its times are walked).
    /// <paramref name="exits"/>: the zone's exits, readable only where the character is.
    /// </summary>
    public Task<IReadOnlyList<float?>?> Estimate(uint zone, Vector3 goal, float range, IReadOnlyList<Vector3> froms, bool mayFly, TripTimeModel times,
        CancellationToken cancel, bool mayMount = true, IReadOnlyList<NavLink>? links = null, bool nodeTour = false,
        IReadOnlyList<ZoneExit>? exits = null)
        => Task.Run(async () =>
        {
            Interlocked.Increment(ref waiting);
            try { await gate.WaitAsync(cancel).ConfigureAwait(false); }
            finally { Interlocked.Decrement(ref waiting); }
            try
            {
                if (zone == maps.Territory && maps.Ground != null)
                {
                    // The trip's own plan may be waiting for tiles: these questions (far aetherytes) never put theirs first.
                    NavMaps.AskBuiltTilesOnly();
                    var live = new NavTripMaps(maps, LiveWait);
                    return await MapTravelTimes.Estimate(live, p => maps.Nearest(p, SnapAcross, nodeTour ? 5f : SnapRise, walkOnly: true) is { IsReady: true, Value: { } at } ? at : null,
                        froms, goal, range, mayFly, times, cancel, mayMount, links, exits).ConfigureAwait(false);
                }
                // Gathering stands have known heights and belong to this visit only.
                if (nodeTour) return null;
                if (maps.SavedMaps.Get(zone) is not { } loaded) return null;
                // Left before its flight map was whole, a zone is saved without one: timed on the ground alone, a flight there would seem
                // far slower than it is, or without a way. The next source answers until a longer visit has saved it.
                if (mayFly && loaded.Air == null) return null;
                var saved = new LoadedTripMaps(loaded.Ground, loaded.Air, loaded.Fixes);
                return await MapTravelTimes.Estimate(saved, p => loaded.Ground.Nearest(p, SnapAcross, SnapRise, walkOnly: true),
                    froms, goal, range, mayFly, times, cancel, mayMount, links).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                // Nothing may escape into the game: the choice goes on with the next source.
                log($"zone {zone}: the teleport choice's map times failed ({e.GetType().Name})");
                return null;
            }
            finally
            {
                gate.Release();
            }
        }, cancel);
}
