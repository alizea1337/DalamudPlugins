namespace Gambit.Logic;

/// <summary>
/// A Triple Triad NPC from the game's sheets: its TripleTriad (and TripleTriadResident) row, the ENpc that stands in the
/// world, where (TerritoryType row and position from the Level sheet), the quests it waits for (Quest row ids; any one of
/// them when <see cref="AnyQuest"/>), the cards it can give (TripleTriadCard rows, with the items they drop as), its fee
/// and the cards and rules it plays with.
/// </summary>
internal sealed record TriadNpc(uint Id, uint Npc, string En, string De, uint Territory, float X, float Y, float Z,
    uint[] Quests, bool AnyQuest, int[] Cards, uint[] CardItems, int Fee, NpcDeck? Deck = null);

/// <summary>
/// What an NPC plays with, from its TripleTriad row: the fixed cards it always holds and the pool the rest of its hand
/// comes from (TripleTriadCard rows), and its own rules (TripleTriadRule rows; Roulette twice rolls two rules).
/// <see cref="UsesRegionalRules"/> is the sheet's flag as read: what it means is not settled, so nothing acts on it.
/// </summary>
internal sealed record NpcDeck(int[] Fixed, int[] Variable, uint[] RuleRows, bool UsesRegionalRules)
{
    public Rules Rules => RuleRows.Aggregate(Rules.None, (all, row) => all | (Rules)(1 << (int)row));

    /// <summary>The sheet's slots as read; 0 is an empty slot, and only rule rows 1-15 are rules.</summary>
    public static NpcDeck From(IEnumerable<uint> fixedCards, IEnumerable<uint> variable, IEnumerable<uint> rules, bool regional) =>
        new(fixedCards.Where(c => c != 0).Select(c => (int)c).ToArray(), variable.Where(c => c != 0).Select(c => (int)c).ToArray(),
            rules.Where(r => r is > 0 and <= 15).ToArray(), regional);
}

internal enum NpcState { Beaten, Open, Locked }

internal static class NpcStatus
{
    /// <summary><paramref name="trial"/>: "Triple Triad Trial" is done (every NPC waits for it).</summary>
    public static NpcState Of(TriadNpc npc, bool beaten, bool trial, Func<uint, bool> done)
    {
        if (beaten) return NpcState.Beaten;
        if (!trial) return NpcState.Locked;
        return Missing(npc, done).Length == 0 ? NpcState.Open : NpcState.Locked;
    }

    /// <summary>The quests still standing between the player and this NPC: all not done, or (any one needed) all of them while none is.</summary>
    public static uint[] Missing(TriadNpc npc, Func<uint, bool> done)
    {
        if (npc.AnyQuest) return npc.Quests.Any(done) ? [] : npc.Quests;
        return npc.Quests.Where(q => !done(q)).ToArray();
    }

    /// <summary>The NPC's cards not yet got: neither registered nor held as the item it drops as (used later from the inventory).</summary>
    public static int[] CardsLeft(TriadNpc npc, Func<int, bool> registered, Func<uint, bool> held) =>
        npc.Cards.Where((card, i) => !registered(card) && !(i < npc.CardItems.Length && held(npc.CardItems[i]))).ToArray();
}

internal static class TourOrder
{
    /// <summary>
    /// The order to visit: this zone first, each next stop the nearest to the last; then the other zones, the one with
    /// the most NPCs first (ties by zone id), each walked the same way from its first NPC by id.
    /// </summary>
    public static TriadNpc[] Order(IEnumerable<TriadNpc> npcs, uint zone, float x, float z)
    {
        var all = npcs.ToArray();
        var result = new List<TriadNpc>(all.Length);
        result.AddRange(Walk(all.Where(n => n.Territory == zone), x, z));
        foreach (var group in all.Where(n => n.Territory != zone).GroupBy(n => n.Territory)
                     .OrderByDescending(g => g.Count()).ThenBy(g => g.Key))
        {
            var first = group.MinBy(n => n.Id)!;
            result.AddRange(Walk(group, first.X, first.Z));
        }
        return result.ToArray();
    }

    private static IEnumerable<TriadNpc> Walk(IEnumerable<TriadNpc> npcs, float x, float z)
    {
        var left = npcs.OrderBy(n => n.Id).ToList();
        while (left.Count > 0)
        {
            var next = left.MinBy(n => (n.X - x) * (n.X - x) + (n.Z - z) * (n.Z - z))!;
            left.Remove(next);
            (x, z) = (next.X, next.Z);
            yield return next;
        }
    }
}
