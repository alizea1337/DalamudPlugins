using System;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>The Security page's time limit for the allied society run.</summary>
internal static class TribeTimeLimit
{
    /// <param name="minutes">The limit; 0 means none.</param>
    /// <param name="busy">A node, a hand-in or a fight is under way: that's finished first.</param>
    public static bool Reached(DateTime started, DateTime now, int minutes, bool busy)
        => minutes > 0 && !busy && now - started >= TimeSpan.FromMinutes(minutes);
}
