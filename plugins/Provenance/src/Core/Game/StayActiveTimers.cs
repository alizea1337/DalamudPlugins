using System;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Game;

/// <summary>
/// The one place that keeps the game's inactivity timers at zero while Provenance works (the Security setting "Stay
/// active during runs"): the automatic Away countdown, the inactivity log-out and a duty's inactivity warning. The game
/// counts only the player's own keys, clicks and buttons, never a plugin's actions or movement. Writes four floats of
/// <see cref="InputTimerModule"/> on the framework thread; no key is pressed and no game function is called to do it.
/// </summary>
internal sealed unsafe class StayActiveTimers
{
    /// <summary>OnlineStatus sheet row "Away from Keyboard" (the player's /afk and the game's automatic one).</summary>
    private const byte AwayFromKeyboard = 17;

    /// <summary>
    /// <c>InputTimerModule.Unk1C</c>, private in ClientStructs 7.58.1 (0x18 InputTimer, 0x20 AutoAfkTimeLimit around it;
    /// struct size 0x4F8). Checked against the referenced ClientStructs by reflection when this was written.
    /// </summary>
    private const int Unk1COffset = 0x1C;

    private readonly StayActive decision = new();

    /// <summary>Once a frame, after the activities. Resets the timers at most once a second, and only when due.</summary>
    public void Tick(DateTime now, bool enabled, bool loggedIn, bool loading, bool working, DateTime? movedByUs)
    {
        var look = enabled && loggedIn && !loading && (working || movedByUs != null);
        var view = new StayActiveView(enabled, loggedIn, loading, working, movedByUs, Away: look && Away());
        if (decision.Due(now, view)) Reset();
    }

    /// <summary>Already away from keyboard: the status says so, or the automatic countdown has run out (it goes negative).</summary>
    private static bool Away()
    {
        var timers = InputTimerModule.Instance();
        var info = InfoModule.Instance();
        var status = Services.Objects.LocalPlayer?.OnlineStatus.RowId == AwayFromKeyboard
                     || (info != null && info->IsOnlineStatusSet(AwayFromKeyboard));
        // Without the module there is nothing to write either; counting it as away keeps Reset from running.
        return timers == null || StayActive.Away(status, timers->AutoAfkTimeLimit, timers->AfkTimer);
    }

    /// <summary>
    /// Each counter that is running (above 0) starts over. A value at or below 0 is left alone: the automatic Away
    /// countdown uses a negative value for "away", and the others may use it as a marker the game set.
    /// </summary>
    private static void Reset()
    {
        var timers = InputTimerModule.Instance();
        if (timers == null) return;
        if (timers->AutoAfkTimeLimit > 0 && timers->AfkTimer > 0) timers->AfkTimer = 0;
        if (timers->ContentInputTimer > 0) timers->ContentInputTimer = 0;
        if (timers->InputTimer > 0) timers->InputTimer = 0;
        var unk1C = (float*)((byte*)timers + Unk1COffset);
        if (*unk1C > 0) *unk1C = 0;
    }
}
