using Dalamud.Game;
using Dalamud.Plugin.Services;
using Gambit.Logic;
using Lumina.Excel.Sheets;

namespace Gambit.Game;

/// <summary>
/// The Triple Triad NPCs and the two counted achievements, read once from the game's sheets: TripleTriad and
/// TripleTriadResident (fee, quests, reward items, fixed and variable cards, rules, Order), TripleTriadRule (rule names), ENpcBase (which NPC carries the TripleTriad event),
/// ENpcResident (names), Level (where it stands), Item (the card an item gives), Quest and TerritoryType (names), and
/// Achievement (the steps of Triple Team and Triple-decker).
/// </summary>
internal sealed class NpcBook
{
    /// <summary>"Triple Triad Trial": every NPC waits for it (Quest row).</summary>
    public const uint Trial = 65973;
    /// <summary>The TripleTriad event rows (and TripleTriadResident rows) start here; Order 65535 marks rows that are no opponent.</summary>
    private const uint EventBase = 0x230000;
    /// <summary>Achievement rows of type 1 count a game counter: key 353 is NPCs beaten (Triple Team), 352 cards got (Triple-decker).</summary>
    private const uint NpcCounter = 353, CardCounter = 352;

    public TriadNpc[] Npcs { get; }
    /// <summary>Every place an NPC stands when it has more than one (Kiuka in the Doman Enclave's versions).</summary>
    public Dictionary<uint, TriadNpc[]> Places { get; } = new();
    public Dictionary<uint, (string En, string De)> Zones { get; } = new();
    public Dictionary<uint, (string En, string De)> Quests { get; } = new();
    /// <summary>TripleTriadRule rows 1-15 by name, for the rules an NPC plays with.</summary>
    public Dictionary<uint, (string En, string De)> Rules { get; } = new();
    public Tier[] Team { get; }
    public Tier[] Decker { get; }
    /// <summary>Cards (TripleTriadCard rows) some NPC gives.</summary>
    public HashSet<int> NpcCards { get; }
    /// <summary>TripleTriad rows with an Order (opponents), and those left out because no ENpc of theirs has a Level row or a name.</summary>
    public int Opponents { get; }
    public uint[] Unplaced { get; }

    public NpcBook(IDataManager data)
    {
        // One opponent can be several ENpcs, one per version of a place (Kiuka in each Doman Enclave).
        var owners = new Dictionary<uint, List<uint>>();
        foreach (var npc in data.GetExcelSheet<ENpcBase>())
            foreach (var e in npc.ENpcData)
                if (e.RowId is >= EventBase and < EventBase + 0x10000)
                {
                    if (!owners.TryGetValue(e.RowId, out var list)) owners[e.RowId] = list = [];
                    if (!list.Contains(npc.RowId)) list.Add(npc.RowId);
                }
        var wanted = owners.Values.SelectMany(n => n).ToHashSet();
        var levels = new Dictionary<uint, List<Level>>();
        foreach (var level in data.GetExcelSheet<Level>())
        {
            if (level.Type != 8 || !wanted.Contains(level.Object.RowId)) continue;
            if (!levels.TryGetValue(level.Object.RowId, out var list)) levels[level.Object.RowId] = list = [];
            list.Add(level);
        }
        var names = data.GetExcelSheet<ENpcResident>(ClientLanguage.English);
        var german = data.GetExcelSheet<ENpcResident>(ClientLanguage.German);
        var items = data.GetExcelSheet<Item>();
        var residents = data.GetExcelSheet<TripleTriadResident>();
        var cards = data.GetExcelSheet<TripleTriadCard>();
        var npcs = new List<TriadNpc>();
        var unplaced = new List<uint>();
        foreach (var row in data.GetExcelSheet<TripleTriad>())
        {
            if (!residents.TryGetRow(row.RowId, out var resident) || resident.Order == ushort.MaxValue) continue;
            Opponents++;
            var spots = owners.TryGetValue(row.RowId, out var enpcs) ? enpcs.SelectMany(n => levels.GetValueOrDefault(n) ?? []).ToArray() : [];
            var en = spots.Length == 0 ? "" : Capital(names.GetRowOrDefault(spots[0].Object.RowId)?.Singular.ExtractText());
            if (en.Length == 0) { unplaced.Add(row.RowId); continue; }
            var enpc = spots[0].Object.RowId;
            var de = Capital(german.GetRowOrDefault(enpc)?.Singular.ExtractText());
            List<int> rewards = [];
            List<uint> drops = [];
            foreach (var reward in row.ItemPossibleReward)
            {
                if (reward.RowId == 0 || items.GetRowOrDefault(reward.RowId) is not { } item) continue;
                var card = item.AdditionalData.RowId;
                if (card == 0 || !cards.HasRow(card)) continue;
                rewards.Add((int)card);
                drops.Add(reward.RowId);
            }
            var quests = row.PreviousQuest.Select(q => q.RowId).Where(q => q != 0).ToArray();
            var deck = NpcDeck.From(row.TripleTriadCardFixed.Select(c => c.RowId), row.TripleTriadCardVariable.Select(c => c.RowId),
                row.TripleTriadRule.Select(r => r.RowId), row.UsesRegionalRules);
            // PreviousQuestJoin 2 is "any one": the three Grand Company quests, of which a character can finish only one.
            var placed = spots.Select(l => new TriadNpc(row.RowId, l.Object.RowId, en, de.Length == 0 ? en : de, l.Territory.RowId, l.X, l.Y, l.Z,
                quests, row.PreviousQuestJoin == 2, rewards.ToArray(), drops.ToArray(), row.Fee, deck)).ToArray();
            npcs.Add(placed[0]);
            if (placed.Length > 1) Places[row.RowId] = placed;
        }
        Npcs = npcs.ToArray();
        Unplaced = unplaced.ToArray();
        NpcCards = Npcs.SelectMany(n => n.Cards).ToHashSet();

        var zonesEn = data.GetExcelSheet<TerritoryType>(ClientLanguage.English);
        var zonesDe = data.GetExcelSheet<TerritoryType>(ClientLanguage.German);
        foreach (var zone in Npcs.Select(n => n.Territory).Concat(Places.Values.SelectMany(p => p.Select(n => n.Territory))).Distinct())
            Zones[zone] = (Text(zonesEn.GetRowOrDefault(zone)?.PlaceName.ValueNullable?.Name.ExtractText(), $"#{zone}"),
                Text(zonesDe.GetRowOrDefault(zone)?.PlaceName.ValueNullable?.Name.ExtractText(), $"#{zone}"));
        var questsEn = data.GetExcelSheet<Quest>(ClientLanguage.English);
        var questsDe = data.GetExcelSheet<Quest>(ClientLanguage.German);
        foreach (var quest in Npcs.SelectMany(n => n.Quests).Append(Trial).Distinct())
            Quests[quest] = (Text(questsEn.GetRowOrDefault(quest)?.Name.ExtractText(), $"#{quest}"),
                Text(questsDe.GetRowOrDefault(quest)?.Name.ExtractText(), $"#{quest}"));

        var rulesEn = data.GetExcelSheet<TripleTriadRule>(ClientLanguage.English);
        var rulesDe = data.GetExcelSheet<TripleTriadRule>(ClientLanguage.German);
        foreach (var rule in rulesEn.Where(r => r.RowId is > 0 and <= 15))
            Rules[rule.RowId] = (Text(rule.Name.ExtractText(), $"#{rule.RowId}"),
                Text(rulesDe.GetRowOrDefault(rule.RowId)?.Name.ExtractText(), $"#{rule.RowId}"));

        var achievements = data.GetExcelSheet<Achievement>(ClientLanguage.English);
        var achievementsDe = data.GetExcelSheet<Achievement>(ClientLanguage.German);
        Tier[] Steps(uint key) => achievements.Where(a => a.Type == 1 && a.Key.RowId == key && a.Data[0].RowId > 0)
            .Select(a => new Tier(Text(a.Name.ExtractText(), $"#{a.RowId}"),
                Text(achievementsDe.GetRowOrDefault(a.RowId)?.Name.ExtractText(), $"#{a.RowId}"), (int)a.Data[0].RowId))
            .OrderBy(t => t.Need).ToArray();
        Team = Steps(NpcCounter);
        Decker = Steps(CardCounter);
    }

    /// <summary>The NPC where it stands in <paramref name="zone"/> when it stands in more than one place; otherwise as read.</summary>
    public TriadNpc Place(TriadNpc npc, uint zone) =>
        Places.TryGetValue(npc.Id, out var all) ? all.FirstOrDefault(p => p.Territory == zone) ?? npc : npc;

    private static string Text(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    private static string Capital(string? s) => string.IsNullOrWhiteSpace(s) ? "" : char.ToUpperInvariant(s.Trim()[0]) + s.Trim()[1..];
}
