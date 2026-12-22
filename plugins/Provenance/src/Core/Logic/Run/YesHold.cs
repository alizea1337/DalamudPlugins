using System;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// The game can open a question with its Yes greyed out for a moment. Held for that moment, bounded: a Yes still greyed after
/// <see cref="Patience"/> is clicked as any other. Asking uses nothing up, so a caller may look first and answer right after.
/// </summary>
internal sealed class YesHold
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);
    /// <summary>Not looked at for this long (a pause): the wait starts afresh. Longer than any caller's pause between two looks.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(5);

    private uint window;
    private DateTime looked;
    /// <summary>The first look at the Yes greyed out; null while it isn't.</summary>
    private DateTime? since;

    /// <param name="window">The question's window; 0 while none is open.</param>
    /// <param name="enabled">Its Yes can be clicked.</param>
    public bool Held(DateTime now, uint window, bool enabled)
    {
        if (enabled || window != this.window || now - looked > Gap) since = null;
        this.window = window;
        looked = now;
        return !enabled && now - (since ??= now) < Patience;
    }

    /// <summary>A Yes was clicked: what is greyed out after it waits afresh. The next question often gets the id of the window just closed.</summary>
    public void Clicked() => since = null;
}
