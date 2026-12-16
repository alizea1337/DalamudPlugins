using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Relics.Logic;

/// <summary>Craft estimates assume top payouts. The base and fishing bait have separate prices.</summary>
internal sealed record RelicNeeds(RelicStage Stage, bool MissingTool, IReadOnlyList<RelicShortfall> Components,
    int CraftsAtBestRating, int MaterialScrips);

/// <summary>One reading for all classes. Accepted maps a quest to the class that took it.</summary>
internal sealed record RelicReading(IReadOnlySet<uint> Completed, IReadOnlyDictionary<uint, uint> Accepted,
    IReadOnlyDictionary<uint, int> Held, IReadOnlyList<RatedItem> Collectables, bool InventoryLoaded,
    IReadOnlyDictionary<uint, int> Currencies);

internal abstract record RelicReason
{
    public sealed record InventoryUnknown : RelicReason;
    public sealed record CurrencyUnknown(uint Currency) : RelicReason;
    public sealed record StoryQuest(uint Quest, bool Accepted) : RelicReason;
    public sealed record BaseTool(uint Item, bool FromCoffer) : RelicReason;
    public sealed record PreviousTool(uint Item) : RelicReason;
    public sealed record CheckStorage : RelicReason;
    public sealed record StageQuest(uint Quest, uint? AcceptedAs) : RelicReason;
    public sealed record Component(RelicShortfall Need) : RelicReason;
    public sealed record Bait(uint Item, int Short) : RelicReason;
    public sealed record Scrips(uint Currency, int Short, int BaseCost = 0) : RelicReason
    {
        // The extra base price needs checking in the live shop. Supplies can be estimated separately.
        public int SuppliesShort => Math.Max(0, Short - BaseCost);
    }
}

internal sealed record RelicSnapshot(IReadOnlyDictionary<uint, RelicStatus> Classes,
    IReadOnlyDictionary<uint, uint> AcceptedUpgrades)
{
    public uint LastFinished { get; init; }

    // Keep tick order (including the coffer preference) intact. After an exchange give the next class its turn.
    public uint FirstReady
    {
        get
        {
            var first = 0u;
            var pastLast = LastFinished == 0;
            foreach (var (job, status) in Classes)
            {
                if (status.CanStart)
                {
                    if (pastLast) return job;
                    if (first == 0) first = job;
                }
                if (job == LastFinished) pastLast = true;
            }
            return first;
        }
    }
}

internal sealed record RelicStatus(RelicNeeds? Next, IReadOnlyList<RelicReason> Missing)
{
    public RelicPlan? Plan { get; init; }
    public string? ClassProblem { get; init; }
    public Plan? ProductionPlan { get; init; }
    public RunWork ProductionWork => ProductionPlan?.Count(Supply.Fish) > 0 ? RunWork.Fishing : RunWork.None;
    public IReadOnlyList<string> ProductionProblems { get; init; } = [];
    public RelicStatus WithProduction(Plan production, IReadOnlyList<string> problems, int current, int security, long spent = 0)
    {
        if (production.VendorGil > 0 && RelicRunState.VendorProblem(spent + production.VendorGil, current, security) is { } why)
            problems = [why, .. problems];
        return this with { ProductionPlan = production, ProductionProblems = problems };
    }

    public bool CanStart => Plan is { Ready: true } && ClassProblem == null && Next != null && ProductionProblems.Count == 0
        && Missing.All(m => m is RelicReason.StageQuest { AcceptedAs: null } or RelicReason.Component { Need.ToProduce: 0 }
            or RelicReason.CheckStorage || m is RelicReason.Component && Plan.Production.Count > 0);
    public bool Complete => Next == null && Missing.Count == 0;
    public bool ReadyToHandIn => Next != null && Missing.Count == 0;
}

internal static class RelicProgress
{
    public const uint Introduction = 70266;

    // The repeatable quests in order. Story quests gate the chain but never advance a class's tool.
    public static IReadOnlyList<uint> SplendorousQuests { get; } = [70267, 70268, 70304, 70305, 70339, 70340];

    // Keep the journal visible even when the class or stage it belongs to isn't on the page.
    public static RelicSnapshot Snapshot(IEnumerable<RelicLine> ticked, uint coffer, RelicReading reading)
    {
        var classes = new Dictionary<uint, RelicStatus>();
        var cofferAvailable = true;
        foreach (var line in ticked.DistinctBy(line => line.ClassJob))
        {
            var status = Reconcile(line, coffer, reading, first: cofferAvailable);
            classes.Add(line.ClassJob, status);
            if (status.Missing.Any(reason => reason is RelicReason.BaseTool { FromCoffer: true })) cofferAvailable = false;
        }
        return new(classes,
            reading.Accepted.Where(pair => SplendorousQuests.Contains(pair.Key)).ToDictionary());
    }

    public static RelicStatus Reconcile(RelicLine line, uint coffer, RelicReading reading, bool first = true)
    {
        // Even a visible base is inconclusive while a later tool might be in an unreadable container.
        if (!reading.InventoryLoaded) return new(null, [new RelicReason.InventoryUnknown()]);
        // A tool put in storage after accepting an upgrade is still needed for that quest.
        var active = line.Stages.Where(s => reading.Accepted.GetValueOrDefault(s.Quest) == line.ClassJob).MaxBy(s => s.Number);
        var next = Next(line.Stages, reading.Held, reading.Collectables, active?.Number ?? 1);
        if (next == null) return new(null, []);

        var missing = new List<RelicReason>();
        foreach (var quest in next.Stage.StoryGates)
            if (!reading.Completed.Contains(quest))
                missing.Add(new RelicReason.StoryQuest(quest, reading.Accepted.ContainsKey(quest)));

        // Later story gates are shared. They suggest a tool could be in storage, never that this class earned it.
        var missingAfterUnlock = next.MissingTool && (active != null || missing.Count == 0);
        var laterGate = line.Stages.Any(s => s.Number > next.Stage.Number && s.StoryGates.Any(q =>
            !next.Stage.StoryGates.Contains(q) && (reading.Completed.Contains(q) || reading.Accepted.ContainsKey(q))));

        // The extra base and this class's select materials draw on the same scrip balance.
        var baseCost = 0;
        if (next.MissingTool && next.Stage.Previous != line.Base.Item)
            missing.Add(new RelicReason.PreviousTool(next.Stage.Previous));
        else if (next.MissingTool)
        {
            var free = first && (!reading.Completed.Contains(Introduction) || reading.Held.GetValueOrDefault(coffer) > 0);
            missing.Add(new RelicReason.BaseTool(line.Base.Item, free));
            if (!free) baseCost = line.Base.Cost;
        }

        var stage = next.Stage.Quest;
        if (!reading.Accepted.TryGetValue(stage, out var job)) missing.Add(new RelicReason.StageQuest(stage, null));
        else if (job != line.ClassJob) missing.Add(new RelicReason.StageQuest(stage, job));

        foreach (var need in next.Components)
            if (need.ToHandIn > 0) missing.Add(new RelicReason.Component(need));

        var cost = baseCost + next.MaterialScrips;
        if (line.Bait is { } bait)
        {
            // One bait per top-rated catch, with both fish sharing a single quota in the last two stages.
            var extra = next.Components.Sum(AtBestRating) - reading.Held.GetValueOrDefault(bait.Item);
            if (extra > 0)
            {
                missing.Add(new RelicReason.Bait(bait.Item, extra));
                cost += extra * bait.Cost;
            }
        }

        var currency = line.Base.Currency;
        if (cost > 0)
        {
            if (!reading.Currencies.TryGetValue(currency, out var balance)) missing.Add(new RelicReason.CurrencyUnknown(currency));
            else if (balance < cost) missing.Add(new RelicReason.Scrips(currency, cost - balance, baseCost));
        }
        if (missingAfterUnlock || laterGate && missing.Count > 0) missing.Add(new RelicReason.CheckStorage());
        return new(next, missing);
    }

    /// <summary>Use the exact tools held for one class. A replica or another class's quest completion cannot count.</summary>
    public static RelicNeeds? Next(IReadOnlyList<RelicStage> stages, IReadOnlyDictionary<uint, int> held,
        IReadOnlyList<RatedItem> collectables, int firstStage = 1)
    {
        var completed = stages.Where(s => held.GetValueOrDefault(s.Tool) > 0).Select(s => s.Number).DefaultIfEmpty().Max();
        var next = stages.Where(s => s.Number > completed && s.Number >= firstStage).MinBy(s => s.Number);
        if (next == null) return null;

        var missing = next.Components.Select(c => c.Missing(held.GetValueOrDefault(c.Item), collectables)).ToArray();
        int crafts = 0, scrips = 0;
        foreach (var need in missing)
        {
            if (need.Component.Sources is not [{ Recipe: { } recipe }]) continue;
            var count = AtBestRating(need);
            crafts += count;
            var material = recipe.SelectMaterial;
            var perCraft = recipe.Ingredients.Single(i => i.ItemId == material.Item).Amount;
            scrips += Math.Max(0, count * perCraft - held.GetValueOrDefault(material.Item)) * material.Cost;
        }
        return new(next, held.GetValueOrDefault(next.Previous) <= 0, missing, crafts, scrips);
    }

    private static int AtBestRating(RelicShortfall need)
    {
        var best = need.Component.Sources.Max(s => s.Rating.Payout(int.MaxValue));
        return (need.ToProduce + best - 1) / best;
    }
}
