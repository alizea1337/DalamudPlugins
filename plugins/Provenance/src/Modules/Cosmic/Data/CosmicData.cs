using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Core.Logic.Crafting;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic.Data;

/// <summary>Something the Cosmocredit Exchange sells, with where it sits in the shop.</summary>
/// <param name="Index">Its row in the special shop, which is the order the shop window lists it in.</param>
/// <param name="MateriaParam">For materia: the stat it adds (BaseParam), else 0; <paramref name="MateriaGrade"/> its grade.</param>
/// <param name="Currency">What it costs: Cosmocredits, or a planet's dronebits.</param>
/// <param name="Planet">Only sold on this planet (Drone Modules, at Kaede); null: at the Cosmocredit trader on every planet.</param>
internal sealed record CosmicShopItem(uint ShopId, int Index, uint ItemId, string Name, int Count, int Cost, uint Icon,
    uint MateriaParam = 0, int MateriaGrade = -1, uint Currency = Planets.Cosmocredit, Planet? Planet = null)
{
    public bool Dronebits => Planet?.Dronebit() == Currency;
    public bool Tokens => Planet?.ExplorationToken() == Currency;
}

/// <summary>An NPC on a planet the loop walks to.</summary>
/// <param name="Stand">Where a player stands to talk to it, when it's behind a counter with no floor at its own feet
/// (walking to the NPC itself would end on whatever floor is nearest, a balcony above it for one).</param>
internal sealed record CosmicNpc(uint Id, uint Territory, Vector3 Position, Vector3? Stand = null);

/// <summary>
/// Cosmic Exploration from the game data: the stellar missions with their recipes, supplies and rewards, the
/// Cosmocredit Exchange's stock, and the NPCs a run goes to. Built with the catalog, off the game thread.
/// </summary>
internal sealed class CosmicData
{
    public IReadOnlySet<uint> ReducibleItems { get; private set; } = new HashSet<uint>();
    /// <summary>What every crafting mission hands out to craft from.</summary>
    public const uint CosmicContainer = 48233;

    /// <summary>Mare Lamentorum's Bestways Burrow aetheryte: "Travel to …" takes you to the newest planet.</summary>
    public const uint BestwaysBurrow = 175;
    public const uint MareLamentorum = 959;
    /// <summary>Drivingway in Mare Lamentorum: goes to any unlocked planet.</summary>
    public static readonly CosmicNpc Drivingway = new(1052581, MareLamentorum, new Vector3(27.2f, -137.4f, -411.7f));

    public const uint MaterialMiracle = CosmicCraftActions.MiracleId;
    public const uint StellarSteadyHand = CosmicCraftActions.SteadyHandId;

    /// <summary>Cosmocredit Exchange rows: cosmetics and mounts, and materials, materia and items.</summary>
    public static readonly uint[] CosmocreditShops = { 1770945, 1770977 };

    /// <summary>Drone Modules for dronebits, per planet (Kaede opens them through her talk).</summary>
    public static readonly (uint Shop, Planet Planet)[] DroneShops = { (1771006, Planet.Oizys), (1771038, Planet.Auxesia) };
    private static readonly (uint Shop, Planet Planet)[] TokenShops =
        { (1770974, Planet.Phaenna), (1771007, Planet.Oizys), (1771037, Planet.Auxesia) };

    /// <summary>Kaede, who trades dronebits for Drone Modules (Oizys and Auxesia).</summary>
    public static CosmicNpc? DroneTrader(Planet p) => p switch
    {
        Planet.Oizys => new CosmicNpc(1052654, 1310, new Vector3(-206.4f, 0.5f, 131.1f)),
        Planet.Auxesia => new CosmicNpc(1056828, 1319, new Vector3(302.2f, 205.6f, 398.6f)),
        _ => null,
    };

    /// <summary>Orbitingway, at the Cosmic Fortunes counter.</summary>
    public static CosmicNpc Fortunes(Planet p) => p switch
    {
        Planet.SinusArdorum => new CosmicNpc(1052612, 1237, new Vector3(18.8f, 2.2f, -18.9f)),
        Planet.Phaenna => new CosmicNpc(1052642, 1291, new Vector3(358.8f, 53.2f, -438.9f)),
        Planet.Oizys => new CosmicNpc(1052652, 1310, new Vector3(-157.7f, 1.2f, 154.0f)),
        _ => new CosmicNpc(1056826, 1319, new Vector3(291.0f, 206.2f, 349.4f)),
    };

    /// <summary>Every NPC id Orbitingway has (Sinus Ardorum swaps hers as it's built up).</summary>
    public static readonly HashSet<uint> FortuneIds = new() { 1052590, 1052602, 1052611, 1052612, 1052642, 1052652, 1056826 };

    /// <summary>Researchingway, who upgrades cosmic tools for the research data (one per planet).</summary>
    public static CosmicNpc Researcher(Planet p) => p switch
    {
        Planet.SinusArdorum => new CosmicNpc(1052605, 1237, new Vector3(-18.9f, 2.2f, 18.8f), new Vector3(-16.0f, 1.7f, 16.1f)),
        Planet.Phaenna => new CosmicNpc(1052629, 1291, new Vector3(321.2f, 53.2f, -401.2f), new Vector3(323.9f, 52.7f, -404.1f)),
        Planet.Oizys => new CosmicNpc(1052647, 1310, new Vector3(-202.3f, 1.2f, 122.0f), new Vector3(-199.1f, 0.5f, 122.0f)),
        _ => new CosmicNpc(1056821, 1319, new Vector3(291.0f, 206.2f, 402.6f), new Vector3(291.1f, 205.6f, 399.6f)),
    };

    /// <summary>Every NPC id Researchingway has (found by his name, so a planet's later phases count too).</summary>
    public HashSet<uint> ResearcherIds { get; } = new();

    /// <summary>The research each tool stage needs (the same for every class); null when it couldn't be read.</summary>
    public ToolTable? Tools { get; private set; }

    /// <summary>Per class (8 … 18), the item of each tool stage (index = stage).</summary>
    private readonly Dictionary<uint, uint[]> toolItems = new();

    /// <summary>The item of a class's tool at a stage, or 0.</summary>
    public uint ToolItem(uint classJob, int stage)
        => toolItems.TryGetValue(classJob, out var items) && stage >= 0 && stage < items.Length ? items[stage] : 0;

    private readonly Dictionary<uint, CosmicMission> missions = new();
    private readonly Dictionary<(Planet, uint), List<CosmicMission>> byClass = new();

    public IReadOnlyCollection<CosmicMission> Missions => missions.Values;
    public IReadOnlyList<CosmicShopItem> Shop { get; private set; } = Array.Empty<CosmicShopItem>();

    /// <summary>The highest-grade crafter and gatherer materia the exchange sells, one per stat.</summary>
    public IReadOnlyList<CosmicShopItem> TopMateria { get; private set; } = Array.Empty<CosmicShopItem>();

    public CosmicMission? Mission(uint id) => missions.GetValueOrDefault(id);

    /// <summary>A class's missions on a planet (as main class or as either class of a two-class mission).</summary>
    public IReadOnlyList<CosmicMission> For(Planet planet, uint classJob)
        => byClass.TryGetValue((planet, classJob), out var l) ? l : Array.Empty<CosmicMission>();

    /// <summary>The Cosmocredit trader on a planet.</summary>
    public static CosmicNpc Trader(Planet p) => p switch
    {
        Planet.SinusArdorum => new CosmicNpc(1052608, 1237, new Vector3(18.3f, 1.7f, 19.4f)),
        Planet.Phaenna => new CosmicNpc(1052640, 1291, new Vector3(358.3f, 52.7f, -400.4f)),
        Planet.Oizys => new CosmicNpc(1052650, 1310, new Vector3(-202.2f, 0.7f, 152.5f)),
        _ => new CosmicNpc(1056824, 1319, new Vector3(317.7f, 205.8f, 376.7f)),
    };

    /// <summary>Every NPC id the trader has across a planet's phases (Sinus Ardorum swaps hers as it's built up).</summary>
    public static readonly HashSet<uint> TraderIds = new() { 1052588, 1052600, 1052607, 1052608, 1052640, 1052650, 1056824 };

    /// <summary>Cruisingway, who flies between planets.</summary>
    public static CosmicNpc Cruiser(Planet p) => p switch
    {
        Planet.SinusArdorum => new CosmicNpc(1052624, 1237, new Vector3(-42.0f, 11.9f, -95.7f)),
        Planet.Phaenna => new CosmicNpc(1052625, 1291, new Vector3(277.3f, 52.0f, -377.4f)),
        Planet.Oizys => new CosmicNpc(1052644, 1310, new Vector3(-204.4f, 0.5f, 66.5f)),
        _ => new CosmicNpc(1056818, 1319, new Vector3(366.1f, 204.1f, 395.6f)),
    };

    public static CosmicData Build()
    {
        var d = new CosmicData();
        try
        {
            d.IndexMissions(LoadScores());
            d.ReducibleItems = Services.Data.GetExcelSheet<WKSItemInfo>().Where(r => r.Item.ValueNullable is
                { IsCollectable: true, AetherialReduce: > 0 }).Select(r => r.Item.RowId).ToHashSet();
            d.CheckRoutes();
            d.IndexShop();
            d.IndexTools();
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "Couldn't read Cosmic Exploration's missions");
        }
        return d;
    }

    /// <summary>Class score per mission at bronze, from the shipped table (measured runs; the game data doesn't say).</summary>
    private static Dictionary<uint, int> LoadScores()
    {
        var scores = new Dictionary<uint, int>();
        try
        {
            using var stream = typeof(CosmicData).Assembly.GetManifestResourceStream("Provenance.Resources.cosmicscores.json");
            if (stream == null)
            {
                Services.Log.Warning("cosmicscores.json is missing from the plugin; the class score goal only knows what runs measure");
                return scores;
            }
            using var doc = JsonDocument.Parse(stream);
            foreach (var e in doc.RootElement.GetProperty("scores").EnumerateObject())
                if (uint.TryParse(e.Name, out var id)) scores[id] = e.Value.GetInt32();
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "Couldn't read cosmicscores.json");
        }
        return scores;
    }

    private void IndexMissions(IReadOnlyDictionary<uint, int> scores)
    {
        var recipes = Services.Data.GetExcelSheet<Recipe>();
        var evaluation = Services.Data.GetSubrowExcelSheet<WKSMissionToDoEvalutionItem>();
        var holes = FishingHoles(evaluation);
        foreach (var row in Services.Data.GetExcelSheet<WKSMissionUnit>())
        {
            var name = CleanName(row.Name.ExtractText());
            if (name.Length == 0 || row.ClassJobCategory.Count == 0) continue;
            var first = row.ClassJobCategory[0].RowId;
            if (first is < 9 or > 19) continue;
            var second = row.ClassJobCategory.Count > 1 && row.ClassJobCategory[1].RowId is >= 9 and <= 19 ? row.ClassJobCategory[1].RowId - 1 : 0;

            var kinds = MissionKind.None;
            if (row.IsSpecialQuest) kinds |= MissionKind.Critical;
            if (row.LockedBehind.RowId != 0) kinds |= MissionKind.Chained;
            if (row.Unknown2) kinds |= MissionKind.Master;
            if (second != 0) kinds |= MissionKind.TwoClass;
            if (row.WKSMissionLotterySpecialCond.RowId != 0 && row.WKSMissionLotterySpecialCond.ValueNullable is { } cond)
            {
                if (cond.WeatherRequired.RowId != 0) kinds |= MissionKind.Weather;
                else if (cond.StartTimeHour != cond.EndTimeHour) kinds |= MissionKind.Time;
            }

            // The recipes, the ones whose result another one takes first.
            var steps = new List<MissionStep>();
            if (row.WKSMissionRecipe.RowId != 0 && row.WKSMissionRecipe.ValueNullable is { } mr)
                foreach (var r in mr.Recipe)
                {
                    if (r.RowId == 0 || recipes.GetRowOrDefault(r.RowId) is not { } recipe || recipe.ItemResult.RowId == 0) continue;
                    var ingredient = recipe.Ingredient.Count > 0 ? recipe.Ingredient[0].RowId : 0;
                    var amount = recipe.AmountIngredient.Count > 0 ? recipe.AmountIngredient[0] : 0;
                    if (ingredient == 0) continue;
                    steps.Add(new MissionStep(recipe.RowId, recipe.ItemResult.RowId, ingredient, Math.Max(1, (int)amount), Math.Max(1, (int)recipe.AmountResult)));
                }
            steps = Ordered(steps);

            // Every objective (Tool Mastery has three, a red alert's missions two); the first one is what the mission is.
            var objectives = new List<MissionObjective>(row.MissionToDo.Count);
            foreach (var todoRef in row.MissionToDo)
                if (todoRef.RowId != 0 && todoRef.ValueNullable is { } t)
                    objectives.Add(Objective(t, evaluation, holes));
            var lead = objectives.Count > 0 ? objectives[0] : null;
            var targets = lead != null ? new List<MissionTarget>(lead.Targets) : new List<MissionTarget>();
            var action = lead?.Action ?? StellarAction.None;
            var charges = lead?.ActionCharges ?? 0;
            // A crafting mission with no item named: whatever its last recipe makes, once.
            if (targets.Count == 0 && steps.Count > 0) targets.Add(new MissionTarget(steps[^1].ItemId, 1));

            uint supplied = 0;
            var suppliedCount = 0;
            uint bait = 0;
            var baits = new List<MissionBait>();
            if (row.WKSMissionSupplyItem.ValueNullable is { } supply)
                for (var i = 0; i < supply.Item.Count; i++)
                {
                    if (supply.Item[i].ValueNullable is not { } info || info.Item.RowId == 0) continue;
                    // Sub-category 5: bait for stellar missions (999 of it: as much as the mission takes); anything else is what the crafts start from.
                    if (info.WKSItemSubCategory.RowId == 5)
                    {
                        bait = info.Item.RowId;
                        baits.Add(new MissionBait(bait, i < supply.ItemCount.Count ? supply.ItemCount[i] : 0));
                        continue;
                    }
                    if (supplied != 0) continue;
                    supplied = info.Item.RowId;
                    suppliedCount = i < supply.ItemCount.Count ? supply.ItemCount[i] : 0;
                }
            var marker = lead?.Marker;

            var reward = row.MissionReward.ValueNullable is { } rw
                ? new MissionReward(rw.CosmoCredits, rw.PlanetCredits, rw.BaseDronebits, rw.Item.RowId, rw.Item.RowId != 0 ? rw.ItemCount : 0)
                {
                    Research = Research(rw),
                    ExperienceModifiers = rw.ExpModifier.Select(n => (int)n).ToArray(),
                }
                : new MissionReward(0, 0, 0);
            reward = reward with { Score = scores.GetValueOrDefault(row.RowId) };

            var mission = new CosmicMission(row.RowId, name, Planets.OfMission(row.RowId), first - 1, second,
                (MissionRank)Math.Clamp((int)row.LevelGroup, 1, 6), kinds, row.MissionTime, (int)row.SilverStarRequirement,
                (int)row.GoldStarRequirement, steps, supplied, suppliedCount, targets, action, charges, reward, row.LockedBehind.RowId, marker, bait, objectives)
            {
                Baits = baits,
            };
            missions[row.RowId] = mission;
            Note(mission.Planet, mission.ClassJob, mission);
            if (second != 0) Note(mission.Planet, second, mission);
        }
        var fisher = missions.Values.Where(m => m.IsFisherMission).ToList();
        Services.Log.Information("Cosmic Exploration: {Missions} missions, {Crafts} of them crafting; {Fisher} fisher missions, {Holes} with their fishing hole known",
            missions.Count, missions.Values.Count(m => m.IsCraft), fisher.Count, fisher.Count(m => m.FishingSpot != 0));
    }

    /// <summary>Collector's Stellar Standard and Greater Reach, the gatherers' mission actions.</summary>
    public const uint CollectorsStellarStandard = 41307;
    public const uint GreaterReach = 42060;

    /// <summary>The Stellar Hookset on ordinary fisher missions and the charged Multihook.</summary>
    public const uint StellarHookset = 41278;
    public const uint Multihook = 42059;

    /// <summary>
    /// One WKSMissionToDo row. Field names as in Dalamud's Lumina: the bronze score is <c>Unknown2</c>, the action's
    /// charges <c>Unknown14</c>, the scored items' WKSMissionToDoEvalutionItem row <c>Unknown10</c>, the fisher's
    /// RequiredFishVariety <c>Unknown9</c>, RequiredFishQuantity <c>Unknown17</c> and fishing index <c>Unknown12</c>.
    /// </summary>
    /// <param name="holes">Each fisher objective's own fishing hole and the fish there (<see cref="FishingHoles"/>).</param>
    private static MissionObjective Objective(WKSMissionToDo t, Lumina.Excel.SubrowExcelSheet<WKSMissionToDoEvalutionItem> evaluation,
        IReadOnlyDictionary<uint, (uint Spot, IReadOnlyList<uint> Fish)> holes)
    {
        var targets = new List<MissionTarget>();
        for (var i = 0; i < t.RequiredItem.Count && i < t.RequiredItemQuantity.Count; i++)
            if (t.RequiredItem[i].ValueNullable?.Item.RowId is > 0 and var item && t.RequiredItemQuantity[i] > 0)
                targets.Add(new MissionTarget(item, t.RequiredItemQuantity[i]));
        var scored = ScoredItems(t, evaluation);
        var action = t.TemporaryAction.RowId switch
        {
            MaterialMiracle => StellarAction.MaterialMiracle,
            StellarSteadyHand => StellarAction.SteadyHand,
            CollectorsStellarStandard => StellarAction.CollectorsStandard,
            GreaterReach => StellarAction.GreaterReach,
            StellarHookset => StellarAction.StellarHookset,
            Core.Logic.Fishing.FishingIds.MasteryHookset => StellarAction.MasteryHookset,
            Multihook => StellarAction.Multihook,
            _ => StellarAction.None,
        };
        // Greater Reach has no count (it lights up on chains), nor has Stellar Hookset (a recast only); the others have one charge at least.
        var charges = action switch
        {
            StellarAction.None or StellarAction.StellarHookset => 0,
            StellarAction.GreaterReach => t.Unknown14,
            _ => Math.Max(1, (int)t.Unknown14),
        };
        MissionMarker? marker = null;
        if (t.MapMarker.ValueNullable is { } m && (m.X != 0 || m.Y != 0))
            marker = new MissionMarker(m.X - 1024f, m.Y - 1024f, m.Radius);
        var text = t.WKSMissionText.RowId;
        var hole = holes.TryGetValue(t.RowId, out var h) ? h : (Spot: 0u, Fish: (IReadOnlyList<uint>)Array.Empty<uint>());
        return new MissionObjective(text, GatherGoals.FromText(text), t.MissionType, (int)t.Unknown2, t.MapMarker.RowId, marker, targets, scored, action, charges)
        {
            BonusSeconds = t.Unknown19 != 0 ? Services.Data.GetExcelSheet<WKSMissionToDoRecover>().GetRowOrDefault(t.Unknown19)?.Unknown0 ?? 0 : 0,
            FishVariety = t.Unknown9,
            FishCount = t.Unknown17,
            FishingSpot = hole.Spot,
            AreaFish = hole.Fish,
        };
    }

    /// <summary>The items an objective scores (its WKSMissionToDoEvalutionItem row, <c>Unknown10</c>), each once.</summary>
    private static List<uint> ScoredItems(WKSMissionToDo t, Lumina.Excel.SubrowExcelSheet<WKSMissionToDoEvalutionItem> evaluation)
    {
        var scored = new List<uint>();
        if (t.Unknown10 != 0 && evaluation.HasRow(t.Unknown10))
            foreach (var e in evaluation.GetRow(t.Unknown10))
                if (e.Item.ValueNullable?.Item.RowId is > 0 and var item && !scored.Contains(item)) scored.Add(item);
        return scored;
    }

    /// <summary>
    /// Every fisher objective's own fishing hole (by WKSMissionToDo row), with the fish there: from each objective's fishing
    /// index (<c>Unknown12</c>), its mission's PlaceName and the fish it names, matched to the FishingSpot rows by
    /// <see cref="MissionSpots"/>.
    /// </summary>
    private static Dictionary<uint, (uint Spot, IReadOnlyList<uint> Fish)> FishingHoles(Lumina.Excel.SubrowExcelSheet<WKSMissionToDoEvalutionItem> evaluation)
    {
        var objectives = new List<SpotObjective>();
        foreach (var unit in Services.Data.GetExcelSheet<WKSMissionUnit>())
            foreach (var todoRef in unit.MissionToDo)
            {
                if (todoRef.RowId == 0 || todoRef.ValueNullable is not { Unknown12: > 0 } t) continue;
                var wanted = new List<uint>();
                foreach (var r in t.RequiredItem)
                    if (r.ValueNullable?.Item.RowId is > 0 and var item) wanted.Add(item);
                wanted.AddRange(ScoredItems(t, evaluation));
                objectives.Add(new SpotObjective(t.RowId, t.Unknown12, unit.PlaceName.RowId, wanted));
            }
        var spots = new List<CosmicSpot>();
        var fish = new Dictionary<uint, IReadOnlyList<uint>>();
        foreach (var row in Services.Data.GetExcelSheet<FishingSpot>())
        {
            var items = row.Item.Select(i => i.RowId).Where(i => i != 0).ToList();
            if (items.Count == 0 || row.PlaceName.RowId == 0) continue;
            spots.Add(new CosmicSpot(row.RowId, row.PlaceName.RowId, items));
            fish[row.RowId] = items;
        }
        var holes = new Dictionary<uint, (uint, IReadOnlyList<uint>)>();
        foreach (var (todo, spot) in MissionSpots.Resolve(objectives, spots))
            holes[todo] = (spot, fish[spot]);
        return holes;
    }

    /// <summary>Notes how many of the miner's and botanist's missions the shipped routes cover (the rest search the area).</summary>
    private void CheckRoutes()
    {
        var table = CosmicRoutes.Table;
        var gather = missions.Values.Where(m => m.IsGatherMission).ToList();
        var uncovered = gather.Where(m => table.Route(m.MapMarker) == null).Select(m => m.MapMarker).Distinct().ToList();
        Services.Log.Information("Cosmic routes: {Routes} areas from {Generated}; {Gather} gathering missions, {Uncovered} areas without a route{List}",
            table.Routes.Count, table.Generated, gather.Count, uncovered.Count, uncovered.Count == 0 ? "" : " (" + string.Join(", ", uncovered) + ")");
    }

    /// <summary>The research a mission pays: up to three entries, each a class's tool (rows 1 to 11 = job 8 to 18), a type and an amount.</summary>
    private static IReadOnlyList<ResearchGain> Research(WKSMissionReward rw)
    {
        var gains = new List<ResearchGain>(3);
        for (var i = 0; i < rw.Tool.Count && i < rw.TypeIndex.Count && i < rw.ResearchReward.Count; i++)
        {
            var tool = rw.Tool[i].RowId;
            if (tool is < 1 or > 11 || rw.TypeIndex[i] is < 1 or > CosmicTools.Types || rw.ResearchReward[i] == 0) continue;
            gains.Add(new ResearchGain(tool + 7, rw.TypeIndex[i], rw.ResearchReward[i]));
        }
        return gains.Count == 0 ? Array.Empty<ResearchGain>() : gains;
    }

    /// <summary>The tool stages: what each needs (one table for every class), each class's tool items, and Researchingway's ids.</summary>
    private void IndexTools()
    {
        var classes = Services.Data.GetExcelSheet<WKSCosmoToolClass>();
        foreach (var row in classes)
        {
            if (row.RowId is < 1 or > 11) continue;
            toolItems[row.RowId + 7] = row.Stages.Select(st => st.Item.RowId).ToArray();
            if (Tools == null && row.DataAmount.ValueNullable is { } amount)
            {
                var required = amount.Stages.Select(st => st.RequiredAmount.Take(CosmicTools.Types).Select(v => (int)v).ToArray()).ToArray();
                var max = amount.Stages.Select(st => st.MaxAmount.Take(CosmicTools.Types).Select(v => (int)v).ToArray()).ToArray();
                Tools = new ToolTable(required, max);
            }
        }
        // Researchingway by name: each planet's own, and any later phase's.
        var residents = Services.Data.GetExcelSheet<ENpcResident>();
        var name = residents.GetRowOrDefault(Researcher(Planet.SinusArdorum).Id)?.Singular.ExtractText() ?? "";
        foreach (var p in Planets.All) ResearcherIds.Add(Researcher(p).Id);
        if (name.Length > 0)
            foreach (var r in residents)
                if (r.Singular.ExtractText() == name) ResearcherIds.Add(r.RowId);
        Services.Log.Information("Cosmic tools: {Stages} stages, {Classes} classes, Researchingway ids {Ids}", Tools?.Stages ?? 0, toolItems.Count, ResearcherIds.Count);
    }

    private void Note(Planet planet, uint classJob, CosmicMission mission)
    {
        if (!byClass.TryGetValue((planet, classJob), out var list)) byClass[(planet, classJob)] = list = new();
        list.Add(mission);
    }

    /// <summary>A step after the step that makes its ingredient; otherwise as listed.</summary>
    private static List<MissionStep> Ordered(List<MissionStep> steps)
    {
        var ordered = new List<MissionStep>(steps.Count);
        var left = new List<MissionStep>(steps);
        while (left.Count > 0)
        {
            var next = left.FirstOrDefault(s => !left.Any(o => o != s && o.ItemId == s.IngredientId)) ?? left[0];
            ordered.Add(next);
            left.Remove(next);
        }
        return ordered;
    }

    /// <summary>The name without the level-sync glyph and the "EX: ", "EX+: " and "Master: " the rank already says.</summary>
    private static string CleanName(string name)
    {
        name = name.TrimStart('', ' ');
        foreach (var prefix in new[] { "EX+: ", "EX: ", "Master: " })
            if (name.StartsWith(prefix, StringComparison.Ordinal)) return name[prefix.Length..].Trim();
        return name.Trim();
    }

    private void IndexShop()
    {
        var items = Services.Data.GetExcelSheet<Item>();
        var materia = MateriaItems.ByItem;
        var stock = new List<CosmicShopItem>();
        var shops = CosmocreditShops.Select(id => (Shop: id, Currency: Planets.Cosmocredit, Planet: (Planet?)null))
            .Concat(DroneShops.Select(d => (d.Shop, d.Planet.Dronebit(), (Planet?)d.Planet)))
            .Concat(TokenShops.Select(t => (t.Shop, t.Planet.ExplorationToken(), (Planet?)t.Planet)));
        foreach (var (shopId, currency, planet) in shops)
        {
            if (Services.Data.GetExcelSheet<SpecialShop>().GetRowOrDefault(shopId) is not { } shop) continue;
            var index = 0;
            foreach (var entry in shop.Item)
            {
                var goods = entry.ReceiveItems.Where(r => r.Item.RowId != 0 && r.ReceiveCount > 0).ToArray();
                if (goods.Length == 0) continue;
                var at = index++;
                var costs = entry.ItemCosts.Where(c => c.ItemCost.RowId != 0 && c.CurrencyCost > 0).ToArray();
                if (goods.Length != 1 || costs.Length != 1 || costs[0].ItemCost.RowId != currency ||
                    items.GetRowOrDefault(goods[0].Item.RowId) is not { } item) continue;
                var (count, price) = (goods[0].ReceiveCount, costs[0].CurrencyCost);
                var (param, grade) = materia.GetValueOrDefault(item.RowId, (0u, -1));
                stock.Add(new CosmicShopItem(shopId, at, item.RowId, item.Name.ExtractText(), Math.Max(1, (int)count), (int)price, item.Icon, param, grade, currency, planet));
            }
        }
        Shop = stock;
        // Crafting (70 craftsmanship, 71 control, 11 CP) and gathering (72 gathering, 73 perception, 10 GP) materia, the top grade of each.
        var stats = new uint[] { 70, 71, 11, 72, 73, 10 };
        TopMateria = stats.Select(p => stock.Where(s => s.MateriaParam == p && s.Currency == Planets.Cosmocredit).MaxBy(s => s.MateriaGrade)).OfType<CosmicShopItem>().ToList();
    }
}

/// <summary>Cosmic Exploration's data as the Cosmic module asks a catalogue for it.</summary>
internal static class CosmicCatalogAccess
{
    /// <summary>Cosmic Exploration's missions, trader stock and NPCs, as read with this catalogue.</summary>
    public static CosmicData Cosmic(this Core.Data.GameCatalog catalog) => catalog.Part<CosmicData>();
}
