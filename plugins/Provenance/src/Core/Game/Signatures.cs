using System;
using System.Collections.Concurrent;

namespace Provenance.Core.Game;

/// <summary>
/// The byte patterns Provenance looks for in the game's code itself. A pattern is used only when it matches exactly
/// once and leads into the game's code: one that matches several places may lead to the wrong function after an
/// update, so its feature is switched off with the reason instead. Each pattern is looked for once a session (the
/// game's code doesn't change while it runs). Any thread: Dalamud's scanner reads the code section without shared
/// state for <c>ScanAllText</c> and keeps its own cache in a concurrent dictionary.
/// </summary>
internal static class Signatures
{
    private static readonly ConcurrentDictionary<string, (nint Address, string? Why)> Found = new(StringComparer.Ordinal);

    /// <summary>
    /// The address the pattern leads to (through the call or jump it starts with, as Dalamud's scanner follows it), or
    /// 0 with why not: not found, more than one match, or outside the game's code.
    /// </summary>
    public static nint Unique(string signature, out string? why)
    {
        var (address, reason) = Found.GetOrAdd(signature, Look);
        why = reason;
        return address;
    }

    private static (nint, string?) Look(string signature)
    {
        try
        {
            var matches = Services.SigScanner.ScanAllText(signature);
            if (matches.Length == 0) return (0, "wasn't found");
            if (matches.Length > 1) return (0, $"matches {matches.Length} places (one expected), so none is used");
            // The scanner follows a leading call or jump and refuses an address outside the code section.
            if (!Services.SigScanner.TryScanText(signature, out var address) || address == 0) return (0, "leads outside the game's code");
            return (address, null);
        }
        catch (Exception e)
        {
            return (0, $"couldn't be looked for ({e.GetType().Name})");
        }
    }
}
