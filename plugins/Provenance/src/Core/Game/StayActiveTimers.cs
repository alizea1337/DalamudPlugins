using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Game;

/// <summary>
/// The one place that keeps the game's inactivity timers at zero while Provenance works (the Security setting "Stay
/// active during runs"): the automatic Away countdown, the general idle timer behind the inactivity log-out, and the
/// duty's idle timer. The game counts only the player's own keys, clicks and buttons, never a plugin's actions or
/// movement. Writes only named <see cref="InputTimerModule"/> fields, on the framework thread; no key is pressed.
/// </summary>
internal sealed unsafe class StayActiveTimers
{
    /// <summary>OnlineStatus sheet row "Away from Keyboard" (the player's /afk and the game's automatic one).</summary>
    private const byte AwayFromKeyboard = 17;

    private static readonly TimeSpan SameErrorEvery = TimeSpan.FromMinutes(1);

    private readonly StayActive decision = new();
    private string? lastError;
    private DateTime lastErrorAt;

    /// <summary>
    /// Once a frame, after the activities. Resets the timers at most once a second, and only when due. A fault is
    /// logged once a minute, not every frame (a game function gone after an update would throw each time).
    /// <paramref name="read"/> gathers what the keeper looks at (the setting, being logged in, the activities, our
    /// movement); it runs inside the same try, so a getter that throws is caught here too.
    /// </summary>
    public void Tick(DateTime now, Func<StayActiveView> read)
    {
        try
        {
            if (decision.Due(now, read(), Away)) Reset();
        }
        catch (Exception e)
        {
            var what = e.GetType().Name + ": " + e.Message;
            if (what == lastError && now - lastErrorAt < SameErrorEvery) return;
            lastError = what;
            lastErrorAt = now;
            Services.Log.Error(e, "Keeping the inactivity timers fresh failed");
        }
    }

    /// <summary>Already away from keyboard: the status says so, or the automatic countdown has run out (it goes negative).</summary>
    private static bool Away()
    {
        var timers = InputTimerModule.Instance();
        // Without the module there is nothing to write either; counting it as away keeps Reset from running.
        if (timers == null) return true;
        var info = InfoModule.Instance();
        var status = Services.Objects.LocalPlayer?.OnlineStatus.RowId == AwayFromKeyboard
                     || (info != null && info->IsOnlineStatusSet(AwayFromKeyboard));
        return StayActive.Away(status, timers->AutoAfkTimeLimit, timers->AfkTimer);
    }

    /// <summary>
    /// Each named counter that is running (above 0) starts over. A value at or below 0 is left alone: the automatic
    /// Away countdown uses a negative value for "away", and the others may use it as a marker the game set.
    /// </summary>
    private static void Reset()
    {
        var timers = InputTimerModule.Instance();
        if (timers == null) return;
        if (timers->AutoAfkTimeLimit > 0 && timers->AfkTimer > 0) timers->AfkTimer = 0;
        if (timers->InputTimer > 0) timers->InputTimer = 0;
        if (timers->ContentInputTimer > 0) timers->ContentInputTimer = 0;
    }

    /// <summary>For <c>/prov selfcheck</c> (framework thread): the timer module is there and its three timers read as seconds.</summary>
    public static List<CheckItem> SelfCheck()
    {
        const string feature = "Stay active during runs";
        const string what = "the game's inactivity timers";
        var timers = InputTimerModule.Instance();
        if (timers == null) return [new CheckItem(feature, CheckKind.Structure, what, CheckState.WhenSeen, "the timer module isn't there yet")];
        return
        [
            StayActive.TimersLookReal(timers->AfkTimer, timers->InputTimer, timers->ContentInputTimer)
                ? CheckItem.Ok(feature, CheckKind.Structure, what)
                : CheckItem.Broken(feature, CheckKind.Structure, what, $"they read {timers->AfkTimer}, {timers->InputTimer} and {timers->ContentInputTimer}",
                    "runs can't keep you from being marked away; the game's own inactivity timers apply"),
        ];
    }
}
