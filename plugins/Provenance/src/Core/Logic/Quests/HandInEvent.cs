namespace Provenance.Core.Logic.Quests;

/// <summary>
/// After a quest's hand-in: whether the talk, question or cutscene the game shows still belongs to that hand-in. It does
/// while the player's target stays what it was at the hand-in (or none: a cutscene or zone change clears it). Talking to
/// anyone else targets them first, so from then on any talk, question or cutscene is the player's, until the next hand-in.
/// </summary>
public sealed class HandInEvent
{
    private ulong handedInTo;

    /// <summary>A talk, question or cutscene now is the hand-in's.</summary>
    public bool Ours { get; private set; }

    /// <param name="target">The player's target at the hand-in (0: none).</param>
    public void Begin(ulong target)
    {
        Ours = true;
        handedInTo = target;
    }

    /// <param name="target">The player's target now (0: none).</param>
    public void Observe(ulong target)
    {
        if (target != 0 && target != handedInTo) Ours = false;
    }
}
