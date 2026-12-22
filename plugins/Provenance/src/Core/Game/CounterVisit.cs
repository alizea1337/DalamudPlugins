using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Game;

/// <summary>The windows a visit to a counter leaves behind, looked at and closed the same way for everyone who leaves one.</summary>
internal static class CounterVisit
{
    /// <summary>A gil vendor's: its talk, its shop and its menus.</summary>
    public static readonly string[] Vendor = ["Talk", "Shop", "SelectIconString", "SelectString"];

    public static bool AnyOpen(IEnumerable<string> windows) => windows.Any(Interact.IsOpen);

    /// <summary>One look at the visit being left: closes its windows when <paramref name="leaving"/> says so.</summary>
    public static LeavingStep Leave(WindowLeaving leaving, IReadOnlyCollection<string> windows)
    {
        var step = leaving.Next(DateTime.UtcNow, AnyOpen(windows), GameState.Occupied, Scene.Busy);
        if (step == LeavingStep.Close) Close(windows);
        return step;
    }

    /// <summary>Clicks a talk through and closes the others, never while the game has scene tasks pending.</summary>
    public static void Close(IEnumerable<string> windows)
    {
        foreach (var window in windows)
            if (window != "Talk") Interact.Close(window);
            else if (!Scene.Busy) Interact.SkipTalk();
    }
}
