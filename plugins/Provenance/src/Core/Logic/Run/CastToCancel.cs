using System;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// A teleport the game took and doesn't cast yet when its trip is stopped: the cast that comes up a moment later is cancelled, once.
/// Without it the character would still leave, and pay. Every new teleport, and a loading screen, starts it afresh; a cast that comes
/// later than <see cref="Within"/> after the stop is the player's own.
/// </summary>
internal sealed class CastToCancel
{
    /// <summary>The game answers a teleport it took with the cast well inside this.</summary>
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(2);

    /// <summary>A teleport was taken and its cast hasn't come up.</summary>
    private bool asked;
    private DateTime? until;

    /// <summary>The game took a teleport.</summary>
    public void Asked() => (asked, until) = (true, null);

    /// <summary>The trip waiting for a teleport was stopped while no cast was up.</summary>
    public void Stop(DateTime now)
    {
        if (asked) (asked, until) = (false, now + Within);
    }

    /// <summary>Every frame: true when the cast under way is the stopped trip's and has to be cancelled.</summary>
    /// <param name="casting">The character casts Teleport.</param>
    public bool Tick(DateTime now, bool casting, bool loading)
    {
        if (!casting && !loading) return false;
        var cancel = !loading && now <= until;
        (asked, until) = (false, null);
        return cancel;
    }
}
