using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Diagnostics;

namespace Provenance.Core.Game;

/// <summary>
/// The game windows Provenance clicks, as they come up: a button or part that isn't where Provenance expects it (the
/// game was updated and moved it) is never clicked; the first time per window and part a warning goes to the log and
/// the debug log, and <c>/prov selfcheck</c> lists it as broken. Framework thread.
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

    /// <summary>The windows Provenance uses, each by the feature that uses it: broken when a part was missing this session, else checked when seen.</summary>
    public static IEnumerable<CheckItem> Check(IEnumerable<(string Window, string Feature)> used)
    {
        var byWindow = used.GroupBy(u => u.Window, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal);
        foreach (var g in byWindow)
        {
            var feature = string.Join(", ", g.Select(u => u.Feature).Distinct().OrderBy(f => f, StringComparer.Ordinal));
            if (Missing.TryGetValue(g.Key, out var parts))
                yield return CheckItem.Broken(feature, CheckKind.Window, g.Key,
                    $"the {g.Key} window has no {string.Join(", ", parts)} where expected", "that window isn't clicked, so the step using it waits and then stops");
            else
                yield return CheckItem.WhenSeen(feature, g.Key, Seen.Contains(g.Key) ? "seen this session, nothing missing" : "");
        }
    }
}
