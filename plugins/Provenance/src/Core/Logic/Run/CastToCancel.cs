using System;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// A teleport the game took and doesn't cast yet when its trip is stopped: the cast that comes up a moment later is cancelled, once.
/// Without it the character would still leave, and pay. Every new teleport, and a loading screen, starts it afresh; a cast that comes
/// later than <see cref="Within"/> after the stop is the player's own. While the game holds the teleport back with its ticket question,
/// that time starts at the player's answer.
/// </summary>
internal sealed class CastToCancel
{
    /// <summary>The game answers a teleport it took with the cast well inside this.</summary>
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(2);

    /// <summary>A teleport was taken and its cast hasn't come up.</summary>
    private bool asked;
    /// <summary>The game still asks whether a ticket pays for that teleport.</summary>
    private bool held;
    private DateTime? until;

    /// <summary>The trip's teleport waits for the player's answer to the ticket question: not stopped yet.</summary>
    public bool Held => asked && held;

    /// <summary>The game took a teleport.</summary>
    /// <param name="held">It asks first whether a ticket pays for it.</param>
    public void Asked(bool held) => (asked, this.held, until) = (true, held, null);

    public void Forget() => (asked, until) = (false, null);

    /// <summary>The trip waiting for a teleport was stopped, or goes on without it, while no cast was up.</summary>
    public void Stop(DateTime now)
    {
        if (asked) (asked, until) = (false, now + Within);
    }

    /// <summary>Every frame: true when the cast under way is the stopped trip's and has to be cancelled.</summary>
    /// <param name="asking">The game asks its ticket question: this teleport's as long as it hasn't been away since <see cref="Asked"/>.</param>
    /// <param name="casting">The character casts Teleport.</param>
    public bool Tick(DateTime now, bool asking, bool casting, bool loading)
    {
        // Held back it can't be cast, whatever the flag reads.
        held &= asking && !casting;
        if (held)
        {
            if (until != null) until = now + Within;
            return false;
        }
        if (!casting && !loading) return false;
        var cancel = !loading && now <= until;
        (asked, until) = (false, null);
        return cancel;
    }
}
