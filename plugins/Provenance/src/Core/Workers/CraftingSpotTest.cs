using System;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Game;

namespace Provenance.Core.Workers;

/// <summary>
/// Trying out the trip to the crafting spot from the settings, outside a run: the way a run makes it before
/// crafting. Never alongside an activity: it doesn't start while one is under way, and stops when one starts.
/// Ticked on the framework thread, every frame.
/// </summary>
internal sealed class CraftingSpotTest
{
    private readonly Plugin plugin;
    private Homecoming? trip;

    public CraftingSpotTest(Plugin plugin) => this.plugin = plugin;

    /// <summary>The trip to the crafting spot is being tried out.</summary>
    public bool Running => trip != null;

    /// <summary>What the try is doing, or how it ended.</summary>
    public string Status { get; private set; } = "";

    /// <summary>Whether the last try ended in a problem.</summary>
    public bool Failed { get; private set; }

    /// <summary>An activity is under way: the trip can't be tried now.</summary>
    public bool Blocked => plugin.Activities.AnyActive;

    /// <summary>Goes to the crafting spot now, the way a run would before crafting. Null when it set off, else why not.</summary>
    public string? Begin()
    {
        if (Blocked) return "A run is going; stop it first.";
        var spot = plugin.Config.CraftingSpot;
        if (!spot.IsSet) return "Save a spot first.";
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null) return "Log in first.";
        Travel.AdvancedUnstuck = plugin.Config.Security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(plugin.Config.Security.StuckSeconds, 3, 30));
        trip = new Homecoming(plugin, (_, _) => { });
        Failed = false;
        if (!trip.BeginSpot(spot))
        {
            trip = null;
            Status = "Already there.";
            return null;
        }
        Status = "Setting off";
        return null;
    }

    public void Stop()
    {
        if (trip == null) return;
        trip.Cancel();
        Vnav.Stop();
        trip = null;
        Status = "Stopped.";
    }

    public void Tick()
    {
        if (trip == null) return;
        if (Blocked) { Stop(); return; }
        var going = trip;
        if (Services.Condition[ConditionFlag.InCombat]) { Stop(); Status = "Stopped: in combat."; Failed = true; return; }
        going.Tick();
        Status = going.Status;
        if (!going.Finished) return;
        trip = null;
        Failed = going.Failure != null;
        Status = going.Failure is { } why ? "Couldn't get there: " + why : "Arrived.";
        if (Failed) Services.Chat.PrintError("[Provenance] Crafting spot: " + Status);
        else Services.Chat.Print("[Provenance] At the crafting spot.");
    }
}
