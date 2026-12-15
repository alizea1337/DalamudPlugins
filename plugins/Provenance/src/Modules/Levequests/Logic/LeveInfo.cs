using System.Collections.Generic;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>One item a delivery leve asks for in a set: the item, how many, and whether it must be high quality.</summary>
internal readonly record struct LeveSlot(uint ItemId, int Count, bool HighQuality);

/// <summary>
/// A delivery leve (crafting class or Fisher) as the game's sheets describe it: its class, level, the slots of one set,
/// how many sets it takes at most (the first plus the optional ones), what accepting it costs in allowances, and its
/// rewards for one set.
/// </summary>
internal sealed record LeveInfo(uint Id, uint Job, int Level, IReadOnlyList<LeveSlot> Slots, int Sets, int AllowanceCost, uint Exp, uint Gil)
{
    /// <summary>A large-scale leve: it costs ten allowances (Ishgard's Temple leves).</summary>
    public bool LargeScale => AllowanceCost > 1;
}

/// <summary>A leve in the journal: its id and the class it belongs to.</summary>
internal readonly record struct JournalLeve(uint Id, uint Job);
