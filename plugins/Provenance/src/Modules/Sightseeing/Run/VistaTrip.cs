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

/// <summary>
/// One chosen approach. With <see cref="SightseeingSettings.FinishVistas"/> on, the trip then steps into the vista's volume,
/// waits for the time and weather and uses the emote (<see cref="VistaVisit"/>); the game alone credits the vista. Ledges and
/// jump puzzles it can't walk into are left to the player.
/// </summary>
internal sealed class VistaTrip(CoreContext core, VistaJournal journal) : IActivity
{
    private readonly Travel trip = new() { FailFast = true, AllowRecoveryTeleport = false };
    private DateTime deadline;
    private long checkedAt;
    private bool wasOpen;
    private ulong character;
    private Vista? target;
    private VistaVisit? visit;
    private Vector3 still;
    private DateTime movedAt;
    private Lumina.Excel.Sheets.Adventure? row;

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
        visit = null;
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
            if (wasOpen && !open) Echo.Print(L("The vista window closed."));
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
        if (!core.Config.Sightseeing.FinishVistas)
        {
            Stop(L($"Near {spot.Name}. Find the vista and use {spot.Emote} when the conditions match."));
            Echo.Print(Status);
            return;
        }
        Visit(spot);
    }

    /// <summary>The last steps, once the trip has arrived: everything is read fresh each frame.</summary>
    private void Visit(Vista spot)
    {
        if (Services.Objects.LocalPlayer is not { } me) return;
        if (visit == null)
        {
            visit = new VistaVisit(Seat.IsSeatEmote(spot.EmoteId));
            row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Adventure>().GetRow(spot.Id);
            still = me.Position;
            movedAt = DateTime.UtcNow;
            Note($"vista {spot.Id}: arrived {Vector3.Distance(me.Position, spot.Position):0.0} yalms from the Level point; emote {spot.EmoteId}");
            WaitForWindow(spot);
        }
        // A teleport or a door while waiting: the vista's coordinates mean nothing in another zone.
        if (Services.ClientState.TerritoryType != spot.Territory || Vector3.Distance(me.Position, spot.Position) > 30)
        {
            Stop(L($"You left {spot.Name}. Start the trip again when you want to record it."), true);
            return;
        }
        var c = Services.Condition;
        var block = GameState.ItemUseBlocker();
        // Still over a quarter second, not per frame: at a high frame rate a slow drift moves very little each frame.
        if (Vector3.Distance(me.Position, still) > 0.05f)
        {
            still = me.Position;
            movedAt = DateTime.UtcNow;
        }
        var moved = DateTime.UtcNow - movedAt < TimeSpan.FromMilliseconds(250);
        var seen = new VisitSeen(
            Recorded: Services.Unlocks.IsAdventureComplete(row!.Value),
            Inside: spot.Volume.Contains(me.Position),
            Mounted: c[ConditionFlag.Mounted] || c[ConditionFlag.InFlight],
            Still: !moved && !c[ConditionFlag.Jumping] && block is not (ItemBusy.Casting or ItemBusy.ActionLock),
            Busy: Scene.Busy || block is ItemBusy.Scene or ItemBusy.Loading or ItemBusy.Event or ItemBusy.Occupied,
            WindowOpen: wasOpen,
            EmoteUsable: VistaEmote.Usable(spot.EmoteId),
            Walking: Navigator.Busy,
            Seated: Seat.Current() != null);
        switch (visit.Next(seen, DateTime.UtcNow))
        {
            case VisitDo.Walk:
                WalkInto(spot, spot.Volume.Stand(spot.Position), me.Position);
                break;
            case VisitDo.StepCloser:
                // The second try stands in the middle, as far from every edge as the spot allows.
                WalkInto(spot, spot.Volume.Middle(spot.Position.Y), me.Position);
                break;
            case VisitDo.Dismount:
                Travel.GetOff();
                break;
            case VisitDo.Emote:
                if (Seat.IsSeatEmote(spot.EmoteId)) Seat.KeepOwnPose(VistaVisit.RecordWait + TimeSpan.FromSeconds(4));
                var taken = VistaEmote.Use(spot.EmoteId);
                if (!taken) Note($"vista {spot.Id}: the game didn't take emote {spot.EmoteId} (locked for this character?)");
                Note($"vista {spot.Id}: emote {spot.EmoteId} press {visit.Presses} (taken {taken}); margins {spot.Volume.HorizontalMargin(me.Position):0.00} across, "
                    + $"{spot.Volume.VerticalMargin(me.Position):0.00} up; {Vector3.Distance(me.Position, spot.Position):0.00} yalms from the Level point");
                Status = L($"Using {spot.Emote} at {spot.Name}");
                break;
            case VisitDo.StandUp:
                if (Seat.Current() is { } pose) Seat.StandUp(pose, 1);
                break;
            default:
                if (!visit.Finished) Status = !seen.Inside ? L($"Stepping into the spot for {spot.Name}")
                    : !seen.WindowOpen ? L($"At {spot.Name}: waiting for the time and weather to match")
                    : L($"At {spot.Name}: getting ready for {spot.Emote}");
                break;
        }
        if (!visit.Finished) return;
        var end = visit.End;
        Note($"vista {spot.Id}: visit ended {end} after {visit.Presses} presses"
            + (end is VisitEnd.CantStand && Navigator.Failure is { } failure ? $"; the last walk: {failure.Text}" : ""));
        switch (end)
        {
            case VisitEnd.Recorded:
                Stop(L($"{spot.Name} is recorded in the Sightseeing Log."));
                Echo.Print(Status);
                break;
            case VisitEnd.CantStand:
                Stop(L($"Couldn't step into the spot for {spot.Name}. Finish it yourself: stand right at the vista and use {spot.Emote}."), true);
                break;
            case VisitEnd.CantDismount:
                Stop(L($"Couldn't get off the mount at {spot.Name}. Land, then use {spot.Emote} yourself."), true);
                break;
            case VisitEnd.EmoteRefused:
                Stop(L($"The game didn't let you use {spot.Emote} here. Finish {spot.Name} yourself."), true);
                break;
            default:
                Stop(L($"{spot.Emote} wasn't recorded at {spot.Name}. Try it yourself a step closer to the vista."), true);
                break;
        }
    }

    /// <summary>On foot from where the trip ended: the volume is often under a yalm across, so the end is precise.</summary>
    private void WalkInto(Vista spot, Vector3 stand, Vector3 from)
    {
        var range = spot.Volume.WalkRange(stand);
        var started = Navigator.MoveCloseTo(stand, fly: false, range, mayMount: false, preciseEnd: true);
        Note($"vista {spot.Id}: walk to the stand ({Vector3.Distance(from, stand):0.00} yalms, within {range:0.00}; started {started}"
            + (!started && Navigator.Failure is { } failure ? $": {failure.Text})" : ")"));
    }

    /// <summary>
    /// The trip now waits on the spot: a start allowed for a window that opens within the trip limit gets until that window
    /// has opened, plus time for the emote, instead of running out just before it.
    /// </summary>
    private void WaitForWindow(Vista spot)
    {
        if (wasOpen || core.Plans.Catalog is not { } catalog) return;
        var now = DateTimeOffset.FromUnixTimeSeconds(GameState.ServerTime());
        if (spot.Window.Next(catalog.Gather.WeatherTable(spot.Territory), now) is not { } opens
            || opens - now > VistaEntry.TripLimit(core.Config.Security.MaxRunMinutes)) return;
        var until = DateTime.UtcNow + (opens - now) + TimeSpan.FromMinutes(2);
        if (until > deadline) deadline = until;
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        trip.Cancel();
        // The visit's own walk belongs to this trip, also when the visit ended while it still ran.
        if (visit != null && Navigator.Busy) Navigator.Stop();
        visit = null;
        target = null;
        Status = reason ?? L("Stopped.");
        Failed = problem;
        Note(Status);
        if (problem) Services.Chat.PrintError("[Provenance] " + Status);
    }

    public void Note(string text) => DebugLog.Write(Name, text);
    public void Unload() => Stop();
}
