using System;
using System.Linq;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.Workers;
using Provenance.Modules.Orders.Logic;

namespace Provenance.Modules.Orders.Run;

// The order run: where crafting happens (a place from the Places page, or somewhere safe from monsters) and the trip there between windows.
internal sealed partial class RunEngine
{
    /// <summary>
    /// The crafting place to go to for crafting while the nodes are closed, when the wait is long enough to go there and
    /// come back: the one the Places page's rules pick, when that's a place and not here already.
    /// </summary>
    private SavedPlace? MeanwhilePlace(TimeSpan? next)
    {
        if (!Settings.CraftWhileWaiting || next is not { } n || n < SpotTripWait || !Crafter.HasReadyWork()) return null;
        var (at, place) = PlaceTrips.ForCrafting(core, cosmic: false);
        return at == CraftAt.Place && place != null && !PlaceTrips.IsAt(place) ? place : null;
    }

    /// <summary>
    /// Crafting here can't be interrupted by monsters: at a crafting place, in a city, a housing district, an inn room
    /// or a house, or next to an aetheryte (out in the field, monsters attack while the character crafts).
    /// </summary>
    private bool SafeHere() => PlaceTrips.SafeHere() || core.Config.Places.List.Any(p => p.CraftHere && PlaceTrips.IsAt(p));

    /// <summary>
    /// Somewhere safe to craft while waiting: the aetheryte in the zone of the next timed node that's nearest to where
    /// it spawns (else the one nearest here), as a spot to walk to. Null when the zone has no aetheryte to go to.
    /// </summary>
    private SavedPlace? SafePlace()
    {
        var next = NextTimedSpot();
        var territory = next?.Spot.TerritoryId ?? Services.ClientState.TerritoryType;
        var near = next is { } n ? n.Spot.Position
            : Services.Objects.LocalPlayer is { } me ? new System.Numerics.Vector2(me.Position.X, me.Position.Z) : System.Numerics.Vector2.Zero;
        return PlaceTrips.AetheryteSpot(territory, near);
    }

    /// <summary>Crafting meanwhile will happen: at a crafting place, here (safe already), or at an aetheryte with time to go.</summary>
    private bool WillCraftMeanwhile(TimeSpan next)
        => Settings.CraftWhileWaiting && Crafter.HasReadyWork()
           && (MeanwhilePlace(next) != null || SafeHere() || (next >= SafeTripWait && SafePlace() != null));

    /// <summary>Sets off to craft somewhere safe while the nodes are closed (the trip is ticked by <see cref="TickSpotBetween"/>).</summary>
    private void GoCraftAt(string label, TimeSpan next)
    {
        CancelNodeTrip();
        Gather.Pause();
        Fish.Pause();
        spotBetween = true;
        spotBetweenWhat = label;
        Headline = "Going to craft at " + label;
        Add(CraftMeanwhileReason(next) + $"; crafting at {label} in the meantime, away from monsters.", false);
    }

    /// <summary>
    /// Only closed windows left, none opening for a while: craft what can be crafted until shortly before. The rod
    /// is in, so the crafter can change jobs (and it gets off the mount by itself).
    /// </summary>
    private void StartCraftingBetween(TimeSpan next)
    {
        Gather.Pause();
        Fish.Pause();
        craftingBetween = true;
        yielding = false;
        spotWaitSaid = false;
        Crafter.DeferMissing = true;
        Crafter.Resume();
        Headline = CraftingWhile();
        Add(CraftMeanwhileReason(next) + "; crafting in the meantime.", false);
    }

    /// <summary>
    /// On the way to a place to craft while the nodes are closed: once there, craft; when the next window comes too
    /// close on the way, or the trip fails, back to gathering (waiting by the node).
    /// </summary>
    private void TickSpotBetween()
    {
        var decision = Decide();
        NextWindow = decision.NextWindow;
        Detail = Home.Status;
        if (!Home.Finished)
        {
            Headline = "Going to craft at " + spotBetweenWhat;
            if (decision.Mode != GatherMode.CraftMeanwhile)
            {
                Add($"A window opens soon; back to the nodes instead of crafting at {spotBetweenWhat}.", false);
                HandBackToGathering(log: false);
            }
            return;
        }
        spotBetween = false;
        if (Home.Failure is { } why)
        {
            Add($"Couldn't get to {spotBetweenWhat}: {why} Waiting for the window instead.", true);
            spotWaitSaid = true;
            HandBackToGathering(log: false);
            return;
        }
        if (decision.Mode != GatherMode.CraftMeanwhile) { HandBackToGathering(log: false); return; }
        StartCraftingBetween(decision.NextWindow ?? TimeSpan.Zero);
    }
}
