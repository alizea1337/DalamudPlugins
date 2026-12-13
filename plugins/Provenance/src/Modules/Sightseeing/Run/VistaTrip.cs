using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Sightseeing.Game;
using Provenance.Modules.Sightseeing.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Sightseeing.Run;

/// <summary>One chosen approach. The game alone credits the vista. Leave ledges, precision jumps and emotes to the player.</summary>
internal sealed class VistaTrip(CoreContext core, VistaJournal journal) : IActivity
{
    private readonly Travel trip = new() { FailFast = true, AllowRecoveryTeleport = false };
    private DateTime deadline;
    private long checkedAt;
    private bool wasOpen;
    private ulong character;
    private Vista? target;

    public string Name => "sightseeing";
    public string BusyMessage => L("Stop the sightseeing trip first.");
    public bool Active => target != null;
    public bool Working => Active;
    public bool Paused => false;
    public string Status { get; private set; } = "";
    public string? StatusLine => Active ? Status : null;
    public bool Failed { get; private set; }

    public string? Start(Vista spot)
    {
        if (Active) return BusyMessage;
        if (core.Activities.Blocker(this) is { } busy) return busy;
        if (core.PlaceTest.Running) return L("Finish the trip on the Places page first.");
        if (OtherPlugins.StartBlocker(RunWork.None, lookFirst: true) is { } conflict) return conflict;
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null)
            return L("Log in first.");
        if (Unsafe || GameState.ItemUseBlocker() != ItemBusy.None || Navigator.Busy) return L("Wait until you can travel freely.");
        if (Navigator.CantMove is { } reason) return reason;
        if (journal.ForTravel(spot) is not { } entry) return L("The vista is no longer available. Check the log again.");

        character = Services.PlayerState.ContentId;
        var security = core.Config.Security;
        Travel.AdvancedUnstuck = security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(security.StuckSeconds, 3, 30));
        deadline = DateTime.UtcNow + VistaEntry.TripLimit(security.MaxRunMinutes);
        checkedAt = 0;
        wasOpen = entry.ReadyNow;
        target = entry.Spot;
        Failed = false;
        Status = L($"On the way to {spot.Name}");
        Note(Status);
        return null;
    }

    private static bool Unsafe => GameState.InDuty || Services.Condition[ConditionFlag.InCombat] || Services.Objects.LocalPlayer is { IsDead: true };

    public void Tick()
    {
        if (target is not { } spot) return;
        if (!Services.ClientState.IsLoggedIn || Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != character)
        {
            Stop(L("The character changed or logged out."), true);
            return;
        }
        if (DateTime.UtcNow >= deadline)
        {
            Stop(L("The sightseeing trip took too long."), true);
            return;
        }
        if (!Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null || GameState.AreaLoads.Loading) return;
        if (Unsafe)
        {
            Stop(L("You can no longer travel safely."), true);
            return;
        }
        var now = GameState.ServerTime();
        if (now != checkedAt)
        {
            if (core.Plans.Catalog is not { } catalog)
            {
                Stop(L("The vista is no longer available. Check the log again."), true);
                return;
            }
            var open = spot.Window.IsOpen(catalog.Gather.WeatherTable(spot.Territory), DateTimeOffset.FromUnixTimeSeconds(now));
            if (wasOpen && !open) Echo.Print(L("The vista window closed. Continuing to the area."));
            wasOpen = open;
            checkedAt = now;
        }
        if (trip.Current == Travel.State.Idle)
        {
            // Aim for the game's Level point with a little room to stop, never a guessed landing or a jump.
            var p = spot.Position;
            trip.GoTo(spot.Name, spot.Territory, new Vector2(p.X, p.Z), 5, null, p.Y, useSavedLanding: false);
        }
        trip.Tick();
        if (!trip.Done)
        {
            Status = trip.Status;
            return;
        }
        if (trip.Current == Travel.State.Failed)
        {
            Stop(trip.Failure ?? L("Could not reach the vista. Use the map to finish on foot."), true);
            return;
        }
        Stop(L($"Near {spot.Name}. Find the vista and use {spot.Emote} when the conditions match."));
        Echo.Print(Status);
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        trip.Cancel();
        target = null;
        Status = reason ?? L("Stopped.");
        Failed = problem;
        Note(Status);
        if (problem) Services.Chat.PrintError("[Provenance] " + Status);
    }

    public void Note(string text) => DebugLog.Write(Name, text);
    public void Unload() => Stop();
}
