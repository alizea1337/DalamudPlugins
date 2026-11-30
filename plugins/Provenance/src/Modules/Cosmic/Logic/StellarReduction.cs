using System;
using System.Collections.Generic;

namespace Provenance.Modules.Cosmic.Logic;

internal static class StellarReduction
{
    /// <summary>The sole reducible collectable offered by the mission node. Ambiguous slots cannot identify its source.</summary>
    public static int SourceSlot(IReadOnlyList<MissionSlot> slots, Func<uint, bool> reducible)
    {
        var found = -1;
        foreach (var slot in slots)
        {
            if (!slot.Collectable || !reducible(slot.ItemId)) continue;
            if (found >= 0) return -1;
            found = slot.Index;
        }
        return found;
    }

    public sealed record Receipt(uint Source, int HadSource, uint Result, int HadResult)
    {
        public bool Confirmed(Func<uint,int> pouch) => pouch(Source) < HadSource && pouch(Result) > HadResult;
    }
}
