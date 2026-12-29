using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// The trip /prov flag makes to a map flag in another zone: one <see cref="Travel"/>, as a run makes its trips, without a ferry that takes a
/// fare. An activity of the core's (like <see cref="PluginTrip"/>), so it never runs alongside a run, the security checks and /prov stop
/// stop it, and moving the character yourself ends it. Each teleport's aetheryte and price are said in the chat before the cast. A flag
/// has no height: where floors lie over each other at it, the arrival says so. Framework thread.
/// </summary>
internal sealed class PlayerTrip : IActivity, ICompactView
{
    /// <summary>How near the flag the trip counts as there (the walk itself goes a yalm nearer).</summary>
    private const float ArriveWithin = 2f;
    /// <summary>One trip at most, teleports and loading screens included.</summary>
    private static readonly TimeSpan TripLimit = TimeSpan.FromMinutes(15);

    private readonly CoreContext core;
    private readonly RunLog log = new();
    private Travel? travel;
    private Vector2 flag;
    private DateTime until;
    private ulong character;
    private bool failed;

    public PlayerTrip(CoreContext core) => this.core = core;

    public string Name => "flag trip";
    public string BusyMessage => L("Provenance is on the way to your map flag; stop that first.");
    public bool Active => travel != null;
    public bool Working => Active;
    public bool Paused => false;
    public string Status { get; private set; } = "";
    public string? StatusLine => Active ? Status : null;

    /// <summary>Sets off to a flag in another zone; why it can't, for the player, or null.</summary>
    public string? Start(uint zone, Vector2 at)
    {
        var blocker = core.Activities.Blocker(this)
                      ?? OtherPlugins.StartBlocker(RunWork.None, lookFirst: true)
                      ?? (core.PlaceTest.Running ? L("A trip from the Places page is under way; stop it first.") : null)
                      ?? (Navigator.Busy ? L($"{Navigator.Name} is already busy with another path.") : null)
                      ?? Navigator.CantMove
                      ?? (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null ? L("Log in first.") : null)
                      ?? (GameState.InDuty ? L("Leave the duty first.") : null);
        if (blocker != null) return blocker;
        var security = core.Config.Security;
        Travel.AdvancedUnstuck = security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(security.StuckSeconds, 3, 30));
        log.Clear();
        failed = false;
        flag = at;
        character = Services.PlayerState.ContentId;
        until = DateTime.UtcNow + TripLimit;
        travel = new Travel { NoPaidLinks = true, BareSpot = true, Teleports = SayTeleport };
        Note($"start to zone {zone} at {at.X:0.0},{at.Y:0.0}, height unknown");
        travel.GoTo(L("the flag"), zone, at, ArriveWithin, null, useSavedLanding: false);
        Status = L("Setting off");
        log.Add(L($"Going to the flag in {Travel.Place(zone)}."));
        if (travel.Current != Travel.State.Failed) return null;
        // Nothing leads there: said once, as the answer to the command.
        var why = travel.Failure ?? L("Couldn't start the trip.");
        End(why, problem: true, quiet: true);
        return why;
    }

    public void Tick()
    {
        if (travel is not { } going) return;
        if (!Services.ClientState.IsLoggedIn || Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != character)
        {
            End(L("The character changed or logged out."), true);
            return;
        }
        if (Services.Objects.LocalPlayer is not { } me || GameState.AreaLoads.Loading) return;
        if (GameState.InDuty) { End(L("You entered a duty, so the trip stopped."), true); return; }
        if (me.IsDead) { End(L("You were knocked out, so the trip stopped."), true); return; }
        if (Services.Condition[ConditionFlag.InCombat]) { End(L("You were attacked, so the trip stopped."), true); return; }
        if (DateTime.UtcNow > until) { End(L($"The trip took longer than {TripLimit.TotalMinutes:0} minutes."), true); return; }
        going.Tick();
        if (going.Status.Length > 0) Status = going.Status;
        switch (going.Current)
        {
            case Travel.State.Arrived:
                End(ArrivedText(me.Position.Y), false);
                return;
            case Travel.State.Failed:
                End(going.Failure ?? L("Couldn't get there."), true);
                return;
        }
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (Active) End(reason ?? L("Stopped by you."), problem);
    }

    public void Unload()
    {
        if (Active) End(L("Stopped."), false, quiet: true);
    }

    public void Note(string text) => DebugLog.Write("travel", "flag trip: " + text);

    /// <summary>The flag's height isn't known: with another floor over or under this one, the player hears that it may be the wrong one.</summary>
    private string ArrivedText(float standing)
    {
        var floors = Navigator.FloorsAt(flag);
        Note($"floors at the flag: {string.Join(", ", floors.Select(f => $"{f:0.0}"))}; standing at {standing:0.0}");
        return FlagFloors.Other(floors, standing) switch
        {
            > 0 and var up => L($"Arrived. A map flag has no height, and another floor lies {up:0} yalms above you here: the flag may be meant for that one."),
            { } down => L($"Arrived. A map flag has no height, and another floor lies {-down:0} yalms below you here: the flag may be meant for that one."),
            null => L("Arrived."),
        };
    }

    private void SayTeleport(string name, long gil)
    {
        var text = gil == 0 ? L($"Teleporting to {name} (no gil).") : L($"Teleporting to {name} ({gil:N0} gil).");
        log.Add(text);
        Services.Chat.Print("[Provenance] " + text);
    }

    private void End(string text, bool problem, bool quiet = false)
    {
        // The game goes on casting a teleport whose trip was dropped, and takes its fee; past the cast nothing undoes it.
        var teleporting = travel is { TeleportUnderWay: true } && !GameState.AreaLoads.Loading;
        travel?.Cancel();
        if (teleporting) Teleporter.CancelCast();
        travel = null;
        failed = problem;
        Status = text;
        log.Add(text, problem);
        Note($"{(problem ? "[!] " : "")}end: {text}");
        if (quiet) return;
        if (problem) Services.Chat.PrintError("[Provenance] " + text);
        else Services.Chat.Print("[Provenance] " + text);
    }

    // ------------------------------------------------------------------ compact window

    public Page? Home => null;

    public CompactClaim Claim => new(Active, Holds: false, LastLoop: null, SetUp: false);

    public CompactState State => new(failed ? Palette.Warn : Active ? Palette.Accent : Palette.TextMuted, L("Going to the map flag"), Status, null, "");

    public IReadOnlyList<FooterAction> Actions
        => Active ? [new FooterAction(L("Stop"), Ui.Kind.Secondary, FontAwesomeIcon.Stop, () => Services.Framework.RunOnFrameworkThread(() => Stop()))] : [];

    public CompactDetails Details => CompactDetails.Empty with { Glyph = FontAwesomeIcon.Route, Log = RunFeed.Latest(log.Lines) };
}
