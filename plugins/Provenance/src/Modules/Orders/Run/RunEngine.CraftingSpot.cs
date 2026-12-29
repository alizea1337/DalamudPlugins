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
    private LogCraftPlace? logCraftPlace;
    private LogWindowTrip? logTrip;
    private TimeSpan WindowLead => TimeSpan.FromMinutes(Settings.TimedLeadMinutes);
    private TimeSpan GatheringLead => gatheringWait.Lead(DateTimeOffset.UtcNow, WindowLead);
    private SavedPlace? LogDestination => logCraftPlace?.Current(core.Config.Places.List);
    private static string CheckCraftPlace => L("Couldn't reach the saved crafting place. Check it on the Places page, then resume.");

    private void HoldForCraftPlace(string? why = null, bool afterTrip = false)
    {
        var place = LogDestination;
        var removed = place == null || afterTrip && Home.Dropped;
        var missed = afterTrip && Home.MissedFloor;
        var arrived = false;
        if (place is { HasPoint: true } && PlaceReach.InPlace(place))
        {
            arrived = afterTrip;
            if ((!afterTrip || why == null || Home.FloorCheckTimedOut) && PlaceReach.Furnished(place)
                && Services.Objects.LocalPlayer is { } me)
                missed |= core.PlaceWatch.Yards.KnownBlocked(place, me.Position);
        }
        errandReview = logCraftPlace!.HoldReason(removed, missed, why, arrived);
        Stop(errandReview, problem: true, now: true);
    }

    private (CraftAt At, SavedPlace? Place) CraftingPlace()
    {
        if (logCraftPlace != null) return (CraftAt.Place, LogDestination);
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
        return at == CraftAt.Place && place != null && !PlaceReach.IsAt(core, place, requireFloor: logCraftPlace != null) ? place : null;
    }

    /// <summary>The zone the run crafts in once everything is gathered; null where it crafts where it stands, or in a housing ward (reached without a choice of aetheryte).</summary>
    private uint? CraftingZone()
        => !placeTried && CraftingLeft() && CraftingPlace() is (not CraftAt.Here, { IsHome: false, InHousingWard: false } place) ? place.Territory : null;

    private bool BeginCraftingTrip(SavedPlace place, bool allowLocalTeleport = true)
        => Home.BeginSpot(place, p => p.CraftHere, allowLocalTeleport, insideIsEnough: logCraftPlace == null,
            requireFloor: logCraftPlace != null);

    /// <summary>
    /// Crafting here can't be interrupted by monsters: at a crafting place, in a city, a housing district, an inn room
    /// or a house, or next to an aetheryte (out in the field, monsters attack while the character crafts).
    /// </summary>
    private bool SafeHere()
    {
        if (logCraftPlace == null)
            return PlaceReach.SafeHere() || core.Config.Places.List.Any(p => p.CraftHere && PlaceReach.IsAt(core, p));
        return LogDestination is { } saved && PlaceReach.IsAt(core, saved, requireFloor: true);
    }

    private CraftPlaceAction CheckHere(bool starting)
    {
        if (logCraftPlace == null) return SafeHere() ? CraftPlaceAction.Craft : CraftPlaceAction.Hold;
        if (LogDestination is not { } saved) return CraftPlaceAction.Hold;
        var atPlace = PlaceReach.AtPlace(core, saved, requireFloor: true, out var deadline);
        return logCraftPlace.Check(atPlace, DateTime.UtcNow, deadline, starting);
    }

    private CraftPlaceAction CheckArrival()
        => Home.Failure != null || Home.Dropped ? CraftPlaceAction.Hold : CheckHere(starting: true);

    private LogWindowTrip WindowTrip(SavedPlace target, TimeSpan outbound)
    {
        var land = NextTimedSpot();
        if (SoonestFishWindow() is { } fish && (land == null || fish.Wait < land.Value.Wait))
        {
            if (Fish.WindowDestination(fish.ItemId) is not { } pool) return new(outbound, null, Settings.TravelAhead);
            // The fisher may need to catch other fish before the window opens.
            return new(outbound, LogWindowTrip.FishReturn(BackTo(pool.Territory, pool.Position), Fish.PrepFor(fish.ItemId), WindowLead), Settings.TravelAhead);
        }
        return new(outbound, land is { } node ? BackTo(node.Spot.TerritoryId, node.Spot.Position) : null, Settings.TravelAhead);

        TimeSpan? BackTo(uint territory, Vector2 at)
            => LogWindowTrip.BackFrom(target, territory, at, () => PlaceReach.ReturnTrip(territory, at));
    }

    private bool TickBetweenWindows(GatherDecision decision, bool work)
    {
        var now = DateTimeOffset.UtcNow;
        var craft = decision.Mode is GatherMode.CraftMeanwhile or GatherMode.CraftForSpace;
        if (logCraftPlace != null && craft && !placeBetween && (!work || decision.Mode == GatherMode.CraftForSpace))
        {
            if (LogDestination is not { } target) { HoldForCraftPlace(); return true; }
            // Price the return trip once per gap, from the gathering area, before leaving it.
            if (logTrip == null && decision.Mode == GatherMode.CraftMeanwhile)
            {
                if (!PlaceReach.States(core).TryGetValue(target.Id, out var state) || !state.Reachable)
                {
                    HoldForCraftPlace(state?.Why ?? CheckCraftPlace);
                    return true;
                }
                logTrip = WindowTrip(target, TimeSpan.FromSeconds(state.Seconds));
            }
        }
        bool? atPlace = logTrip != null && !placeBetween && craft && !work ? SafeHere() : null;
        var action = gatheringWait.Next(decision, work, placeBetween, now, WindowLead, hosted, logTrip, atPlace == true);
        if (action == WaitAction.Gather)
        {
            logTrip = null;
            if (placeBetween) HandBackToGathering(log: false, interrupted: true);
            return false;
        }
        var next = decision.NextWindow;
        if (action == WaitAction.ContinueTrip)
        {
            Headline = craft ? L($"Going to craft at {placeBetweenWhat}") : L($"Going to wait at {placeBetweenWhat}");
            Detail = Home.Status;
            if (!Home.Finished) return true;
            var check = CheckArrival();
            if (check == CraftPlaceAction.Wait) return true;
            if (check == CraftPlaceAction.Hold)
            {
                if (logCraftPlace != null) { HoldForCraftPlace(Home.Failure, afterTrip: true); return true; }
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
        var safeHere = atPlace ?? SafeHere();
        if (action == WaitAction.Stand)
        {
            if (placeBetween) HandBackToGathering(log: false);
            if (safeHere && craft && logCraftPlace == null) { StartCraftingBetween(next); return true; }
            StandOrHandBack(decision, gatheringWait.Status);
            return true;
        }
        if (Services.Objects.LocalPlayer is not { IsDead: false } me || GameState.AreaLoads.Loading || InDuty) return false;
        var here = new Vector2(me.Position.X, me.Position.Z);
        var (place, standReason) = GatheringWait.Destination(action, safeHere, () => craft ? MeanwhilePlace() : null,
            () => PlaceReach.AetheryteSpot(Services.ClientState.TerritoryType, here),
            () => PlaceChooser.SavedWaitPlace(core, placesFailed) ??
                (NextTimedSpot() is { } n ? PlaceReach.AetheryteSpot(n.Spot.TerritoryId, n.Spot.Position) : null),
            requiredPlace: craft ? LogDestination : null);
        if (standReason != null)
        {
            StandOrHandBack(decision, standReason);
            return true;
        }
        if (place == null && safeHere)
        {
            if (craft) StartCraftingBetween(next);
            return craft;
        }
        if (place == null || !BeginCraftingTrip(place, allowLocalTeleport: action != WaitAction.LocalCrystal))
        {
            if (logCraftPlace != null)
            {
                // BeginSpot returns false if the yard search confirmed arrival since the last reading.
                var check = CheckHere(starting: true);
                if (check == CraftPlaceAction.Craft) StartCraftingBetween(next);
                if (check == CraftPlaceAction.Hold) HoldForCraftPlace(CheckCraftPlace);
                return true;
            }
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
        StandAndWait(gatheringWait.Status);
        Add(gatheringWait.Status, true);
    }

    /// <summary>An expedition with other entries to do gets the character back rather than have it stand here.</summary>
    private void StandOrHandBack(GatherDecision decision, string reason)
    {
        if (WindowHandBackDue(decision, workNow: false, standing: true)) HandBackForWindow(decision.NextWindow!.Value);
        else StandAndWait(reason);
    }

    private void StandAndWait(string reason)
    {
        Headline = WaitingHeadline();
        Detail = HostedWait.Detail(hosted, Headline, reason);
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
        if ((hosted || orderSpace.Active) && logCraftPlace == null && !SafeHere()) { HandBackToGathering(log: false); return; }
        Gather.Pause();
        Fish.Pause();
        craftingBetween = true;
        yielding = false;
        gatheringWait.Reset();
        // The next trip goes to the node waited for.
        if (NextTimedSpot() is { } node) Navigator.LoadAhead(node.Spot.TerritoryId);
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
