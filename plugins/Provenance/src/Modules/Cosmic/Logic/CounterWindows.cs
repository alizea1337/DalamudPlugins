using System.Collections.Generic;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>The windows a visit to a counter (Orbitingway's, Researchingway's) closes when it is cut short.</summary>
public static class CounterWindows
{
    /// <summary>
    /// The counter's menus, and a Yes/No only when it is one of the counter's own questions: an invite or a trade offer can
    /// come up during a visit too, and is the player's to answer. Away from the counter nothing is closed, since whatever is
    /// open then isn't the visit's.
    /// </summary>
    public static IReadOnlyList<string> ToClose(bool atCounter, bool ownQuestion)
        => !atCounter ? []
            : ownQuestion ? ["SelectYesno", "SelectString", "SelectIconString"]
            : ["SelectString", "SelectIconString"];
}
