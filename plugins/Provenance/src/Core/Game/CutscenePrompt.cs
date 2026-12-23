using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using ECommons;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Text;

namespace Provenance.Core.Game;

/// <summary>The game's own "Skip cutscene?" menu, which the cutscene skipper brings up and a run (or <see cref="Workers.Quests.HandInSkipper"/>) answers.</summary>
/// <remarks>
/// It is answered while <see cref="Scene.Busy"/> is true: a playing cutscene is a scene task itself, so waiting for the tasks
/// to end would leave the menu open until the cutscene is over. That is safe here only: the menu belongs to the cutscene's
/// agent, not to the event script whose windows must be left alone meanwhile, and its entry is clicked as a player would
/// (what the game's own click handler sends on is the game's). Not yet seen in the running game. Framework thread.
/// </remarks>
internal static unsafe class CutscenePrompt
{
    private static readonly Lazy<IReadOnlyList<QuestionShape>> Texts = new(() => Questions.Addon(QuestSteps.SkipRows));

    public static bool Open => Window() != null;

    /// <summary>One look at the menu, and a click on its first entry ("Yes") when it is due. On anything but None the caller leaves the rest alone this tick.</summary>
    public static SkipMenuStep Answer(ref SkipMenu menu)
    {
        var window = Window();
        var list = window == null ? null : window->PopupMenu.PopupMenu.List;
        var step = menu.Next(window != null, list != null && !list->IsUpdatePending && list->ListLength >= 2 && !list->GetItemDisabledState(0));
        if (step == SkipMenuStep.Click) list->DispatchItemEvent(0, AtkEventType.ListItemClick);
        return step;
    }

    /// <summary>The menu, when a cutscene plays, its agent opened this very window and it asks the game's own question.</summary>
    private static AddonSelectString* Window()
    {
        var agent = AgentCutscene.Instance();
        var manager = RaptureAtkUnitManager.Instance();
        if (!QuestSteps.InCutscene || agent == null || manager == null || agent->SkipDialogAddonId is 0 or > ushort.MaxValue) return null;
        // By its own number: a client's menu can be open under the same name.
        var window = manager->GetAddonById((ushort)agent->SkipDialogAddonId);
        if (window == null || window->NameString != "SelectString" || !GenericHelpers.IsAddonReady(window)) return null;
        return QuestionShape.AnyFits(new AddonMaster.SelectString((nint)window).Text, Texts.Value) ? (AddonSelectString*)window : null;
    }

    /// <summary>What decides whether a cutscene can be skipped, for the debug log: the game's flags, its scene tasks and the windows on screen.</summary>
    public static string Describe()
    {
        var c = Services.Condition;
        var flags = new[] { ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78 }.Where(f => c[f]);
        var tasks = new List<string>();
        var events = EventFramework.Instance();
        // Followed only when the count is believable (after a patch it may not be).
        if (events != null && events->EventSceneModule.TaskManager.Tasks.LongCount is >= 0 and < 100)
            foreach (var task in events->EventSceneModule.TaskManager.Tasks)
                if (task.Value != null) tasks.Add(task.Value->Type.ToString());
        var agent = AgentCutscene.Instance();
        var windows = new[] { "SelectString", "CutSceneSelectString" }.Where(Interact.IsOpen);
        return $"flags [{string.Join(", ", flags)}], scene tasks [{string.Join(", ", tasks)}], skip menu {(agent == null ? 0 : agent->SkipDialogAddonId)} "
               + $"(ready {Open}), windows [{string.Join(", ", windows)}]";
    }
}
