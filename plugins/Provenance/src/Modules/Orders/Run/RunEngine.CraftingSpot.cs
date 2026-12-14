using System;
using System.Linq;
using System.Numerics;
using Provenance.Core.Game;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.Workers;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: where crafting happens (a place from the Places page, or somewhere safe from monsters) and the trip there between windows.
internal sealed partial class RunEngine
{
    private int? randomCraftPlace;

    private (CraftAt At, SavedPlace? Place) CraftingPlace()
    {
        var randomise = !hosted && core.Config.Places.RandomOrderCraftingPlace;
        var choice = PlaceChooser.ForCrafting(core, cosmic: false, keep: randomise ? randomCraftPlace : null, skip: placesFailed, randomise: randomise);
        randomCraftPlace = randomise && choice.At == CraftAt.Place ? choice.Place?.Id : null;
        return choice;
    }

    /// <summary>
    /// The crafting place to go to for crafting while the nodes are closed, when the wait is long enough to go there and
    /// come back: the one the Places page's rules pick, when that's a place and not here already.
    /// </summary>
    private SavedPlace? MeanwhilePlace()
    {
        var (at, place) = CraftingPlace();
        return at == CraftAt.Place && place != null && !PlaceReach.IsAt(core, place) ? place : null;
    }

    /// <summary>
    /// Crafting here can't be interrupted by monsters: at a crafting place, in a city, a housing district, an inn room
    /// or a house, or next to an aetheryte (out in the field, monsters attack while the character crafts).
    /// </summary>
    private bool SafeHere() => PlaceReach.SafeHere() || core.Config.Places.List.Any(p => p.CraftHere && PlaceReach.IsAt(core, p));

    private bool TickBetweenWindows(GatherDecision decision, bool work)
    {
        var now = DateTimeOffset.UtcNow;
        var action = gatheringWait.Next(decision, work, placeBetween, now, TimeSpan.FromMinutes(Settings.TimedLeadMinutes), hosted);
        if (action == WaitAction.Gather)
        {
            if (placeBetween) HandBackToGathering(log: false, interrupted: true);
            return false;
        }
        var craft = decision.Mode is GatherMode.CraftMeanwhile or GatherMode.CraftForSpace;
        var next = decision.NextWindow;
        if (action == WaitAction.ContinueTrip)
        {
            Headline = craft ? L($"Going to craft at {placeBetweenWhat}") : L($"Going to wait at {placeBetweenWhat}");
            Detail = Home.Status;
            if (!Home.Finished) return true;
            if (Home.Failure != null || Home.Dropped || !SafeHere())
            {
                var why = Home.Failure ?? (Home.Dropped ? L("The place is no longer available.") : L("This spot is outside the safe area."));
                NoteFailed(placeBetweenId, placeBetweenWhat);
                WaitTripFailed(L($"Couldn't get to {placeBetweenWhat}. {why}"));
            }
            else if (craft)
            {
                placeBetween = false;
                StartCraftingBetween(next);
            }
            else HandBackToGathering(log: false);
            return true;
        }

        // A ready recipe can use a preferred crafting place. Every other unsafe wait uses the same trip budget.
        var safeHere = SafeHere();
        if (action == WaitAction.Stand)
        {
            if (placeBetween) HandBackToGathering(log: false);
            if (safeHere && craft) { StartCraftingBetween(next); return true; }
            Headline = WaitingHeadline();
            Detail = gatheringWait.Status;
            return true;
        }
        if (Services.Objects.LocalPlayer is not { IsDead: false } me || GameState.AreaLoads.Loading || InDuty) return false;
        var here = new Vector2(me.Position.X, me.Position.Z);
        var (place, standReason) = GatheringWait.Destination(action, safeHere, () => craft ? MeanwhilePlace() : null,
            () => PlaceReach.AetheryteSpot(Services.ClientState.TerritoryType, here),
            () => PlaceChooser.SavedWaitPlace(core, placesFailed) ??
                (NextTimedSpot() is { } n ? PlaceReach.AetheryteSpot(n.Spot.TerritoryId, n.Spot.Position) : null));
        if (standReason != null)
        {
            Headline = WaitingHeadline();
            Detail = standReason;
            return true;
        }
        if (place == null && safeHere)
        {
            if (craft) StartCraftingBetween(next);
            return craft;
        }
        if (place == null || !Home.BeginSpot(place, p => p.CraftHere, allowLocalTeleport: action != WaitAction.LocalCrystal))
        {
            WaitTripFailed(L("Couldn't find a reachable safe place."));
            return true;
        }
        Gather.Pause();
        Fish.Pause();
        placeBetween = true;
        placeBetweenId = place.Id;
        placeBetweenWhat = place.Id == 0 ? place.Zone : PlaceWords.Describe(place);
        Headline = craft ? L($"Going to craft at {placeBetweenWhat}") : L($"Going to wait at {placeBetweenWhat}");
        Detail = Home.Status;
        Add(Headline + ".", false);
        return true;
    }

    private void WaitTripFailed(string why)
    {
        if (orderSpace.Active)
        {
            HandBackToGathering(log: false);
            Add(why, true);
            return;
        }
        if (placeBetween) HandBackToGathering(log: false);
        gatheringWait.Failed(DateTimeOffset.UtcNow, why);
        Headline = WaitingHeadline();
        Detail = gatheringWait.Status;
        Add(Detail, true);
    }

    /// <summary>A crafting place a trip couldn't reach: left out of the choice for the rest of the session (a spot by an aetheryte isn't a place).</summary>
    private void NoteFailed(int placeId, string what)
    {
        if (placeId == 0 || !placesFailed.Add(placeId)) return;
        Add(L($"{Capital(what)} is left out for the rest of this session."), false);
    }

    /// <summary>
    /// The rod is in. Craft a batch for space or work until the next window is due.
    /// </summary>
    private void StartCraftingBetween(TimeSpan? next)
    {
        if ((hosted || orderSpace.Active) && !SafeHere()) { HandBackToGathering(log: false); return; }
        Gather.Pause();
        Fish.Pause();
        craftingBetween = true;
        yielding = false;
        gatheringWait.Reset();
        Crafter.Resume();
        Headline = CraftingWhile();
        Add(next is { } window ? L($"{CraftMeanwhileReason(window)}; crafting in the meantime.")
            : L("The bags are nearly full. Crafting part of the order to make room."), false);
    }

    /// <summary>
    /// On the way to a place to craft while the nodes are closed: once there, craft; when the next window comes too
    /// close on the way, or the trip fails, back to gathering (waiting by the node).
    /// </summary>
    private void TickPlaceBetween()
    {
        if (GameState.AreaLoads.Loading && !Home.Finished) { Detail = Home.Status; return; }
        var decision = Decide();
        NextWindow = decision.NextWindow;
        TickBetweenWindows(decision, WantedWorker().Work || Fish.Busy || Fish.HasWorkNow);
    }
}
