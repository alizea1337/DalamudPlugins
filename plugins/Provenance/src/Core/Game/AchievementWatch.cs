using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Player;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Provenance.Core.Logic.Character;
using GameAchievement = FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement;

namespace Provenance.Core.Game;

/// <summary>What an achievement list says under its header while it lacks the states.</summary>
internal enum AchievementHint
{
    /// <summary>Nothing: the states are there.</summary>
    None,
    /// <summary>Provenance is asking the game quietly.</summary>
    Checking,
    /// <summary>The game hasn't sent them: offer to open the Achievements window.</summary>
    NotSent,
    /// <summary>The window was asked to open, but the game was busy (a scene, a loading screen).</summary>
    Busy,
    /// <summary>Provenance can't read them since a game update (a function wasn't found).</summary>
    Unreadable,
}

/// <summary>
/// The character's completed achievements for the pages' achievement lists and the delivery title count. The game only
/// has them after the Achievements window opened once, so while something waits for them this asks the game quietly,
/// with the request the window itself sends (<c>RequestCompletedAchievements</c>): the one place that sends it, once
/// per character until the game has had them (<see cref="AchievementLoad"/>). "Open the Achievements window" under a
/// list opens the game's window instead. Callers only set flags; <see cref="Observe"/> does the game calls on the
/// framework thread.
/// </summary>
internal sealed unsafe class AchievementWatch : IFrameObserver
{
    private static readonly AchievementLoad Load = new();
    private static readonly AchievementProgressSlot Progress = new();
    private static long openUntil, busyUntil;
    private static GameAchievement.AchievementState lastState = (GameAchievement.AchievementState)255;

    /// <summary>Turns over whenever the game's achievement state changes, so a cached list knows to read again.</summary>
    public static int Version { get; private set; }

    /// <summary>The character is female, read on the framework thread: titles then take their feminine form.</summary>
    public static bool Feminine { get; private set; }

    /// <summary>Provenance can read completed achievements at all (false after a game update moved the function).</summary>
    public static bool Readable => GameAchievement.MemberFunctionPointers.IsComplete != null;

    private static bool CanRequest => GameAchievement.MemberFunctionPointers.RequestCompletedAchievements != null;

    // The client has a single ProgressRequestState and result, including when the window requests one.
    // https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/Game/UI/Achievement.cs
    public static bool RequestProgress(object caller, uint id, long now)
    {
        var game = GameAchievement.StaticAddressPointers.pInstance;
        if (game == null || !game->IsLoaded() || GameAchievement.MemberFunctionPointers.RequestAchievementProgress == null ||
            Scene.Busy || Interact.IsOpen("Achievement") ||
            !Progress.Sent(caller, now, game->ProgressRequestState == GameAchievement.AchievementState.Requested)) return false;
        game->RequestAchievementProgress(id);
        return true;
    }

    public static void ReleaseProgress(object caller) => Progress.Release(caller);

    /// <summary>An achievement is complete, or null until the game has the character's achievements.</summary>
    public static bool? Done(uint id)
    {
        var a = GameAchievement.Instance();
        return a != null && Readable && a->IsLoaded() ? a->IsComplete((int)id) : null;
    }

    /// <summary>A title's name in the form for the character's sex ("" for none).</summary>
    public static string TitleName(uint titleId)
        => titleId == 0 || Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Title>().GetRowOrDefault(titleId) is not { } row ? ""
            : (Feminine ? row.Feminine : row.Masculine).ExtractText();

    /// <summary>A list is on screen without the states: ask for them soon, and say what the list should show.</summary>
    public static AchievementHint Waiting()
    {
        if (!Readable) return AchievementHint.Unreadable;
        var now = Environment.TickCount64;
        if (now < busyUntil) return AchievementHint.Busy;
        Load.Shown(now);
        return !CanRequest || Load.HintDue(now) ? AchievementHint.NotSent : AchievementHint.Checking;
    }

    /// <summary>A feature needs the states now (the delivery title count): ask for them through the same flag.</summary>
    public static void Need() => Load.Needed(Environment.TickCount64);

    /// <summary>A deliberate new attempt (a new run): the current character may be asked for again.</summary>
    public static void Retry()
    {
        if (Services.PlayerState.IsLoaded) Load.Retry(Services.PlayerState.ContentId);
    }

    /// <summary>Opens the game's Achievements window on the next free frame within three seconds; else the list says the game was busy.</summary>
    public static void Open() => openUntil = Environment.TickCount64 + 3000;

    public void Observe()
    {
        var now = Environment.TickCount64;
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded) { openUntil = 0; Load.LoggedOut(); return; }
        Feminine = Services.PlayerState.Sex == Sex.Female;
        var calm = !Scene.Busy && !Services.Condition[ConditionFlag.BetweenAreas] && !Services.Condition[ConditionFlag.BetweenAreas51];

        var a = GameAchievement.Instance();
        if (a != null && a->State != lastState) { lastState = a->State; Version++; }

        if (openUntil != 0)
        {
            if (calm)
            {
                openUntil = 0;
                busyUntil = 0;
                var module = AgentModule.Instance();
                var agent = module == null ? null : module->GetAgentByInternalId(AgentId.Achievement);
                if (agent != null && !agent->IsAgentActive()) agent->Show();
                return;
            }
            if (now > openUntil) { openUntil = 0; busyUntil = now + 5000; }
        }

        if (a == null || !CanRequest) return;
        var state = a->State switch
        {
            GameAchievement.AchievementState.Loaded => AchievementDataState.Loaded,
            GameAchievement.AchievementState.Requested => AchievementDataState.Requested,
            _ => AchievementDataState.Invalid,
        };
        var safe = calm && !Interact.IsOpen("Achievement");
        if (!Load.ShouldRequest(Services.PlayerState.ContentId, state, safe, now)) return;
        DebugLog.Write("achievements", "Asked the game for the completed achievements.");
        a->RequestCompletedAchievements();
    }
}
