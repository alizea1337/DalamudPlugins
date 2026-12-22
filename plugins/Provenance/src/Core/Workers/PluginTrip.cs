using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Provenance.Core.Game;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// A trip another plugin asked for over IPC (<c>Provenance.Nav.MoveTo</c> within the zone, <c>Provenance.Nav.TravelTo</c> to any
/// zone): one <see cref="Travel"/> with Provenance's own navigation, as a run makes its trips. An activity of the core's, so it
/// never runs alongside a run, the security checks and /prov stop stop it, and moving the character yourself ends it; it shows in
/// the compact window with the requester's name. One trip at a time; the plugin whose trip it is may give it a new goal. It ends
/// on arrival, after <see cref="TripLimit"/>, on a zone change (MoveTo), in combat, a duty, a knock-out or a character change.
/// Framework thread, except <see cref="Request"/>, <see cref="RequestStop"/>, <see cref="RequestStopMine"/> and the snapshot reads, which any thread may call.
/// </summary>
internal sealed class PluginTrip : IActivity, ICompactView, IFrameObserver
{
    /// <summary>How near the goal the trip counts as there.</summary>
    public const float ArriveWithin = 1f;
    /// <summary>One trip at most, teleports and loading screens included.</summary>
    private static readonly TimeSpan TripLimit = TimeSpan.FromMinutes(10);
    /// <summary>A trip never takes a link with a fare (a ferry): another plugin spends no gil on links (<c>Provenance.Nav.AvoidsPaidLinks</c> says so).</summary>
    public const bool AvoidsPaidLinks = true;

    private readonly record struct Ask(bool AnyZone, uint Territory, Vector3 To, bool Fly, string Requester);

    private readonly CoreContext core;
    private readonly RunLog log = new();
    private readonly object gate = new();

    // Under the lock: set from any thread, taken on the framework thread.
    private Ask? pending;
    private bool stopAsked;
    /// <summary>The requester whose trip is under way or queued (null: none), from <see cref="Request"/> until the trip ends.</summary>
    private string? holder;
    // Under the lock: the framework thread's view, copied every frame (Observe).
    private bool otherActive, loggedIn, mapReady, navBusy;

    // Under the lock when written; read without it.
    private volatile string stateText = NavTripStatus.Text(NavTripState.Idle, "");

    private Travel? travel;
    private Ask trip;
    private DateTime until;
    private ulong character;
    /// <summary>The zone a MoveTo trip was asked in (it never leaves it).</summary>
    private uint startZone;
    private NavTripState state;
    private readonly RefusalNotice refusals = new();

    public PluginTrip(CoreContext core) => this.core = core;

    // ------------------------------------------------------------------ IPC side (any thread)

    /// <summary>
    /// Queues a trip for another plugin; the next frame starts it. False when the goal isn't valid (<see cref="NavTripRequest"/>), no
    /// requester is named, nobody is logged in, a run of Provenance's is under way, or another plugin's trip is under way or queued
    /// (as of the last frame; the start decides again).
    /// </summary>
    /// <param name="anyZone">TravelTo: <paramref name="territory"/> may be another zone (teleport, aethernet, zone lines). MoveTo: the current zone only.</param>
    public bool Request(bool anyZone, uint territory, Vector3 to, bool fly, string? requester)
    {
        if (!NavTripRequest.ValidSpot(to) || anyZone && !NavTripRequest.ValidZone(territory)) return false;
        var name = QuestChainRequest.Requester(requester);
        lock (gate)
        {
            if (!NavTripRequest.Accepts(new NavTripView(otherActive, holder, loggedIn), name)) return false;
            pending = new Ask(anyZone, territory, to, fly, name);
            holder = name;
            stopAsked = false;
            stateText = NavTripStatus.Text(NavTripState.Planning, "");
            return true;
        }
    }

    /// <summary>Stops the trip for another plugin (or a queued one) on the next frame; never a run's own movement.</summary>
    public void RequestStop()
    {
        lock (gate)
        {
            stopAsked = true;
            pending = null;
        }
    }

    /// <summary>
    /// <c>Provenance.Nav.StopMine</c>: stops the trip (or a queued one) on the next frame only when it is
    /// <paramref name="requester"/>'s own (<see cref="NavTripRequest.MayStop"/>); false, and nothing changes, otherwise.
    /// Until that frame no other plugin's trip can take its place (<see cref="NavTripRequest.Accepts"/> refuses while it is held).
    /// </summary>
    public bool RequestStopMine(string? requester)
    {
        var name = QuestChainRequest.Requester(requester);
        lock (gate)
        {
            if (!NavTripRequest.MayStop(holder, name)) return false;
            stopAsked = true;
            pending = null;
            return true;
        }
    }

    /// <summary><c>Provenance.Nav.State</c> (<see cref="NavTripStatus"/>).</summary>
    public string StateText => stateText;

    /// <summary><c>Provenance.Nav.IsRunning</c>: Provenance's navigation moves the character, for anything (a run, a command, a trip for a plugin), as of the last frame.</summary>
    public bool NavigationBusy { get { lock (gate) return navBusy; } }

    /// <summary><c>Provenance.Nav.IsReady</c>: the map round the character is built, as of the last frame.</summary>
    public bool MapReady { get { lock (gate) return mapReady; } }

    // ------------------------------------------------------------------ the frame's view

    public void Observe()
    {
        var other = core.Activities.Current is { } a && a != this;
        var inWorld = Services.ClientState.IsLoggedIn && Services.Objects.LocalPlayer != null;
        var ready = inWorld && Navigator.Ready;
        var busy = Navigator.Busy;
        lock (gate)
        {
            otherActive = other;
            loggedIn = inWorld;
            mapReady = ready;
            navBusy = busy;
        }
    }

    // ------------------------------------------------------------------ IActivity

    public string Name => "nav";
    public string BusyMessage => L($"Provenance is moving the character for {trip.Requester}; stop that first.");
    public bool Active => travel != null;
    public bool Working => Active;
    public bool Paused => false;
    public string Status { get; private set; } = "";
    public string? StatusLine => Active ? Status : null;

    public void Tick()
    {
        Ask? take;
        bool stop;
        lock (gate)
        {
            take = pending;
            stop = stopAsked;
            pending = null;
            stopAsked = false;
        }
        if (stop)
        {
            if (Active) End(NavTripState.Idle, L($"Stopped by {trip.Requester}."), false);
            else
            {
                Set(NavTripState.Idle, "");
                Release();
            }
        }
        if (take is { } ask)
        {
            if (Active) End(NavTripState.Idle, L("Given a new goal."), false, quiet: true, release: false);
            // Moves from the next frame on: the gil limit counts from the frame an activity became active, and the trip's first look
            // at a teleport must find it.
            Begin(ask);
            return;
        }
        if (Active) TickTrip();
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        End(NavTripState.Failed, reason ?? L("Stopped by you."), problem);
    }

    public void Unload()
    {
        if (Active) End(NavTripState.Idle, L("Stopped."), false, quiet: true);
    }

    public void Note(string text) => DebugLog.Write("travel", "plugin trip: " + text);

    // ------------------------------------------------------------------ the trip

    private void Begin(Ask ask)
    {
        trip = ask;
        log.Clear();
        var blocker = core.Activities.Blocker(this)
                      ?? OtherPlugins.StartBlocker(RunWork.None, lookFirst: true)
                      ?? (core.PlaceTest.Running ? L("A trip from the Places page is under way; stop it first.") : null)
                      ?? (Navigator.Busy ? L($"{Navigator.Name} is already busy with another path.") : null)
                      ?? Navigator.CantMove
                      ?? (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null ? L("Log in first.") : null);
        if (blocker != null) { Refuse(blocker); return; }
        refusals.Forget();
        startZone = Services.ClientState.TerritoryType;
        var zone = ask.AnyZone ? ask.Territory : startZone;
        var security = core.Config.Security;
        Travel.AdvancedUnstuck = security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(security.StuckSeconds, 3, 30));
        // Within the zone no teleport is spent (no gil); TravelTo goes as a run's trip does. Flying as the zone and the settings allow,
        // and for MoveTo only when the caller asked for it. Every teleport is held to the player's gil limit, the one to another zone too.
        travel = new Travel
        {
            AllowRecoveryTeleport = ask.AnyZone, AllowInZoneTeleport = ask.AnyZone, NoFly = !ask.AnyZone && !ask.Fly,
            NoPaidLinks = AvoidsPaidLinks, HoldTeleportsToGil = true, BareSpot = true,
        };
        character = Services.PlayerState.ContentId;
        until = DateTime.UtcNow + TripLimit;
        var to = ask.To;
        Note($"start for {ask.Requester}: {(ask.AnyZone ? "travel" : "move")} to zone {zone} at {to.X:0.0},{to.Y:0.0},{to.Z:0.0}{(ask.Fly ? ", may fly" : "")}");
        travel.GoTo(L($"the spot {ask.Requester} asked for"), zone, new Vector2(to.X, to.Z), ArriveWithin, () => to, height: to.Y,
            useAethernet: ask.AnyZone, useSavedLanding: false);
        Status = L("Setting off");
        log.Add(L($"Moving for {ask.Requester}."));
        Set(NavTripState.Planning, "");
        // A goal that can't be reached fails at once (no aetheryte leads there).
        if (travel.Current == Travel.State.Failed) End(NavTripState.Failed, travel.Failure ?? L("Couldn't start the trip."), true);
    }

    private void TickTrip()
    {
        var going = travel!;
        if (!Services.ClientState.IsLoggedIn || Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != character)
        {
            End(NavTripState.Failed, L("The character changed or logged out."), true);
            return;
        }
        if (Services.Objects.LocalPlayer is not { } me || GameState.AreaLoads.Loading) return;
        if (GameState.InDuty) { End(NavTripState.Failed, L("You entered a duty, so the trip stopped."), true); return; }
        if (me.IsDead) { End(NavTripState.Failed, L("You were knocked out, so the trip stopped."), true); return; }
        if (Services.Condition[ConditionFlag.InCombat]) { End(NavTripState.Failed, L("You were attacked, so the trip stopped."), true); return; }
        if (!trip.AnyZone && Services.ClientState.TerritoryType != startZone)
        {
            End(NavTripState.Failed, L("The zone changed, so the trip stopped."), true);
            return;
        }
        if (DateTime.UtcNow > until) { End(NavTripState.Failed, L($"The trip took longer than {TripLimit.TotalMinutes:0} minutes."), true); return; }
        going.Tick();
        if (going.Status.Length > 0) Status = going.Status;
        switch (going.Current)
        {
            case Travel.State.Arrived:
                End(NavTripState.Arrived, L("Arrived."), false);
                return;
            case Travel.State.Failed:
                End(NavTripState.Failed, going.Failure ?? L("Couldn't get there."), true);
                return;
        }
        var planning = going.Current is Travel.State.WaitingForMap or Travel.State.Idle || Navigator.Pathfinding || Navigator.WaitingForRouteMap;
        Set(planning ? NavTripState.Planning : NavTripState.Moving, "");
    }

    /// <summary>The trip can't start: it never became active; the caller reads why in the state, the player once in the chat (<see cref="RefusalNotice"/>).</summary>
    private void Refuse(string why)
    {
        var say = refusals.Say(trip.Requester, why, DateTime.UtcNow);
        if (say) Note($"[!] not started: {why}");
        Status = why;
        log.Add(why, true);
        lock (gate)
        {
            Release();
            Set(NavTripState.Failed, why);
        }
        if (say) Services.Chat.PrintError("[Provenance] " + why);
    }

    private void End(NavTripState how, string text, bool problem, bool quiet = false, bool release = true)
    {
        // The game goes on casting a teleport whose trip was dropped, and takes its fee; past the cast nothing undoes it.
        var casting = travel is { TeleportUnderWay: true } && !GameState.AreaLoads.Loading && Services.Condition[ConditionFlag.Casting];
        travel?.Cancel();
        if (casting) PlaceDoors.CancelCast();
        travel = null;
        Status = text;
        log.Add(text, problem);
        // As one step: a StopMine racing with this end finds either its trip, or no trip and the state that stays.
        lock (gate)
        {
            if (release) Release();
            Set(how, text);
        }
        Note($"{(problem ? "[!] " : "")}end ({how}): {text}");
        if (quiet) return;
        if (problem) Services.Chat.PrintError("[Provenance] " + L($"Trip for {trip.Requester}: {text}"));
    }

    /// <summary>The trip a caller started has ended: another may come (unless one was queued meanwhile).</summary>
    private void Release()
    {
        lock (gate)
        {
            if (pending == null) holder = null;
        }
    }

    /// <summary>
    /// The state for the compact window and <c>Provenance.Nav.State</c>. While a new trip is queued its "planning" stays: the end
    /// of the trip before it mustn't read as the new one's.
    /// </summary>
    private void Set(NavTripState how, string detail)
    {
        state = how;
        lock (gate)
        {
            if (pending == null) stateText = NavTripStatus.Text(how, detail);
        }
    }

    // ------------------------------------------------------------------ compact window

    public Page? Home => null;

    public CompactClaim Claim => new(Active, Holds: false, LastLoop: null, SetUp: false);

    public CompactState State
        => new(state == NavTripState.Failed ? Palette.Warn : Active ? Palette.Accent : Palette.TextMuted,
            L($"Moving for {trip.Requester}"), Status, null, "");

    public IReadOnlyList<FooterAction> Actions
        => Active ? [new FooterAction(L("Stop"), Ui.Kind.Secondary, FontAwesomeIcon.Stop, () => Services.Framework.RunOnFrameworkThread(() => Stop()))] : [];

    public CompactDetails Details => CompactDetails.Empty with { Glyph = FontAwesomeIcon.Route, Log = RunFeed.Latest(log.Lines) };
}
