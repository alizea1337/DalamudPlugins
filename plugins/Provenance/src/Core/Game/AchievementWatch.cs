using System;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Provenance.Core.Logic.Character;
using GameAchievement = FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement;

namespace Provenance.Core.Game;

/// <summary>
/// The character's completed achievements for the pages' achievement lists. The game only has them after the
/// Achievements window opened once, so while a list waits for them this asks the game quietly, with the request the
/// window itself sends (<c>RequestCompletedAchievements</c>), once per character per login
/// (<see cref="AchievementLoad"/>). "Open the Achievements window" under a list opens the game's window instead.
/// The pages draw on the framework thread and only set flags; <see cref="Observe"/> does the game calls.
/// </summary>
internal sealed unsafe class AchievementWatch : IFrameObserver
{
    private static readonly AchievementLoad Load = new();
    private static long openUntil;

    /// <summary>An achievement is complete, or null until the game has the character's achievements.</summary>
    public static bool? Done(uint id)
    {
        var a = GameAchievement.Instance();
        return a != null && a->IsLoaded() && GameAchievement.MemberFunctionPointers.IsComplete != null ? a->IsComplete((int)id) : null;
    }

    /// <summary>A list is on screen without the data: ask for it soon. Returns whether the list should show its hint.</summary>
    public static bool Waiting()
    {
        var now = Environment.TickCount64;
        Load.Shown(now);
        return Load.HintDue(now);
    }

    /// <summary>Opens the game's Achievements window on the next safe frame (within three seconds, else not at all).</summary>
    public static void Open() => openUntil = Environment.TickCount64 + 3000;

    public void Observe()
    {
        var now = Environment.TickCount64;
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded) { openUntil = 0; Load.LoggedOut(); return; }
        var calm = !Scene.Busy && !Services.Condition[ConditionFlag.BetweenAreas] && !Services.Condition[ConditionFlag.BetweenAreas51];

        if (openUntil != 0)
        {
            if (now > openUntil) openUntil = 0;
            else if (calm)
            {
                openUntil = 0;
                var module = AgentModule.Instance();
                var agent = module == null ? null : module->GetAgentByInternalId(AgentId.Achievement);
                if (agent != null && !agent->IsAgentActive()) agent->Show();
                return;
            }
        }

        var a = GameAchievement.Instance();
        if (a == null || GameAchievement.MemberFunctionPointers.RequestCompletedAchievements == null) return;
        var state = a->State switch
        {
            GameAchievement.AchievementState.Loaded => AchievementDataState.Loaded,
            GameAchievement.AchievementState.Requested => AchievementDataState.Requested,
            _ => AchievementDataState.Invalid,
        };
        var safe = calm && !Interact.IsOpen("Achievement");
        if (!Load.ShouldRequest(Services.PlayerState.ContentId, state, safe, now)) return;
        DebugLog.Write("achievements", "Asked the game for the completed achievements (an achievement list is open).");
        a->RequestCompletedAchievements();
    }
}
