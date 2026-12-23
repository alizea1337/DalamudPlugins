using System;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Workers.Quests;

/// <summary>
/// Skips the cutscenes that follow a quest's hand-in. The quest counts as complete before they play, so the run that played it
/// has gone on to its next task or ended by then and no longer answers the game's "Skip cutscene?" menu. Which cutscenes are
/// still the hand-in's is decided by <see cref="HandInScenes"/>. While a run skips cutscenes itself it answers the menu, not this.
/// </summary>
internal sealed class HandInSkipper(ActivityHost activities) : IFrameObserver
{
    private readonly HandInScenes scenes = new();
    private SkipMenu menu;
    private uint quest;
    private DateTime waitUntil;

    /// <summary>A cutscene that starts now is skipped (read inside the cutscene skipper's hook: a field, no game reads).</summary>
    public bool SkipCutscenesNow => scenes.Ours;

    /// <summary>A run that skips cutscenes has just handed in this quest (Quest sheet row).</summary>
    public void Begin(uint questRow)
    {
        var now = DateTime.UtcNow;
        quest = questRow;
        menu = default;
        // The run may have clicked the same menu a moment ago: it gets the time to close.
        waitUntil = now.AddSeconds(1);
        scenes.Begin(now, QuestSteps.Ender(questRow), QuestSteps.TargetNpc());
    }

    /// <summary>The player stopped or paused the run: what plays from here on is theirs. (A run that asks the player for
    /// something keeps it: a rank quest's cutscene can still be to come.)</summary>
    public void End() => scenes.End();

    /// <summary>An event holds the character: the hand-in's closing talk, for one, which nobody clicks through once the run has ended.</summary>
    private static bool Held => Services.Condition[ConditionFlag.OccupiedInEvent] || Services.Condition[ConditionFlag.OccupiedInQuestEvent] || Scene.Busy;

    public void Observe()
    {
        if (!scenes.Ours) return;
        // Casting (a teleport, a mount) needs the character free: the hand-in's event is over by then.
        if (!Services.ClientState.IsLoggedIn || GameState.InDuty || Services.Condition[ConditionFlag.Casting]) { End(); return; }
        var now = DateTime.UtcNow;
        var inCutscene = QuestSteps.InCutscene;
        scenes.Observe(now, QuestSteps.TargetNpc(), inCutscene, QuestSteps.Loading || Held);
        if (!inCutscene) menu = default;
        if (!scenes.Ours || !inCutscene || now < waitUntil || activities.SkipCutscenesNow) return;
        var step = CutscenePrompt.Answer(ref menu);
        if (step == SkipMenuStep.None) return;
        if (step == SkipMenuStep.Click) DebugLog.Write("steps", $"{quest - 0x10000}: clicked Yes in the skip menu of a cutscene after the hand-in");
        waitUntil = now.AddSeconds(step == SkipMenuStep.Click ? 1 : 0.3);
    }
}
