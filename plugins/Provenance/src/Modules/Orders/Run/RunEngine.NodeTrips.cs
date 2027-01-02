using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Timing;
using Provenance.Core.Workers.Gathering;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: going ahead to where the next timed node spawns.
internal sealed partial class RunEngine
{
    private readonly TimedNodeGear tripGear = new();
    private readonly Dictionary<uint, TimedNodeSite[]> timedSites = new();
    private ILookup<uint, uint>? siteCrystals;
    private readonly Dictionary<uint, bool> reachableZones = new();
    private (uint Territory, uint World) sitesLocation;
    private DateTimeOffset refreshSitesAt;
    /// <summary>
    /// Equip the gatherer for a closed node and set out inside the travel lead. The fisher manages its own lead.
    /// </summary>
    private bool TickNodeTrip(GatherDecision decision, bool busy)
    {
        var catalog = core.Plans.Catalog!;
        var now = GameState.ScheduleNow;
        var lead = GatheringLead;
        if (tripSpot is { } spot)
        {
            var name = catalog.ItemName(tripItem);
            if (!AvailableSites(tripItem, now).Any(p => p.BaseId == spot.BaseId && p.TerritoryId == spot.TerritoryId && p.Mask == spot.Mask)
                || Gather.TimedWindows.Wait(spot.TerritoryId, spot.BaseId, spot.Mask, now) is not { } left || left <= TimeSpan.Zero
                || decision.Mode == GatherMode.Gather && decision.NextWindow.GetValueOrDefault() == TimeSpan.Zero
                || !Settings.TravelAhead || !TimedNodePreparation.WithinLead(left, lead)
                || worker != Worker.Land || busy || Fish.Busy || Fish.HasWorkNow)
            {
                EndNodeTrip();
                return false;
            }
            if (Gather.Running) Gather.Pause();
            if (GameState.AreaLoads.Loading) return true;
            Headline = L($"Heading to the {name} node (opens in {Short(left)})");
            if (nodeTrip.Current == Travel.State.Idle || !TimedNodeGear.Ready(spot.ClassJobId, spot.TerritoryId))
            {
                if (nodeTrip.Moving) nodeTrip.Cancel();
                if (!tripGear.Tick(spot.ClassJobId, spot.TerritoryId, out var status, out var failure))
                {
                    Detail = status;
                    if (failure != null) Stop(failure, true, now: true);
                    return true;
                }
            }
            else tripGear.Reset();
            if (nodeTrip.Current == Travel.State.Idle)
            {
                if (Near(spot)) { EndNodeTrip(); return false; }
                nodeTrip.GoTo(L($"the {name} node"), spot.TerritoryId, spot.Position, Math.Clamp(spot.Radius * 0.4f, 15f, 40f), null);
            }
            nodeTrip.Tick();
            Detail = nodeTrip.Status;
            if (nodeTrip.Current == Travel.State.Failed)
            {
                tripFailed.Add(spot);
                Add(L($"Couldn't get to the {name} node ahead of time ({nodeTrip.Failure}); the gatherer goes there when it opens."), true);
                EndNodeTrip();
                return false;
            }
            if (nodeTrip.Current != Travel.State.Arrived) return true;
            Add(L($"At the {name} node; it opens in {Short(left)}."), false);
            EndNodeTrip();
            return false;
        }

        if (busy || worker != Worker.Land || Fish.Busy || Fish.HasWorkNow || DateTime.UtcNow < nextTripCheck) return false;
        // The schedule includes all sites. A window on a locked site can appear open while the gatherer is waiting.
        var scheduledWait = decision.NextWindow.GetValueOrDefault();
        if (scheduledWait <= TimeSpan.Zero && (!Gather.Waiting || Gather.WaitingToRetry)) return false;
        nextTripCheck = DateTime.UtcNow.AddSeconds(10);
        if (NextTimedSpot() is not { } next || next.Wait <= TimeSpan.Zero) return false;
        // A fish window comes first: the fisher goes there in time by itself.
        if (SoonestFishWindow() is { } fish && fish.Wait < next.Wait) return false;
        if (!TimedNodePreparation.ShouldSetOut(next.Wait, lead, Settings.TravelAhead, Near(next.Spot))
            || Eorzea.IsUp(next.Spot.Mask, now) || tripFailed.Contains(next.Spot)) return false;

        Gather.Pause();
        tripSpot = next.Spot;
        tripItem = next.ItemId;
        tripGear.Reset();
        Add(L($"Heading to where {catalog.ItemName(next.ItemId)} spawns while its node is closed."), false);
        return true;
    }

    /// <summary>The spawn area of the soonest timed node still needed, among zones the character can reach.</summary>
    private (uint ItemId, TimedSpot Spot, TimeSpan Wait)? NextTimedSpot()
    {
        var catalog = core.Plans.Catalog!;
        var now = GameState.ScheduleNow;
        (uint, TimedSpot, TimeSpan)? best = null;
        var bestWait = TimeSpan.MaxValue;
        var here = Services.ClientState.TerritoryType;
        var position = Services.Objects.LocalPlayer?.Position;
        foreach (var t in workTargets.Where(t => Timed(t) && WorkLeft(t) > 0 && !Gather.Unreachable.Contains(t.ItemId)))
            foreach (var s in catalog.TimedSpots(t.ItemId))
            {
                if (tripFailed.Contains(s) && s.TerritoryId != here) continue;
                var site = AvailableSites(t.ItemId, now).FirstOrDefault(p => p.BaseId == s.BaseId && p.TerritoryId == s.TerritoryId && p.Mask == s.Mask);
                if (site == null || Gather.TimedWindows.TripWait(site, now, here, position) is not { } wait) continue;
                if (wait > bestWait || (wait == bestWait && s.TerritoryId != here)) continue;
                best = (t.ItemId, s, wait);
                bestWait = wait;
            }
        return best;
    }

    // Level, folklore and teleport access change infrequently. Window times and harvested sites are checked live.
    private TimedNodeSite[] AvailableSites(uint item, DateTimeOffset now)
    {
        var territory = Services.ClientState.TerritoryType;
        var world = Services.Objects.LocalPlayer?.CurrentWorld.RowId ?? 0;
        if ((territory, world) != sitesLocation || now >= refreshSitesAt)
        {
            timedSites.Clear();
            siteCrystals = null;
            reachableZones.Clear();
            sitesLocation = (territory, world);
            refreshSitesAt = now.AddSeconds(30);
        }
        if (timedSites.TryGetValue(item, out var sites)) return sites;
        var catalog = core.Plans.Catalog!;
        bool CanReach(uint zone) => zone == territory || (reachableZones.TryGetValue(zone, out var ok) ? ok : reachableZones[zone] = Teleporter.CanReach(zone));
        return timedSites[item] = catalog.GatherPoints(item)
            .Where(p => p.Timed && Gatherer.OnGatheringWorld(p) && catalog.Gather.Positions(p.PointId).Count > 0)
            .Where(p => PlanService.JobLevel(p.ClassJobId) >= p.Level && (p.Tome == 0 || ItemUnlocks.IsLearned(p.Tome)) && CanReach(p.TerritoryId))
            .GroupBy(p => (p.TerritoryId, p.BaseId, p.Mask))
            .Select(g => new TimedNodeSite(g.Key.TerritoryId, g.Key.BaseId, g.Key.Mask,
                g.SelectMany(p => catalog.Gather.Positions(p.PointId)).Distinct().ToArray(),
                Crystals(g.Key.TerritoryId).Select(Teleporter.Position)))
            .ToArray();

        IEnumerable<uint> Crystals(uint zone)
        {
            siteCrystals ??= Teleporter.Unlocked().Where(d => d.Estate == null).ToLookup(d => d.TerritoryId, d => d.AetheryteId);
            return siteCrystals[zone];
        }
    }

    private TimeSpan? LandWait(uint item, DateTimeOffset now, bool closed = false)
    {
        var here = Services.ClientState.TerritoryType;
        var visiting = Gather.CurrentItem == item && Gather.NodeUnderWay;
        var position = Services.Objects.LocalPlayer?.Position;
        return AvailableSites(item, now).Select(p => visiting
                ? Gather.TimedWindows.Wait(p.TerritoryId, p.BaseId, p.Mask, now)
                : Gather.TimedWindows.TripWait(p, now, here, position))
            .Where(wait => !closed || wait > TimeSpan.Zero).Min();
    }

    private static bool Near(TimedSpot spot)
    {
        if (Services.ClientState.TerritoryType != spot.TerritoryId || Services.Objects.LocalPlayer is not { } me) return false;
        return System.Numerics.Vector2.Distance(new System.Numerics.Vector2(me.Position.X, me.Position.Z), spot.Position) <= Math.Max(spot.Radius, 40f) + 20f;
    }

    /// <summary>Trip over (arrived, gave up, or the window is near): the gatherer carries on.</summary>
    private void EndNodeTrip()
    {
        CancelNodeTrip();
        if (worker == Worker.Land) ResumeGatherer();
    }

    private void CancelNodeTrip()
    {
        if (!craftingBetween) orderSpace.End(interrupted: true);
        tripGear.Reset();
        if (placeBetween)
        {
            Home.Cancel();
            placeBetween = false;
        }
        if (tripSpot == null) return;
        nodeTrip.Cancel();
        tripSpot = null;
    }
}
