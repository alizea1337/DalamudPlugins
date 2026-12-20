namespace Provenance.Core.Logic.Quests;

/// <summary>
/// After a quest's hand-in: whether the talk, question or cutscene the game shows still belongs to that hand-in. It does
/// while the player targets no NPC or object other than the quest's own (the one it is reported to, or whoever was
/// targeted at the hand-in), by their game data id, which stays the same across a zone change. Talking to anyone else
/// targets them first, so from then on any talk, question or cutscene is the player's, until the next hand-in. Targeting
/// a player or a minion changes nothing.
/// </summary>
public sealed class HandInEvent
{
    private uint ender, handedInTo;

    /// <summary>A talk, question or cutscene now is the hand-in's.</summary>
    public bool Ours { get; private set; }

    /// <param name="ender">The NPC the quest is reported to (0: not known).</param>
    /// <param name="target">The NPC or object targeted at the hand-in (0: none).</param>
    public void Begin(uint ender, uint target)
    {
        Ours = true;
        this.ender = ender;
        handedInTo = target;
    }

    /// <param name="target">The NPC or object targeted now (0: none, or not an NPC or object).</param>
    public void Observe(uint target)
    {
        if (target != 0 && target != ender && target != handedInTo) Ours = false;
    }
}
