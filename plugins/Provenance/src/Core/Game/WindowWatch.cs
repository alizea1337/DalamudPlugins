using System;
using System.Collections.Generic;

namespace Provenance.Core.Game;

/// <summary>
/// The game windows Provenance clicks, as they come up: a button or part that isn't where Provenance expects it (the
/// game was updated and moved it) is never clicked; the first time per window and part a warning goes to the log and
/// the debug log. Framework thread.
/// </summary>
internal static class WindowWatch
{
    private static readonly HashSet<string> Seen = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, HashSet<string>> Missing = new(StringComparer.Ordinal);

    /// <summary>The window was open and ready (for the self-check's "seen this session").</summary>
    public static void Saw(string window) => Seen.Add(window);

    /// <summary>
    /// Whether the part of the window is there; false (and a warning the first time) when it isn't, so the caller
    /// clicks nothing and its step waits, retries within its bound, or stops with its reason.
    /// </summary>
    public static bool Found(string window, string part, bool present)
    {
        Seen.Add(window);
        if (present) return true;
        if (!Missing.TryGetValue(window, out var parts)) Missing[window] = parts = new HashSet<string>(StringComparer.Ordinal);
        if (parts.Add(part))
        {
            var text = $"the game's {window} window has no {part} where Provenance expects it (the game may have been updated); it isn't clicked";
            Services.Log.Warning("[Provenance] " + text);
            DebugLog.Write("windows", "[!] " + text);
        }
        return false;
    }
}
