using System;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// A teleport the game took and doesn't cast yet when its trip is stopped: the cast that comes up a moment later is cancelled, once.
/// Without it the character would still leave, and pay. Every new teleport, and a loading screen, starts it afresh; a cast that comes
/// later than <see cref="Within"/> after the stop is the player's own. While the game holds the teleport back with its ticket question,
/// that time starts at the player's answer, and a trip that wants the very same teleport takes it over (<see cref="TakeOver"/>).
/// </summary>
internal sealed class CastToCancel
{
    /// <summary>The game answers a teleport it took with the cast well inside this.</summary>
    private static readonly TimeSpan Within = TimeSpan.FromSeconds(2);

    /// <summary>The same after the ticket question's answer: a little longer, as letting that cast through would be paid for.</summary>
    public static readonly TimeSpan AfterAnswer = TimeSpan.FromSeconds(3);

    /// <summary>A cast that comes up later than this after the game took the teleport is one the player asked for.</summary>
    private static readonly TimeSpan OursWithin = TimeSpan.FromSeconds(5);

    /// <summary>A teleport was taken and its cast hasn't come up.</summary>
    private bool asked;
    /// <summary>The game still asks whether a ticket pays for that teleport.</summary>
    private bool held;
    /// <summary>The player asked for that teleport themself (<see cref="Keep"/>).</summary>
    private bool players;
    private (uint Aetheryte, byte SubIndex) to;
    private DateTime? until;
    /// <summary>Since when the cast could have come up: the teleport was taken, and no question holds it back (any more).</summary>
    private DateTime? dueSince;

    /// <summary>The cast under way is that of the teleport asked for.</summary>
    private bool casts;

    /// <summary>A teleport under way is a trip's, not one the player began themself (from the game's own menu, or <see cref="Keep"/>).</summary>
    public bool Ours => casts || asked && !players;

    /// <summary>The trip's teleport waits for the player's answer to the ticket question: not stopped yet.</summary>
    public bool Held => asked && held;

    /// <summary>The game took a teleport.</summary>
    /// <param name="held">It asks first whether a ticket pays for it.</param>
    /// <param name="to">Where it goes, as the game takes it.</param>
    public void Asked(bool held, (uint Aetheryte, byte SubIndex) to = default) 
        => (asked, this.held, this.to, until, players, dueSince) = (true, held, to, null, false, null);

    /// <summary>The game still holds the teleport to <paramref name="to"/> back, stopped or not.</summary>
    public bool Holds((uint Aetheryte, byte SubIndex) to) => held && this.to == to;

    /// <summary>The game still holds the teleport back, and nobody wants it: its cast is cancelled once the player has answered.</summary>
    public bool Unwanted => held && until != null;

    /// <summary>A trip wants the teleport the game holds back: its cast is let through again. False when it holds back none there.</summary>
    public bool TakeOver((uint Aetheryte, byte SubIndex) to)
    {
        if (!Holds(to)) return false;
        (asked, until) = (true, null);
        return true;
    }

    /// <summary>The player asked for the teleport just taken themself: it stays theirs, also when a trip that took it over is stopped.</summary>
    public void Keep() => players = true;

    public void Forget() => (asked, until) = (false, null);

    /// <summary>
    /// The trip waiting for a teleport was stopped, or goes on without it, while no cast was up. False when there is none to cancel, or
    /// it is the player's own.
    /// </summary>
    public bool Stop(DateTime now)
    {
        if (!asked || players) return false;
        (asked, until) = (false, now + Within);
        return true;
    }

    /// <summary>Every frame: true when the cast under way is the stopped trip's and has to be cancelled.</summary>
    /// <param name="asking">The game asks its ticket question: this teleport's as long as it hasn't been away since <see cref="Asked"/>.</param>
    /// <param name="casting">The character casts Teleport.</param>
    public bool Tick(DateTime now, bool asking, bool casting, bool loading)
    {
        // Held back it can't be cast, whatever the flag reads.
        held &= asking && !casting;
        // The game asks about one teleport at a time, so a question that isn't ours is about another one: ours came to nothing.
        if (!held && asking && !casting) (asked, until) = (false, null);
        else if (!held && now - (dueSince ??= now) > OursWithin) asked = false;
        casts = casting && Ours;
        if (held)
        {
            if (until != null) until = now + AfterAnswer;
            return false;
        }
        if (!casting && !loading) return false;
        var cancel = !loading && now <= until;
        (asked, until) = (false, null);
        return cancel;
    }
}
