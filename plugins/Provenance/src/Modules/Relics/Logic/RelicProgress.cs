using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

/// <summary>Craft estimates assume top payouts. The base and fishing bait have separate prices.</summary>
internal sealed record RelicNeeds(RelicStage Stage, bool MissingTool, IReadOnlyList<RelicShortfall> Components,
    int CraftsAtBestRating, int MaterialScrips)
{
    internal IReadOnlyList<(RelicPurchase Offer, int Short)> Materials { get; init; } = [];
    internal IReadOnlyList<DiademRequest> Diadem { get; init; } = [];
}

/// <summary>One reading for all classes. Accepted maps a quest to the class that took it.</summary>
internal sealed record RelicReading(IReadOnlySet<uint> Completed, IReadOnlyDictionary<uint, uint> Accepted,
    IReadOnlyDictionary<uint, int> Held, IReadOnlyList<RatedItem> Collectables, bool InventoryLoaded,
    IReadOnlyDictionary<uint, int> Currencies, IReadOnlySet<uint>? StoredBases = null,
    IReadOnlyDictionary<uint, int>? CompletedStages = null, bool StorageUnknown = false,
    IReadOnlySet<uint>? CompletedUpgrades = null)
{
    internal LegacyAccount? Legacy { get; init; }
    internal IReadOnlySet<uint>? Inspected { get; init; }
}

internal abstract record RelicReason
{
    public sealed record InventoryUnknown : RelicReason;
    public sealed record AchievementsUnknown : RelicReason;
    public sealed record CurrencyUnknown(uint Currency) : RelicReason;
    public sealed record StoryQuest(uint Quest, bool Accepted, bool Take = false) : RelicReason
    {
        public string Instruction(string name, string giver)
        {
            if (Accepted) return L($"Finish \"{name}\" in your journal.");
            if (Take) return L($"Take \"{name}\" from {giver}.");
            // Event objects can contain unresolved noun inflections, e.g. the German recruitment notice.
            return giver.Length == 0 || giver.Contains('[') ? L($"Complete {name} first.") : L($"Complete \"{name}\" from {giver}.");
        }
    }
    public sealed record BaseTool(uint Item, bool FromCoffer) : RelicReason;
    public sealed record CofferForOtherClass(uint Item, uint Job) : RelicReason
    {
        public string Instruction(string coffer, string job, string item) =>
            L($"Open {coffer} as {job} first, or buy {item} yourself.");
    }
    public sealed record PreviousTool(uint Item) : RelicReason;
    public sealed record StoredTool(uint Item) : RelicReason
    {
        public string Instruction(string name) => L($"Move {name} from your retainer or saddlebag to your bags.");
    }
    public sealed record CheckStorage(bool Stored = false) : RelicReason
    {
        public string Instruction(string? coffer) => Stored
            ? L("Move your starting tool from your retainer or saddlebag to your bags.")
            : coffer != null
                ? L($"Your starting tool may be with your retainers or in saddlebags that haven’t loaded. You can use {coffer} instead.")
                : L("Check your retainers and saddlebags for this class’s tool.");
    }
    public sealed record StageQuest(uint Quest, uint? AcceptedAs) : RelicReason
    {
        public string Instruction(string name, string giver, Func<uint, string> jobName) => AcceptedAs switch
        {
            null => L($"Take \"{name}\" from {giver} on this class."),
            < 8 or > 18 => L($"\"{name}\" is in your journal. Check which class took it."),
            { } job => L($"You took \"{name}\" as {jobName(job)}. Finish it on that class first."),
        };
    }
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
    internal RelicSeries Series { get; init; }
    public uint LastFinished { get; init; }
    internal RelicReading? Reading { get; init; }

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
    internal LegacyWork? Work { get; init; }
    internal IReadOnlyList<RelicSupplyOrder> Orders => Work?.Orders ?? [];
    internal RelicSupplyOrder? BuyNow => Work?.BuyNow;
    internal RelicReason.Bait? GilBait { get; init; }
    public RelicPurchase? BaseOffer { get; init; }
    public bool CheckStorage { get; init; }
    public int? Balance { get; init; }
    public string? BaseProblem { get; init; }
    public string? ClassProblem { get; init; }
    // The stage estimate works with automation off. Only a fresh production preview can order a trip.
    internal IReadOnlyList<DiademRequest>? ProductionTrips { get; init; }
    internal IReadOnlyList<DiademRequest> Diadem => ProductionTrips ?? Next?.Diadem ?? [];
    public DiademRequest? Trip => ProductionProblems.Count == 0 && ProductionTrips is [var first, ..] ? first : null;
    public Plan? ProductionPlan { get; init; }
    public RunWork ProductionWork => ProductionPlan?.Count(Supply.Fish) > 0 ? RunWork.Fishing : RunWork.None;
    public IReadOnlyList<string> ProductionProblems { get; init; } = [];
    public RelicReason? QuestBlocker => Missing.FirstOrDefault(m =>
        m is RelicReason.StoryQuest or RelicReason.StageQuest { AcceptedAs: not null });
    public bool FromCoffer => Missing.Any(m => m is RelicReason.BaseTool { FromCoffer: true });
    public RelicReason.StoredTool? StoredTool => Missing.OfType<RelicReason.StoredTool>().FirstOrDefault();

    public IEnumerable<RelicReason> Steps(uint job, RelicRunState? run)
    {
        // The coffer is shared. While its receipt is pending even a reordered class mustn't suggest another use.
        var waiting = run?.Pending?.Decision switch
        {
            RelicDecision.OpenCoffer => run.Job == job || FromCoffer || Missing.Any(m => m is RelicReason.CofferForOtherClass),
            RelicDecision.BuyBase => run.Job == job,
            _ => false,
        };
        if (QuestBlocker == null && !waiting) return Missing;
        return Missing.Where(m => m is not (RelicReason.BaseTool or RelicReason.StageQuest { AcceptedAs: null }
            or RelicReason.CheckStorage or RelicReason.Scrips { BaseCost: > 0 })
            && !(waiting && m is RelicReason.CofferForOtherClass));
    }

    private int Level => RelicTrack.For(Next?.Stage.Series ?? RelicSeries.Splendorous).Level;

    public RelicStatus WithClass(int level, bool canSwitch) => this with
    {
        ClassProblem = level < Level ? L($"Reach level {Level} on this class first.")
            : !canSwitch ? L("Save a gearset for this class or switch to it first.") : null,
    };

    public RelicStatus WithPlan(uint job, RelicStock stock, uint coffer, RelicRunState? run = null, bool produce = false,
        int scripLimit = 0, long scripSpent = 0, RelicGilLimits gilLimit = default, long gilSpent = 0, long sealSpent = 0)
    {
        if (Next == null || QuestBlocker != null) return this;
        if (Work is { } work)
        {
            var why = work.Problem(produce, scripLimit, scripSpent, gilLimit, gilSpent, sealSpent);
            return this with
            {
                BaseProblem = why,
                // A running expert batch must still observe lower ratings before stopping for extra scrips.
                Plan = why == null || run != null && work.Batch != null
                    ? RelicPlan.From(job, Next.Stage, stock, run, produce, supplies: work) : null,
            };
        }
        var useCoffer = FromCoffer;
        if (Next.MissingTool && useCoffer && run != null && run.Coffer != coffer) return this with { Plan = null };
        if (Next.MissingTool && !useCoffer)
        {
            if (BaseOffer == null || run is { BaseAcquired: true } or { Coffer: > 0 } || stock.Count(coffer) != 0)
                return this with { Plan = null };
            if (BaseOffer.Problem(Balance, BaseOffer.Gil ? gilLimit.Current : scripLimit,
                BaseOffer.Gil ? gilSpent : scripSpent, gilLimit.Security, gilLimit.UnitCap) is { } why)
                return this with { Plan = null, BaseProblem = why };
        }
        return this with { Plan = RelicPlan.From(job, Next.Stage, stock, run, produce, useCoffer ? coffer : 0, BaseOffer) };
    }

    public RelicStatus WithProduction(Plan production, IReadOnlyList<string> problems, int current, int security, long spent = 0,
        IReadOnlyDictionary<uint, RelicOrder>? quotes = null, IReadOnlyList<RelicOrder>? approved = null)
    {
        var purchases = production.Lines.Where(line => line.Supply == Supply.Vendor && line.Remaining > 0
                && Work?.Buying(line.ItemId) != true)
            .ToDictionary(line => line.ItemId, line => new RelicOrder(line.ItemId, line.Remaining, line.VendorUnitPrice));
        // A live quote beats the catalogue estimate. Replanning changes the quantity, not the unit price.
        if (approved != null)
            foreach (var order in approved)
                if (purchases.TryGetValue(order.Item, out var need))
                    purchases[order.Item] = need with { Price = order.Price };
        if (quotes != null)
            foreach (var (id, quote) in quotes)
                purchases[id] = purchases.TryGetValue(id, out var need) ? need with { Price = quote.Price } : quote;
        var total = purchases.Values.Sum(p => p.Cost) + (Plan?.Purchase is { Gil: true } tool ? tool.Cost : 0)
            + Orders.Where(o => o.Offer.Gil).Sum(o => o.Cost);
        if (total > 0 && RelicRunState.VendorProblem(spent + total, current, security) is { } why)
            problems = [why, .. problems];
        return this with { ProductionPlan = production, ProductionProblems = problems, Purchases = purchases.Values.OrderBy(p => p.Item).ToArray() };
    }

    public bool CanStart => BaseProblem == null && Plan is { Ready: true } && ClassProblem == null && Next != null && ProductionProblems.Count == 0
        && (Work != null || Missing.All(m => m is RelicReason.StageQuest { AcceptedAs: null } or RelicReason.Component { Need.ToProduce: 0 }
            or RelicReason.CheckStorage || m is RelicReason.Component && Plan.Production.Count > 0
            || m is RelicReason.BaseTool { FromCoffer: true } && Plan.Coffer != 0
            || m is RelicReason.BaseTool { FromCoffer: false } && Plan.Purchase != null));
    public bool Complete => Next == null && Missing.Count == 0;
    public bool ReadyToHandIn => Next != null && Missing.Count == 0 && (Work == null || Plan is { Ready: true });

    internal IReadOnlyList<RelicOrder> Purchases { get; init; } = [];

    public IEnumerable<uint> VendorItems => Purchases.Select(p => p.Item);

    public bool MatchesConsent(RelicStatus consent, RelicApproval? prior = null) =>
        CanStart && consent.CanStart && Next!.Stage == consent.Next!.Stage
        && Plan!.Coffer == consent.Plan!.Coffer && Plan.UpdatesGearset == consent.Plan.UpdatesGearset
        && Orders.SequenceEqual(consent.Orders) && Plan.Purchase == consent.Plan.Purchase && CheckStorage == consent.CheckStorage
        && Diadem.SequenceEqual(consent.Diadem) && Unapproved(prior).SequenceEqual(consent.Unapproved(prior));

    private IEnumerable<RelicOrder> Unapproved(RelicApproval? prior) =>
        Purchases.Where(p => prior?.Allows(p.Item, p.Count, p.Price) != true);

    public static string PurchaseReminder => L("Approve the purchase list again to continue.");

    public string Consent(string job, Func<uint, string> itemName, bool continuing = false)
    {
        var stage = Next!.Stage;
        var previous = itemName(stage.Previous);
        var text = RelicExchange.Consent(previous, itemName(stage.Tool));
        if (Plan!.Coffer != 0)
            text = CofferNotice(itemName(Plan.Coffer), job, previous) + "\n" + text;
        foreach (var request in Diadem)
            text += "\n" + RelicSupply.Describe(request, itemName);
        foreach (var (item, count, price) in Purchases)
            text += "\n" + L($"Planned purchase of {count:N0} × {itemName(item)} for {(long)count * price:N0} gil.");
        return continuing ? PurchaseReminder + "\n" + text : text;
    }

    public static string CofferNotice(string coffer, string job, string tool) =>
        L($"Provenance will open {coffer} as {job} for {tool}.");
}

internal static class RelicProgress
{
    public const uint Introduction = 70266;

    // Only the fixed item reward of An Original Improvement may be used on the player's behalf.
    public static bool IsCofferReward(bool repeatable, int rewardType, uint item) =>
        !repeatable && rewardType == 1 && item == 38809;

    // The repeatable quests in order. Story quests gate the chain but never advance a class's tool.
    public static IReadOnlyList<uint> SplendorousQuests => RelicTrack.Splendorous.Upgrades;
    private static bool IsUpgrade(uint id) => RelicTrack.All.Any(track => track.Upgrades.Contains(id));

    internal static (HashSet<uint> Story, HashSet<uint> Upgrades) CompletedQuests(IEnumerable<uint> completed)
    {
        var story = new HashSet<uint>();
        var upgrades = new HashSet<uint>();
        foreach (var id in completed)
            (IsUpgrade(id) ? upgrades : story).Add(id);
        return (story, upgrades);
    }

    internal static bool NeedsStorage(RelicLine line, uint coffer, RelicReading reading, int scripLimit)
    {
        if (!reading.InventoryLoaded) return false;
        if (line.Track.Series is RelicSeries.Lucis or RelicSeries.Resplendent) return true;
        return reading.Held.GetValueOrDefault(line.Base.Item) == 0
            && (reading.Held.GetValueOrDefault(coffer) > 0 || scripLimit > 0 && line.Base.Cost > 0)
            && Reconcile(line, coffer, reading).Next?.Stage.Number == 1;
    }

    public static HashSet<uint> BasesToCheck(IEnumerable<RelicLine> lines, RelicRunState? run)
    {
        var items = lines.Select(line => line.Base.Item).ToHashSet();
        items.UnionWith(lines.Where(l => l.Track.Series is RelicSeries.Lucis or RelicSeries.Resplendent)
            .SelectMany(l => l.Stages).Select(s => s.Tool));
        items.Remove(0);
        if (run is { Delivered: false, Previous: > 0 } && run.StartingStage) items.Add(run.Previous);
        return items;
    }

    // Keep the journal visible even when the class or stage it belongs to isn't on the page.
    public static RelicSnapshot Snapshot(IEnumerable<RelicLine> ticked, uint coffer, RelicReading reading,
        Func<uint, RelicStatus, RelicStatus>? prepare = null, RelicRunState? run = null)
    {
        var classes = new Dictionary<uint, RelicStatus>();
        var inBags = reading.Held.GetValueOrDefault(coffer) > 0;
        var candidates = new List<uint>();
        foreach (var line in ticked.DistinctBy(line => line.ClassJob))
        {
            var status = Reconcile(line, coffer, reading, first: inBags || candidates.Count == 0, run: run?.Job == line.ClassJob ? run : null);
            if (status.Next != null && prepare != null) status = prepare(line.ClassJob, status);
            classes.Add(line.ClassJob, status);
            if (status.FromCoffer) candidates.Add(line.ClassJob);
        }
        if (inBags && candidates.Count > 0)
        {
            var fallback = candidates.FirstOrDefault(job => classes[job] is { ClassProblem: null, QuestBlocker: null }, candidates[0]);
            var owner = candidates.FirstOrDefault(job => classes[job].CanStart, fallback);
            // Continue still uses the saved class, even if it was unticked or opening was handed back to the player.
            if (run is { Delivered: false, BetweenStages: false } && run.StartingStage
                && reading.Held.GetValueOrDefault(run.Previous) == 0 && reading.Held.GetValueOrDefault(run.Tool) == 0
                && reading.StoredBases?.Contains(run.Previous) != true)
                owner = run.Job;
            foreach (var job in candidates)
            {
                if (job == owner) continue;
                var status = classes[job];
                var steps = status.Missing.Select(reason => reason is RelicReason.BaseTool tool
                    ? new RelicReason.CofferForOtherClass(tool.Item, owner) : reason).ToArray();
                classes[job] = new(status.Next, steps) { ClassProblem = status.ClassProblem };
            }
        }
        return new(classes,
            reading.Accepted.Where(pair => IsUpgrade(pair.Key)).ToDictionary()) { Reading = reading };
    }

    public static RelicStatus Reconcile(RelicLine line, uint coffer, RelicReading reading, bool first = true, RelicRunState? run = null)
    {
        // Even a visible base is inconclusive while a later tool might be in an unreadable container.
        if (!reading.InventoryLoaded) return new(null, [new RelicReason.InventoryUnknown()]);
        // The journal identifies the stage, but doesn't prove the class has ever held its starting tool.
        if (line.Track.Series is RelicSeries.Lucis or RelicSeries.Resplendent)
            return LegacyWork.Reconcile(line, reading, run);
        bool MissingGate(RelicStage stage, uint quest) => !reading.Completed.Contains(quest)
            && (quest != stage.StartGate || !reading.Accepted.ContainsKey(quest));

        var active = line.Stages.Where(s => reading.Accepted.GetValueOrDefault(s.Quest) == line.ClassJob).MaxBy(s => s.Number);
        // A spare base is purchasable again. Only use saved progress when neither an upgrade nor a job quest is visible.
        var firstStage = active?.Number ?? 1;
        if (active == null && !line.Stages.Any(s => reading.Held.GetValueOrDefault(s.Tool) > 0)
            && reading.CompletedStages?.GetValueOrDefault(line.ClassJob) is > 0 and var earned && earned <= line.Stages.Count)
            firstStage = line.Stages.FirstOrDefault(s => s.Number <= earned && s.StoryGates.Any(q => MissingGate(s, q)))
                ?.Number ?? earned + 1;
        var next = Next(line.Stages, reading.Held, reading.Collectables, firstStage, reading.Inspected);
        if (next == null) return new(null, []);

        var missing = new List<RelicReason>();
        foreach (var quest in next.Stage.StoryGates)
            if (MissingGate(next.Stage, quest))
                missing.Add(new RelicReason.StoryQuest(quest, reading.Accepted.ContainsKey(quest), quest == next.Stage.StartGate));

        // Later story gates are shared. They suggest a tool could be in storage, never that this class earned it.
        var missingAfterUnlock = next.MissingTool && (active != null || missing.Count == 0);
        var laterGate = line.Stages.Any(s => s.Number > next.Stage.Number && s.StoryGates.Any(q =>
            !next.Stage.StoryGates.Contains(q) && (reading.Completed.Contains(q) || reading.Accepted.ContainsKey(q))));

        var baseCost = 0;
        var storedBase = next.MissingTool && next.Stage.Previous == line.Base.Item && reading.StoredBases?.Contains(line.Base.Item) == true;
        if (next.MissingTool && (next.Stage.Previous != line.Base.Item || storedBase))
            missing.Add(new RelicReason.PreviousTool(next.Stage.Previous));
        else if (next.MissingTool)
        {
            var inBags = reading.Held.GetValueOrDefault(coffer) > 0;
            var free = first && (!reading.Completed.Contains(line.Track.Introduction) || inBags);
            missing.Add(new RelicReason.BaseTool(line.Base.Item, free));
            if (!free && !inBags)
            {
                baseCost = line.Base.Cost;
                var required = line.Base.RequiredQuest;
                if (required != 0 && !reading.Completed.Contains(required) && reading.CompletedUpgrades?.Contains(required) != true
                    && !next.Stage.StoryGates.Contains(required))
                    missing.Add(new RelicReason.StoryQuest(required, reading.Accepted.ContainsKey(required)));
            }
        }

        var stage = next.Stage.Quest;
        if (stage != 0)
        {
            if (!reading.Accepted.TryGetValue(stage, out var job)) missing.Add(new RelicReason.StageQuest(stage, null));
            else if (job != line.ClassJob) missing.Add(new RelicReason.StageQuest(stage, job));
        }

        foreach (var need in next.Components)
            if (need.ToHandIn > 0) missing.Add(new RelicReason.Component(need));

        var baseScrips = line.Base.Gil ? 0 : baseCost;
        var cost = baseScrips + next.MaterialScrips;
        RelicReason.Bait? gilBait = null;
        if (line.Bait is { } bait)
        {
            // One bait per top-rated catch, with both fish sharing a single quota in the last two stages.
            var extra = next.Components.Sum(AtBestRating) - reading.Held.GetValueOrDefault(bait.Item);
            if (bait.Gil && extra > 0) gilBait = new(bait.Item, extra);
            else if (extra > 0)
            {
                missing.Add(new RelicReason.Bait(bait.Item, extra));
                cost += extra * bait.Cost;
            }
        }

        if (cost > 0)
        {
            // Skysteel material offers all use crafting scrips. Only Splendorous shares the base currency.
            var currency = next.Materials.Count > 0 ? next.Materials[0].Offer.Currency : line.Base.Currency;
            if (!reading.Currencies.TryGetValue(currency, out var balance)) missing.Add(new RelicReason.CurrencyUnknown(currency));
            else if (balance < cost) missing.Add(new RelicReason.Scrips(currency, cost - balance, baseScrips));
        }
        if (storedBase || missingAfterUnlock || laterGate && missing.Count > 0) missing.Add(new RelicReason.CheckStorage(storedBase));
        foreach (var (quest, owner) in reading.Accepted)
            if (quest != stage && owner != line.ClassJob && line.Track.Upgrades.Contains(quest))
                missing.Add(new RelicReason.StageQuest(quest, owner));
        return new(next, missing)
        {
            GilBait = gilBait,
            BaseOffer = baseCost > 0 ? line.Base : null,
            CheckStorage = baseCost > 0 && reading.StorageUnknown,
            Balance = reading.Currencies.TryGetValue(line.Base.Currency, out var amount) ? amount : null,
        };
    }

    /// <summary>Use the exact tools held for one class. A replica or another class's quest completion cannot count.</summary>
    public static RelicNeeds? Next(IReadOnlyList<RelicStage> stages, IReadOnlyDictionary<uint, int> held,
        IReadOnlyList<RatedItem> collectables, int firstStage = 1, IReadOnlySet<uint>? inspected = null)
    {
        var completed = stages.Where(s => held.GetValueOrDefault(s.Tool) > 0).Select(s => s.Number).DefaultIfEmpty().Max();
        var next = stages.Where(s => s.Number > completed && s.Number >= firstStage).MinBy(s => s.Number);
        if (next == null) return null;

        var missing = next.Components.Select(c => c.Missing(held.GetValueOrDefault(c.Item), collectables,
            c.Barter == null ? 0 : held.GetValueOrDefault(c.Barter.Item))).ToArray();
        int crafts = 0, scrips = 0;
        var sky = next.Series == RelicSeries.Skysteel;
        var supplies = new List<(RelicPurchase, int)>();
        var diadem = new List<DiademRequest>();
        var approved = new Dictionary<uint, int>();
        var remaining = new Dictionary<uint, int>();
        foreach (var need in missing)
        {
            // A direct barter already deducted both finished parts and free raw materials.
            if (sky && need.ToProduce > 0 && need.Component.Barter is { Diadem: true } raw)
                diadem.Add(new(raw.Item, need.ToProduce, MainHand: next.RequiredTool));
            var recipe = sky ? need.Component.CraftingRecipe
                : need.Component.Sources is [var source] ? source.Recipe : null;
            if (recipe == null) continue;
            var count = AtBestRating(need);
            crafts += count;
            if (sky && inspected != null)
                foreach (var ingredient in recipe.Ingredients)
                    if (inspected.Contains(ingredient.ItemId))
                        approved[ingredient.ItemId] = approved.GetValueOrDefault(ingredient.ItemId) + count * ingredient.Amount;
            if (recipe.SelectMaterial is not { } material) continue;
            // Splendorous estimates each collectable independently, without a list of materials to bring.
            if (!sky)
            {
                var perCraft = recipe.Ingredients.Single(i => i.ItemId == material.Item).Amount;
                scrips += Math.Max(0, count * perCraft - held.GetValueOrDefault(material.Item)) * material.Cost;
                continue;
            }
            var required = count * recipe.Ingredients.Where(i => i.ItemId == material.Item).Sum(i => i.Amount);
            var available = remaining.GetValueOrDefault(material.Item, held.GetValueOrDefault(material.Item));
            var shortfall = Math.Max(0, required - available);
            remaining[material.Item] = Math.Max(0, available - required);
            if (shortfall > 0) supplies.Add((material, shortfall));
            scrips += shortfall * material.Cost;
        }
        foreach (var (item, count) in approved)
        {
            var shortfall = count - held.GetValueOrDefault(item);
            if (shortfall > 0) diadem.Add(new(item, shortfall, Inspected: true));
        }
        return new(next, held.GetValueOrDefault(next.Previous) <= 0, missing, crafts, scrips) { Materials = supplies, Diadem = diadem };
    }

    private static int AtBestRating(RelicShortfall need)
    {
        if (need.Component.Sources.Count == 0) return need.ToProduce;
        var best = need.Component.Sources.Max(s => s.Rating.Payout(int.MaxValue));
        return (need.ToProduce + best - 1) / best;
    }
}
