using System.Reflection;
using ECommons.Automation;
using FFXIVClientStructs.FFXIV.Client.Game.Event;

namespace Provenance.Integrations;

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
