using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: going ahead to where the next timed node spawns.
internal sealed partial class RunEngine
{
    /// <summary>
    /// While only closed timed nodes are left: go to where the next one spawns, so crafting and waiting
    /// happen there and gathering starts the moment it opens. True while the trip is under way. Only
    /// while the gatherer is the worker and no fish window comes first (the fisher goes ahead by itself).
    /// </summary>
    private bool TickNodeTrip(GatherDecision decision, bool busy)
    {
        var catalog = core.Plans.Catalog!;
        if (tripSpot is { } spot)
        {
            var name = catalog.ItemName(tripItem);
            // The node's own window: other windows (fish) don't end this trip early.
            if (Core.Logic.Timing.Eorzea.UntilOpen(spot.Mask, DateTimeOffset.UtcNow) is not { } left || left <= TripCutoff
                || worker != Worker.Land || Fish.HasWorkNow)
            {
                EndNodeTrip();
                return false;
            }
            if (Gather.Running) Gather.Pause();
            nodeTrip.Tick();
            Headline = L($"Heading to the {name} node (opens in {Short(left)})");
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

        if (busy || worker != Worker.Land || Fish.Busy || Fish.HasWorkNow || !Settings.TravelAhead || DateTime.UtcNow < nextTripCheck) return false;
        // Crafting meanwhile somewhere safe instead (a crafting place, or an aetheryte in the node's zone): no flight
        // out to the node first.
        if (decision.Mode == GatherMode.CraftMeanwhile && WillCraftMeanwhile(decision.NextWindow ?? TimeSpan.Zero)) return false;
        // Only while nothing but closed windows is left.
        if (decision.NextWindow is not { } soonest || soonest <= TripCutoff * 3) return false;
        nextTripCheck = DateTime.UtcNow.AddSeconds(10);
        if (NextTimedSpot() is not { } next || next.Wait <= TripCutoff * 3) return false;
        // A fish window comes first: the fisher goes there in time by itself.
        if (SoonestFishWindow() is { } fish && fish.Wait < next.Wait) return false;
        if (Near(next.Spot)) return false;

        Gather.Pause();
        tripSpot = next.Spot;
        tripItem = next.ItemId;
        // Aim for the middle of the spawn area; anywhere well inside it is close enough.
        nodeTrip.GoTo(L($"the {catalog.ItemName(next.ItemId)} node"), next.Spot.TerritoryId, next.Spot.Position, Math.Clamp(next.Spot.Radius * 0.4f, 15f, 40f), null);
        Add(L($"Heading to where {catalog.ItemName(next.ItemId)} spawns while its node is closed."), false);
        return true;
    }

    /// <summary>The spawn area of the soonest timed node still needed, among zones the character can reach.</summary>
    private (uint ItemId, TimedSpot Spot, TimeSpan Wait)? NextTimedSpot()
    {
        var catalog = core.Plans.Catalog!;
        var now = DateTimeOffset.UtcNow;
        var reach = new Dictionary<uint, bool>();
        (uint, TimedSpot, TimeSpan)? best = null;
        var bestWait = TimeSpan.MaxValue;
        foreach (var t in workTargets.Where(t => Timed(t) && WorkLeft(t) > 0 && !Gather.Unreachable.Contains(t.ItemId)))
            foreach (var s in catalog.TimedSpots(t.ItemId))
            {
                if (tripFailed.Contains(s) || Core.Logic.Timing.Eorzea.UntilOpen(s.Mask, now) is not { } wait) continue;
                if (wait > bestWait || (wait == bestWait && s.TerritoryId != Services.ClientState.TerritoryType)) continue;
                if (!(reach.TryGetValue(s.TerritoryId, out var ok) ? ok : reach[s.TerritoryId] = Teleporter.CanReach(s.TerritoryId))) continue;
                best = (t.ItemId, s, wait);
                bestWait = wait;
            }
        return best;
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
        if (tripSpot == null) return;
        nodeTrip.Cancel();
        tripSpot = null;
    }
}
