using System;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Game;
using Provenance.Core.Logic.SavedPlaces;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// "Go" on the Places page: the trip to one place outside a run, the way a run makes it, to check that it gets there.
/// Never alongside an activity: it doesn't start while one is under way, and stops when one starts. Ticked on the
/// framework thread, every frame.
/// </summary>
internal sealed class PlaceTest
{
    private readonly CoreContext core;
    private Homecoming? trip;

    public PlaceTest(CoreContext core) => this.core = core;

    /// <summary>A trip is under way.</summary>
    public bool Running => trip != null;

    /// <summary>The place gone to last (or now); 0 for none.</summary>
    public int PlaceId { get; private set; }

    /// <summary>What the trip is doing, or how it ended.</summary>
    public string Status { get; private set; } = "";

    /// <summary>Whether the last trip ended in a problem.</summary>
    public bool Failed { get; private set; }

    /// <summary>An activity is under way: no trip now.</summary>
    public bool Blocked => core.Activities.AnyActive;

    /// <summary>Goes to the place now, the way a run would. Null when it set off (or is there already), else why not.</summary>
    public string? Begin(SavedPlace place)
    {
        if (Blocked) return L("A run is going; stop it first.");
        if (Running) return L("Already on the way to a place.");
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null) return L("Log in first.");
        Travel.AdvancedUnstuck = core.Config.Security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(core.Config.Security.StuckSeconds, 3, 30));
        PlaceId = place.Id;
        Failed = false;
        trip = new Homecoming(core, (_, _) => { });
        // "Go" checks the trip to the saved spot itself: being inside the house isn't enough here.
        if (!trip.BeginSpot(place, insideIsEnough: false))
        {
            trip = null;
            Status = L("Already there.");
            return null;
        }
        Status = L("Setting off");
        return null;
    }

    public void Stop()
    {
        if (trip == null) return;
        trip.Cancel();
        Navigator.Stop();
        Status = trip.CancelNote.Length > 0 ? L($"Stopped. {trip.CancelNote}") : L("Stopped.");
        trip = null;
    }

    /// <summary>Forgets the last trip's outcome when its place is removed.</summary>
    public void Forget(int placeId)
    {
        if (PlaceId != placeId) return;
        Stop();
        PlaceId = 0;
        Status = "";
        Failed = false;
    }

    public void Tick()
    {
        if (trip == null) return;
        if (Blocked) { Stop(); return; }
        var going = trip;
        if (Services.Condition[ConditionFlag.InCombat]) { Stop(); Status = L("Stopped: in combat."); Failed = true; return; }
        going.Tick();
        Status = going.Status;
        if (!going.Finished) return;
        trip = null;
        Failed = going.Failure != null;
        Status = going.Failure is { } why ? L($"Couldn't get there: {why}") : L("Arrived.");
        if (Failed) Services.Chat.PrintError("[Provenance] " + L($"Places: {Status}"));
        else Core.Game.Echo.Print(L("Arrived at the place."));
    }
}
