using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

internal readonly record struct RelicToolRow(uint Item, uint Category, uint Level);
internal readonly record struct RelicGilRow(uint Shop, int Index, uint Quest, RelicToolRow Tool, uint Price, bool Hq = false);
internal readonly record struct RelicInspectionRow(uint Group, uint Received, int Amount);
internal readonly record struct RelicCostRow(uint Item, uint Count, int Type = 0, int Collectability = 0);
internal readonly record struct RelicScripRow(uint Shop, int Index, int Mode, uint Item, uint Category,
    uint Count, uint SecondItem, uint SecondCount, RelicCostRow Cost, uint Quest, bool ExtraCost = false, bool ExtraReward = false)
{
    public bool Valid(IReadOnlyDictionary<uint, uint>? startingTools)
    {
        if (Item == 0 || Count != 1 || ExtraCost || Cost.Count is 0 or > int.MaxValue) return false;
        if (Shop == RelicRows.Materials)
            return Mode == 16 && Cost is { Item: 2, Type: 3 } && RelicPurchase.EmptyReward(SecondItem, SecondCount);
        if (ExtraReward || Shop is not (RelicRows.CrafterShop or RelicRows.GathererShop)
            || !RelicPurchase.PurpleScrips(Mode, Cost.Item, Shop == RelicRows.CrafterShop)) return false;
        // Only a predecessor from the first class reward can justify Quinnana's default count of one.
        var job = RelicRows.Job(Category);
        var expected = job != 0 && (job < 16) == (Shop == RelicRows.CrafterShop)
            ? startingTools?.GetValueOrDefault(job) ?? 0 : 0;
        return RelicPurchase.EmptyReward(SecondItem, SecondCount, Item, expected);
    }

    public RelicPurchase Purchase(uint currency) => new(Item, Shop, currency, (int)Cost.Count, Quest) { Row = Index };
}

internal sealed record RelicShopRow(uint Shop, int Index, int Mode, uint Item, RelicCostRow[] Costs,
    uint Count = 1, bool Hq = false, bool ExtraReward = false)
{
    public bool SingleReward => Mode == 2 && Item != 0 && Count == 1 && !Hq && !ExtraReward;
}
internal sealed record RelicRewardRow(uint Category, RelicToolRow Previous, RelicToolRow Tool,
    RelicCostRow[] Costs, int Required = 1, int Received = 1);
internal sealed record RelicRecipeRow(uint Id, uint Tool, uint CraftType, int Yield, bool Expert, Ingredient[] Ingredients);
internal sealed record RelicQuestRow(uint Id, uint[] Previous, bool Repeatable = false, int RewardType = 0,
    uint Reward = 0, uint End = 0);

/// <summary>Validate the sheet joins before they can become purchases or player steps.</summary>
internal static class RelicRows
{
    public const uint Prototypes = 263022, Supplies = 263021, Crafting = 3866625, Gathering = 1770303,
        Delicate = 3866628, Inconceivable = 1770332, Materials = 1770907, CrafterShop = 1770637, GathererShop = 1770638;

    // Single-class ClassJobCategory rows 9..19 correspond to CRP..FSH.
    public static uint Job(uint category) => category is >= 9 and <= 19 ? category - 1 : 0;

    public static RelicBarter Barter(RelicShopRow row)
    {
        if (row.Shop is not (Gathering or Inconceivable) || !row.SingleReward
            || row.Costs is not [{ Item: > 0, Count: > 0 and <= 999, Type: 0, Collectability: 0 } cost])
            throw new InvalidDataException(L($"Couldn’t verify the component exchange in shop {row.Shop}, row {row.Index}."));
        return new(row.Shop, row.Index, cost.Item, (int)cost.Count, row.Shop == Inconceivable);
    }

    public static Dictionary<uint, RelicPurchase> GilPrices(IEnumerable<RelicGilRow> rows, out uint bait)
    {
        var offers = new Dictionary<uint, RelicPurchase>();
        var jobs = new HashSet<uint>();
        bait = 0;
        foreach (var row in rows)
        {
            var tool = row.Tool;
            if (row.Shop == Supplies)
            {
                if (row.Index != 2) continue;
                if (tool.Item != 30136 || Job(tool.Category) != 18)
                    throw new InvalidDataException(L("The fishing bait has changed in the supplies shop."));
                bait = tool.Item;
            }
            else if (row.Shop != Prototypes || tool.Level != 440 || Job(tool.Category) == 0 || !jobs.Add(Job(tool.Category)))
                throw new InvalidDataException(L($"Check the class and level of the starting tool in shop {row.Shop}, row {row.Index}."));
            if (row.Hq || tool.Item == 0 || row.Price is 0 or > int.MaxValue
                || !offers.TryAdd(tool.Item, new(tool.Item, row.Shop, 1, (int)row.Price, row.Quest) { Row = row.Index }))
                throw new InvalidDataException(L($"Couldn’t read the gil price in shop {row.Shop}, row {row.Index}."));
        }
        if (bait == 0) throw new InvalidDataException(L("Couldn’t find the fishing bait in the supplies shop."));
        return offers;
    }

    public static HashSet<uint> Inspected(IEnumerable<RelicInspectionRow> rows)
    {
        var items = new HashSet<uint>();
        var groups = new HashSet<uint>();
        foreach (var row in rows)
        {
            if (row.Group is not (1 or 2) || row is { Amount: 0, Received: 0 }) continue;
            if (row.Amount <= 0 || row.Received == 0)
                throw new InvalidDataException(L($"Couldn’t read a Diadem inspection reward in group {row.Group}."));
            groups.Add(row.Group);
            items.Add(row.Received);
        }
        if (groups.Count != 2) throw new InvalidDataException(L("Couldn’t find both gathering classes’ Diadem inspection rewards."));
        return items;
    }

    public static (uint Coffer, Dictionary<uint, uint[]> Gates, Dictionary<uint, RelicQuestRow> Upgrades)
        Story(RelicTrack track, Func<uint, RelicQuestRow?> read)
    {
        static InvalidDataException Broken(uint id) => new(L($"Couldn’t verify the requirements for tool quest {id}."));
        RelicQuestRow Quest(uint id) => read(id) ?? throw Broken(id);
        var sky = track.Series == RelicSeries.Skysteel;
        uint Previous(RelicQuestRow quest)
        {
            if (!sky) return quest.Previous is [> 0 and var first, ..] ? first : throw Broken(quest.Id);
            return quest.Previous.Where(id => id != 0).ToArray() is [var only] ? only : throw Broken(quest.Id);
        }

        var intro = Quest(track.Introduction);
        if (sky ? intro.Repeatable || intro.RewardType != 1 || intro.Reward != 29679
            : !RelicProgress.IsCofferReward(intro.Repeatable, intro.RewardType, intro.Reward))
            throw new InvalidDataException(L($"Couldn’t verify the tool coffer from quest {intro.Id}."));
        var gates = intro.Previous.Where(id => id != 0).Append(intro.Id).ToList();
        if (sky)
        {
            var opening = Quest(Previous(intro));
            if (opening.Repeatable) throw Broken(opening.Id);
            gates.Insert(0, Previous(opening));
        }
        var result = new Dictionary<uint, uint[]>();
        var upgrades = new Dictionary<uint, RelicQuestRow>();
        var preceding = intro.Id;
        foreach (var step in track.Steps.Where(s => s.Quest != 0))
        {
            var quest = Quest(step.Quest);
            if (!quest.Repeatable || quest.RewardType != 6 || quest.Reward == 0 || quest.End == 0
                || step.Npc != 0 && step.Npc != quest.End) throw Broken(quest.Id);
            var story = new Stack<uint>();
            for (var id = Previous(quest); id != preceding;)
            {
                var gate = Quest(id);
                if (gate.Repeatable || story.Contains(id) || gates.Contains(id)) throw Broken(id);
                story.Push(id);
                id = Previous(gate);
            }
            gates.AddRange(story);
            if (step.Gates != null && !step.Gates.SequenceEqual(gates)) throw Broken(quest.Id);
            result.Add(quest.Id, gates.ToArray());
            upgrades.Add(quest.Id, quest);
            preceding = quest.Id;
        }
        return (intro.Reward, result, upgrades);
    }
}
