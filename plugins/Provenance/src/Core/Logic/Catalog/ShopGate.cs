using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Catalog;

/// <summary>What keeps a shop closed to a character: a quest not done yet, or an achievement not earned (the other is 0).</summary>
/// <param name="OrQuest">A second quest that opens it as well as <paramref name="Quest"/> does (0: none).</param>
public readonly record struct ShopLock(uint Quest = 0, uint Achievement = 0, uint OrQuest = 0);

/// <summary>
/// What the game asks of a character before a shop sells an item: the quests met on the way to it (the NPC's greeting, the
/// shop, the item's own row), all of them, and an achievement (0: none).
/// </summary>
public sealed record ShopGate(IReadOnlyList<uint> Quests, uint Achievement = 0)
{
    public static readonly ShopGate None = new(Array.Empty<uint>());

    /// <summary>Quests named together, of which one done is enough (none: nothing asked for).</summary>
    public IReadOnlyList<uint> AnyOf { get; private init; } = Array.Empty<uint>();

    /// <summary>This gate with what the next step on the way asks for (0: nothing).</summary>
    public ShopGate And(uint quest, uint achievement = 0)
        => quest == 0 && achievement == 0 ? this
            : this with { Quests = quest == 0 ? Quests : Quests.Append(quest).ToList(), Achievement = achievement == 0 ? Achievement : achievement };

    /// <summary>This gate, closed besides while none of <paramref name="quests"/> is done.</summary>
    public ShopGate AndAny(IReadOnlyList<uint> quests) => this with { AnyOf = quests };

    /// <summary>
    /// What still closes the shop, the first quest missing before the achievement; null when it is open. What can't be known
    /// never closes it: no character loaded (<paramref name="known"/>), or achievements that can't be read (null).
    /// </summary>
    public ShopLock? Lock(bool known, Func<uint, bool> questDone, Func<uint, bool?> achieved)
    {
        if (!known) return null;
        foreach (var quest in Quests)
            if (!questDone(quest)) return new ShopLock(Quest: quest);
        if (AnyOf.Count > 0 && !AnyOf.Any(questDone)) return new ShopLock(Quest: AnyOf[0], OrQuest: AnyOf.ElementAtOrDefault(1));
        return Achievement != 0 && achieved(Achievement) == false ? new ShopLock(Achievement: Achievement) : null;
    }
}
