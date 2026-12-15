using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Core.Logic.Catalog;
using Provenance.Modules.Levequests.Logic;

namespace Provenance.Modules.Levequests.Data;

/// <summary>
/// A leve counter: the place that issues its leves (Leve.PlaceNameIssued), its levemete and where they stand, and the
/// quests that open it.
/// </summary>
internal sealed record LeveCounter(uint Place, string PlaceName, uint Npc, string NpcName, uint Territory, Vector3 Position, CounterUnlock Unlock);

/// <summary>
/// A delivery leve with what the page and the run need beyond <see cref="LeveInfo"/>: its name, the counter it is taken
/// at, the recipient it is handed to (Leve.LevelLevemete is the recipient, not the levemete), and for a crafting class
/// whether the class has a recipe for every item and the master recipe book it needs (0: none).
/// </summary>
internal sealed record LeveEntry(LeveListing Listing, string Name, uint RecipientNpc, uint RecipientTerritory, Vector3 RecipientPosition,
    bool Craftable, uint Book)
{
    public LeveInfo Info => Listing.Leve;
}

/// <summary>
/// The delivery leves of the eight crafting classes and Fisher, read from the Leve and CraftLeve sheets with the
/// catalogue, with their counters and the quests that open them (GuildleveAssignment through each levemete's ENpcBase).
/// Built on a worker thread; only read after.
/// </summary>
internal sealed class LeveCatalogue
{
    /// <summary>The three starter routes of A Realm Reborn: any one opens the starter counters (Leves of Bentbranch, Swiftperch, Horizon).</summary>
    private static readonly uint[] StarterRoutes = [65756, 66229, 66223];

    /// <summary>
    /// The issuing place of the delivery leves (Leve.PlaceNameIssued) and its levemete. The sheets don't link a leve to
    /// the levemete who offers it; these pairs were read from the sheets and the counters' places (7.x). For A Realm
    /// Reborn the counter is a travel hint: what a counter offers is only what its window lists.
    /// </summary>
    private static readonly (uint Place, uint Npc)[] Levemetes =
    [
        (39, 1000101),   // Gridania: Gontrant
        (90, 1001866),   // The Bannock: Muriaule
        (27, 1000970),   // Limsa Lominsa: T'mokkri
        (200, 1004342),  // Red Rooster Stead: Wyrkholsk
        (51, 1001794),   // Ul'dah: Eustace
        (263, 1003888),  // Scorpion Crossing: Graceful Song
        (94, 1000105),   // Bentbranch Meadows: Tierney
        (218, 1001788),  // Swiftperch: Swygskyf
        (271, 1001796),  // Horizon: Totonowa
        (107, 1000821),  // The Hawthorne Hut: Qina Lyehga
        (223, 1001791),  // Aleport: Orwen
        (300, 1001799),  // Camp Drybone: Poponagu
        (129, 1000823),  // Quarrymill: Nyell
        (206, 1004344),  // Costa del Sol: Nahctahr
        (385, 1002384),  // the Observatorium: Cimeaurant
        (402, 1002401),  // Whitebrim Front: Voilinaut
        (416, 1004348),  // Saint Coinach's Find: K'leytai
        (2300, 1011208), // Foundation: Eloin
        (2404, 1018997), // Kugane: Keltraeng
        (2951, 1027847), // The Crystarium: Eirikur
        (3706, 1037263), // Old Sharlayan: Grigge
        (4504, 1048390), // Tuliyollal: Malihali
    ];

    private readonly Dictionary<uint, LeveEntry> byId;
    private readonly Dictionary<uint, string> questNames;

    private LeveCatalogue(List<LeveEntry> leves, Dictionary<uint, LeveCounter> counters, Dictionary<uint, string> questNames)
    {
        Leves = leves;
        Listings = leves.Select(l => l.Listing).ToList();
        Counters = counters;
        byId = leves.ToDictionary(l => l.Info.Id);
        this.questNames = questNames;
    }

    public IReadOnlyList<LeveEntry> Leves { get; }
    public IReadOnlyList<LeveListing> Listings { get; }

    /// <summary>The counters by their issuing place.</summary>
    public IReadOnlyDictionary<uint, LeveCounter> Counters { get; }

    public LeveEntry? Leve(uint id) => byId.GetValueOrDefault(id);

    /// <summary>The name of an unlock quest or a quest before one ("" when unknown).</summary>
    public string QuestName(uint quest) => questNames.GetValueOrDefault(quest, "");

    public static LeveCatalogue Read(GameCatalog catalog)
    {
        var crafts = Services.Data.GetExcelSheet<CraftLeve>();
        var residents = Services.Data.GetExcelSheet<ENpcResident>();
        var leves = new List<LeveEntry>();
        foreach (var row in Services.Data.GetExcelSheet<Leve>())
        {
            if (crafts.GetRowOrDefault(row.DataId.RowId) is not { } craft || craft.Leve.RowId != row.RowId) continue;
            var items = new List<(uint, int)>();
            for (var i = 0; i < craft.Item.Count && i < craft.ItemCount.Count; i++) items.Add((craft.Item[i].RowId, craft.ItemCount[i]));
            if (LeveRows.Info(row.RowId, row.ClassJobCategory.RowId, row.ClassJobLevel, items, craft.Repeats, row.AllowanceCost,
                    row.ExpReward, row.GilReward) is not { } info) continue;
            var recipient = row.LevelLevemete.ValueNullable;
            var (craftable, book) = Recipes(catalog, info);
            leves.Add(new LeveEntry(new LeveListing(info, row.PlaceNameIssued.RowId), row.Name.ExtractText(),
                recipient?.Object.RowId ?? 0, recipient?.Territory.RowId ?? 0,
                recipient is { } r ? new Vector3(r.X, r.Y, r.Z) : default, craftable, book));
        }

        var npcs = Levemetes.Select(l => l.Npc).ToHashSet();
        var places = new Dictionary<uint, Level>();
        foreach (var level in Services.Data.GetExcelSheet<Level>())
            if (npcs.Contains(level.Object.RowId)) places.TryAdd(level.Object.RowId, level);

        var quests = Services.Data.GetExcelSheet<Quest>();
        var questNames = new Dictionary<uint, string>();
        var counters = new Dictionary<uint, LeveCounter>();
        var used = leves.Select(l => l.Listing.Counter).ToHashSet();
        foreach (var (place, npc) in Levemetes)
        {
            if (!used.Contains(place)) continue;
            var gates = new List<QuestGate>();
            foreach (var id in UnlockQuests(npc))
            {
                if (quests.GetRowOrDefault(id) is not { } quest) continue;
                var previous = quest.PreviousQuest.Select(p => p.RowId).Where(p => p != 0).ToList();
                gates.Add(new QuestGate(id, quest.ClassJobLevel.Count > 0 ? quest.ClassJobLevel[0] : 0, ClassesOf(quest.ClassJobCategory0.RowId),
                    previous, quest.PreviousQuestJoin == 2));
                questNames[id] = quest.Name.ExtractText();
                foreach (var p in previous)
                    if (!questNames.ContainsKey(p)) questNames[p] = quests.GetRowOrDefault(p)?.Name.ExtractText() ?? "";
            }
            var (territory, position) = places.TryGetValue(npc, out var at) ? (at.Territory.RowId, new Vector3(at.X, at.Y, at.Z)) : (0u, default);
            counters[place] = new LeveCounter(place, Services.Data.GetExcelSheet<PlaceName>().GetRowOrDefault(place)?.Name.ExtractText() ?? "",
                npc, residents.GetRowOrDefault(npc)?.Singular.ExtractText() ?? "", territory, position,
                new CounterUnlock(place, gates, gates.Any(g => g.Classes == UnlockClasses.WarOrMagic)));
        }
        Services.Log.Information("Levequests: {Leves} delivery leves at {Counters} counters", leves.Count, counters.Count);
        return new LeveCatalogue(leves, counters, questNames);
    }

    /// <summary>
    /// The quests that open a levemete's counter: its GuildleveAssignment's quest (through ENpcBase), and for a starter
    /// counter all three starter routes, its own first.
    /// </summary>
    private static List<uint> UnlockQuests(uint npc)
    {
        var assignments = Services.Data.GetExcelSheet<GuildleveAssignment>();
        var own = 0u;
        if (Services.Data.GetExcelSheet<ENpcBase>().GetRowOrDefault(npc) is { } npcBase)
            foreach (var data in npcBase.ENpcData)
                if (data.RowId != 0 && assignments.GetRowOrDefault(data.RowId) is { Quest.Count: > 0 } assignment && assignment.Quest[0].RowId is > 65536 and var quest)
                {
                    own = quest;
                    break;
                }
        if (own == 0) return [];
        return StarterRoutes.Contains(own) ? [own, .. StarterRoutes.Where(q => q != own)] : [own];
    }

    /// <summary>Whose level a quest counts, by its ClassJobCategory: 1 all classes, 35 crafting and gathering, otherwise battle.</summary>
    private static UnlockClasses ClassesOf(uint category) => category switch
    {
        1 => UnlockClasses.Any,
        35 => UnlockClasses.HandOrLand,
        _ => UnlockClasses.WarOrMagic,
    };

    /// <summary>For a crafting class: whether it has a recipe for every item the leve asks for, and the master book one of them needs (0: none).</summary>
    private static (bool Craftable, uint Book) Recipes(GameCatalog catalog, LeveInfo leve)
    {
        if (leve.Job == 18) return (true, 0);
        var book = 0u;
        foreach (var item in leve.Slots.Select(s => s.ItemId).Distinct())
        {
            var recipes = catalog.RecipesFor(item).Where(r => r.Job.ClassJobId() == leve.Job).ToList();
            if (recipes.Count == 0) return (false, 0);
            if (recipes.All(r => r.MasterBook != 0) && book == 0) book = recipes[0].MasterBook;
        }
        return (true, book);
    }
}
