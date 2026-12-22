using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Provenance.Core.Logic.Run;

/// <summary>What a trip another plugin asks for (<c>Provenance.Nav.MoveTo</c>, <c>Provenance.Nav.TravelTo</c>) may know of the last frame.</summary>
/// <param name="OtherActivity">One of Provenance's own runs (or a quest chain) is under way.</param>
/// <param name="Holder">The requester of the trip for another plugin under way or queued; null when there is none.</param>
/// <param name="LoggedIn">A character is logged in and in the world.</param>
public readonly record struct NavTripView(bool OtherActivity, string? Holder, bool LoggedIn);

/// <summary>The checks on a trip another plugin asks for, before it is queued for the framework thread.</summary>
public static class NavTripRequest
{
    /// <summary>No zone's spots lie further from its centre than this on any axis (the largest are a few thousand yalms across).</summary>
    public const float MaxCoordinate = 5000f;

    /// <summary>A goal made of real numbers inside the size of any zone.</summary>
    public static bool ValidSpot(Vector3 spot)
        => Ok(spot.X) && Ok(spot.Y) && Ok(spot.Z);

    private static bool Ok(float v) => float.IsFinite(v) && MathF.Abs(v) <= MaxCoordinate;

    /// <summary>A zone (TerritoryType row) other than 0.</summary>
    public static bool ValidZone(uint territory) => territory != 0;

    /// <summary>
    /// The trip may be queued: a requester named, logged in, none of Provenance's runs under way, and no other plugin's trip
    /// under way (the plugin whose trip it is may hand it a new goal).
    /// </summary>
    public static bool Accepts(NavTripView view, string requester)
        => requester.Length > 0 && view.LoggedIn && !view.OtherActivity && (view.Holder == null || view.Holder == requester);

    /// <summary>
    /// <c>Provenance.Nav.StopMine</c> may stop the trip: it is the requester's own, under way or queued (<paramref name="holder"/>:
    /// whose it is, null when none). Never another plugin's trip.
    /// </summary>
    public static bool MayStop(string? holder, string requester) => requester.Length > 0 && holder == requester;
}

/// <summary>Where the trip for another plugin stands (<c>Provenance.Nav.State</c>).</summary>
public enum NavTripState
{
    /// <summary>No trip yet, or the requester stopped the last one.</summary>
    Idle,
    /// <summary>Waiting for the zone's map or working out the way.</summary>
    Planning,
    /// <summary>On the way: teleporting, taking the aethernet, walking, riding or flying.</summary>
    Moving,
    /// <summary>The last trip got there.</summary>
    Arrived,
    /// <summary>The last trip stopped short (the detail says why).</summary>
    Failed,
}

/// <summary>
/// The text of <c>Provenance.Nav.State</c>: a fixed English word (idle, planning, moving, arrived, failed); a failure adds ": " and
/// its reason in the player's language, on one line.
/// </summary>
public static class NavTripStatus
{
    public static string Text(NavTripState state, string detail)
    {
        var word = state switch
        {
            NavTripState.Planning => "planning",
            NavTripState.Moving => "moving",
            NavTripState.Arrived => "arrived",
            NavTripState.Failed => "failed",
            _ => "idle",
        };
        var line = OneLine(detail);
        return state == NavTripState.Failed && line.Length > 0 ? word + ": " + line : word;
    }

    internal static string OneLine(string? text)
        => string.Join(" ", (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()));
}

/// <summary>
/// Which refused starts are told to the player: a plugin that asks again every frame gets the same answer every time (in
/// <c>Provenance.Nav.State</c>), but the chat and the debug log say it once in <see cref="Quiet"/>. Framework thread.
/// </summary>
public sealed class RefusalNotice
{
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(10);

    private readonly Dictionary<(string Requester, string Reason), DateTime> said = [];

    /// <summary>Whether to say it now: not where the same requester was told the same reason a moment ago.</summary>
    public bool Say(string requester, string reason, DateTime now)
    {
        if (said.TryGetValue((requester, reason), out var at) && now - at < Quiet) return false;
        said[(requester, reason)] = now;
        return true;
    }

    /// <summary>A trip started: a refusal after it is news again.</summary>
    public void Forget() => said.Clear();
}

/// <summary>What another plugin's pause, resume or stop may know of the activity under way, as of the last frame.</summary>
/// <param name="Pausing">A pause was asked for and waits for what is under way to finish (the item being crafted).</param>
/// <param name="CanPause">It would take a pause now (<see cref="IActivity.Pausable"/>).</param>
/// <param name="PausedBy">The plugin whose request paused it (<see cref="RunPauseClaim"/>); null when none did.</param>
public readonly record struct RunView(bool Active, bool Working, bool Paused, bool Pausing, bool CanPause, string? PausedBy);

public enum RunAsk { Pause, Resume, Stop }

/// <summary>The rules for <c>Provenance.Run.Pause</c>, <c>Resume</c> and <c>Stop</c>, and the text of <c>Provenance.Run.Current</c>.</summary>
public static class RunRequests
{
    /// <summary>
    /// The request may be queued. A requester must be named. Pause: a working activity with a Pause of its own, not paused or being
    /// paused already, by anyone (one that can't pause is left running, never stopped instead). Resume: only a pause this requester made.
    /// Stop: anything under way.
    /// </summary>
    public static bool Accepts(RunAsk ask, RunView view, string requester)
        => requester.Length > 0 && view.Active && ask switch
        {
            RunAsk.Pause => view.Working && !view.Paused && !view.Pausing && view.CanPause && view.PausedBy == null,
            RunAsk.Resume => view.PausedBy == requester,
            RunAsk.Stop => true,
            _ => false,
        };

    /// <summary>"idle", or the state word (running, paused), the activity's short name and, after ": ", what it is doing.</summary>
    public static string CurrentText(string? name, bool paused, string? detail)
    {
        if (string.IsNullOrEmpty(name)) return "idle";
        var head = (paused ? "paused " : "running ") + name;
        var line = NavTripStatus.OneLine(detail);
        return line.Length > 0 ? head + ": " + line : head;
    }
}

/// <summary>
/// Which plugin paused the activity under way, so that only it may resume it: never a pause the player made, nor one Provenance
/// made itself. Forgotten once the activity is neither paused nor pausing (the player resumed it, before or after the pause
/// finished), ended, or another took its place. Framework thread.
/// </summary>
public sealed class RunPauseClaim
{
    private object? activity;
    private string? by;

    /// <summary>The requester's pause of <paramref name="paused"/> went through (it is paused or pausing now).</summary>
    public void Paused(object paused, string requester)
    {
        activity = paused;
        by = requester;
    }

    /// <summary>Every frame: the activity under way (null: none), whether it is under way, paused, and still finishing a pause.</summary>
    public void Observe(object? current, bool active, bool paused, bool pausing)
    {
        if (by == null) return;
        if (!active || !ReferenceEquals(current, activity) || !paused && !pausing) Forget();
    }

    /// <summary>The requester whose pause holds <paramref name="current"/>; null when no plugin's does.</summary>
    public string? ByFor(object? current) => by != null && ReferenceEquals(current, activity) ? by : null;

    public void Forget()
    {
        activity = null;
        by = null;
    }
}
