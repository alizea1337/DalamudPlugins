using System;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Ocean.Logic;

internal enum LandingPlace { Aboard, Loading, Ashore, OtherDuty }

/// <summary>The Fish Guide keeps ownership of its catches until disembarkation and one merchant visit.</summary>
internal sealed class FishGuideLanding(IFishGuideCatches catches, DateTimeOffset deadline)
{
    private const string WaitingForShore = "Waiting to disembark before selling Fish Guide catches";
    private bool visiting;
    private DateTimeOffset landBy;
    private DateTimeOffset? settleBy;
    public bool Returning { get; private set; }
    public bool Finished { get; private set; }
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }

    public static LandingPlace Place(bool loading, bool aboard, bool inDuty, uint territory, uint shipTerritory)
    {
        if (loading || territory == 0) return LandingPlace.Loading;
        if (aboard || territory == shipTerritory) return LandingPlace.Aboard;
        return inDuty ? LandingPlace.OtherDuty : LandingPlace.Ashore;
    }

    public void Observe() => catches.Observe();

    public bool ReturnForSale(DateTimeOffset now, bool enabled, int freeSlots, bool windingDownCast = false)
    {
        if (Returning || Finished || now >= deadline || !enabled ||
            !catches.WantsVisit(freeSlots, windingDownCast || !catches.InventoryReady)) return false;
        Returning = true;
        // A bag can fill at the first fishing ground. Allow the remaining voyage and time to leave its results.
        landBy = now.AddMinutes(40);
        settleBy = windingDownCast ? now.AddSeconds(3) : null;
        Status = windingDownCast ? "Putting the rod away and checking the last catch" : WaitingForShore;
        return true;
    }

    public void Tick(DateTimeOffset now, LandingPlace place, bool enabled, int freeSlots)
    {
        if (!Returning || Finished) return;
        if (now >= deadline) { Close("The voyage reached its run time limit."); return; }
        if (!enabled) { Close(); return; }
        if (place == LandingPlace.OtherDuty || visiting && place == LandingPlace.Aboard)
        { Close("A different duty started before the Fish Guide sale finished."); return; }
        if (!visiting && now >= landBy) { Close("The wait to disembark and check your bags timed out."); return; }
        if (place == LandingPlace.Loading || !catches.InventoryReady)
        {
            if (place == LandingPlace.Ashore) Status = "Waiting for your bags to load";
            return;
        }
        if (settleBy is { } settle)
        {
            if (now < settle) return;
            if (!catches.WantsVisit(freeSlots)) { Close(); return; }
            settleBy = null;
            Status = WaitingForShore;
        }
        if (place != LandingPlace.Ashore) return;
        if (!visiting)
        {
            if (!catches.WantsVisit(freeSlots) || !catches.TryBegin()) { Close(); return; }
            visiting = true;
        }
        catches.Tick();
        Status = catches.Status;
        if (catches.Finished || catches.Failure != null) Close(catches.Failure);
    }

    public void Close(string? reason = null)
    {
        if (Finished) return;
        Finished = true;
        catches.Close();
        Failure = catches.Failure ?? reason;
    }
}
