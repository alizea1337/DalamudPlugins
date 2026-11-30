using System.Collections.Generic;
using System.Reflection;
using ECommons.Automation;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Provenance.Core.Logic.Diagnostics;

namespace Provenance.Core.Game;

/// <summary>The game's event scenes: whether an event script is between steps, and the cutscene skipper.</summary>
/// <remarks>
/// Nothing is sent to a window while the game has scene tasks pending: doing so resumes a finished event script and
/// crashes the game (found by ffxiv_satisfy). Clicks on enabled buttons are safe.
/// </remarks>
internal static unsafe class Scene
{
    /// <summary>The game is between event-script steps: send nothing now.</summary>
    public static bool Busy
    {
        get
        {
            var ef = EventFramework.Instance();
            return ef != null && ef->EventSceneModule.TaskManager.Tasks.LongCount > 0;
        }
    }

    /// <summary>
    /// For <c>/prov selfcheck</c>: the scene tasks every answer to a window waits for are readable, and ECommons'
    /// cutscene skipper hooked the game's cutscene input.
    /// </summary>
    public static List<CheckItem> SelfCheck()
    {
        var items = new List<CheckItem>();
        var ef = EventFramework.Instance();
        if (ef == null) items.Add(new CheckItem("Window clicks", CheckKind.Structure, "the game's scene tasks", CheckState.WhenSeen, "the event framework isn't there yet"));
        else
        {
            var tasks = ef->EventSceneModule.TaskManager.Tasks.LongCount;
            items.Add(tasks is >= 0 and < 10_000
                ? CheckItem.Ok("Window clicks", CheckKind.Structure, $"the game's scene tasks ({tasks})")
                : CheckItem.Broken("Window clicks", CheckKind.Structure, "the game's scene tasks", $"the scene task count reads {tasks}",
                    "answers to windows may wait for ever or go out mid-scene"));
        }
        items.Add(CutsceneSkipperHooked switch
        {
            true => CheckItem.Ok("Cutscene skipping", CheckKind.Hook, "ECommons' cutscene skipper"),
            false => CheckItem.Broken("Cutscene skipping", CheckKind.Hook, "ECommons' cutscene skipper", "the cutscene hook wasn't made",
                "cutscenes during deliveries and allied society quests aren't skipped (they play out; the runs wait)"),
            null => new CheckItem("Cutscene skipping", CheckKind.Hook, "ECommons' cutscene skipper", CheckState.WhenSeen, "can't be told in this ECommons"),
        });
        return items;
    }

    /// <summary>
    /// Whether ECommons' cutscene skipper hooked the game's cutscene input (null when it can't be told), for the
    /// debug log: the skip only happens with the hook in place.
    /// </summary>
    public static bool? CutsceneSkipperHooked
    {
        get
        {
            try
            {
                var hookField = typeof(AutoCutsceneSkipper).GetField("CutsceneHandleInputHook", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                if (hookField == null) return null;
                var hook = hookField.GetValue(null);
                if (hook == null) return false;
                return hook.GetType().GetProperty("IsEnabled")?.GetValue(hook) as bool? ?? true;
            }
            catch
            {
                return null;
            }
        }
    }
}
