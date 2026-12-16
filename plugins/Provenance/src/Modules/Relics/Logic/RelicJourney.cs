using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Text;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

/// <summary>Survives stage changes. The active stage alone owns its decisions, gearsets and reservations.</summary>
public sealed class RelicJourney
{
    public List<uint> Jobs { get; set; } = [];
    public List<RelicApproval> Approved { get; set; } = [];
    public Dictionary<uint, List<int>> Done { get; set; } = new();
    public Dictionary<uint, string> Reasons { get; set; } = new();
    public Dictionary<uint, string> Notes { get; set; } = new();

    internal uint NextJob => Jobs.FirstOrDefault(job => !Reasons.ContainsKey(job));
    internal int Count => Done.Values.Sum(stages => stages.Count);
    internal bool AtLimit(int limit) => Count >= Math.Max(1, limit);
    internal static bool CanSkipClass(int limit) => limit > 1;
    internal bool Covers(RelicApproval requested) => Approved.Any(a => a.Covers(requested));

    internal void Record(uint job, RelicStage stage, Dictionary<uint, int> earned)
    {
        earned[job] = Math.Max(earned.GetValueOrDefault(job), stage.Number);
        if (!Done.TryGetValue(job, out var stages)) Done[job] = stages = [];
        if (!stages.Contains(stage.Number)) stages.Add(stage.Number);
    }

    internal void FinishClass(string reason) => Reasons[NextJob] = reason;

    internal uint SelectNext(RelicSnapshot snapshot, int limit, Func<RelicStatus, string> explain,
        Func<RelicStatus, string?>? blocker = null)
    {
        // The player can lower the cap while a stopped class is saved between stages.
        if (!CanSkipClass(limit) && Reasons.Count != 0) return 0;
        while (NextJob is > 0 and var job)
        {
            var status = snapshot.Classes[job];
            if (status.Complete || status.QuestBlocker != null) FinishClass(explain(status));
            else if (AtLimit(limit)) FinishClass(L($"Reached the limit of {limit} stages per run."));
            else if (!status.CanStart) FinishClass(explain(status));
            else if (blocker?.Invoke(status) is { } why) FinishClass(why);
            else return job;
            if (!CanSkipClass(limit)) break;
        }
        return 0;
    }

    internal RelicRunState BeginStage(RelicStatus status, RelicStock stock, RelicRunState? prior = null)
    {
        var stage = status.Next!.Stage;
        var state = new RelicRunState
        {
            Series = stage.Series, Job = NextJob, Previous = stage.Previous, Tool = stage.Tool, Quest = stage.Quest,
            StageNumber = stage.Number,
            GearsetConsent = status.Plan!.UpdatesGearset, Coffer = status.Plan.Coffer,
            BaseConsent = status.Plan.Purchase, BaseAcquired = !status.Next.MissingTool,
            ApprovedVendorItems = status.VendorItems.ToHashSet(), Journey = this,
            GilSpent = prior?.GilSpent ?? 0, ScripSpent = prior?.ScripSpent ?? 0,
        };
        state.CaptureGearsets(stock);
        return state;
    }

    internal string Summary(Func<uint, string> jobName)
    {
        var lines = new List<string>();
        foreach (var job in Jobs)
        {
            var stages = Done.TryGetValue(job, out var numbers) ? string.Join(", ", numbers) : "–";
            lines.Add((L($"{jobName(job)} · Stages completed this run: {stages}.") + " "
                + Reasons.GetValueOrDefault(job) + " " + Notes.GetValueOrDefault(job)).TrimEnd());
        }
        return string.Join("\n", lines);
    }
}

public sealed record RelicOrder(uint Item, int Count, uint Price)
{
    internal long Cost => (long)Count * Price;

    internal QuestionShape? Confirmation(IReadOnlyList<QuestionShape> known, Func<uint, uint, uint, string> render)
    {
        if (Item == 0 || Count <= 0 || Cost is <= 0 or > uint.MaxValue) return null;
        var text = render(Item, (uint)Count, (uint)Cost);
        return QuestionShape.AnyFits(text, known) ? QuestionShape.Exact(text) : null;
    }
}

public sealed record RelicApproval(uint Job, int Number, uint Quest, uint Previous, uint Tool, uint Coffer, bool Gearset)
{
    public RelicPurchase? Purchase { get; init; }
    public bool StorageConfirmed { get; init; }
    public List<RelicOrder> Purchases { get; init; } = [];

    internal static RelicApproval From(uint job, RelicStatus status)
    {
        var stage = status.Next!.Stage;
        return new(job, stage.Number, stage.Quest, stage.Previous, stage.Tool, status.Plan!.Coffer, status.Plan.UpdatesGearset)
        {
            Purchase = status.Plan.Purchase,
            Purchases = status.Purchases.ToList(),
        };
    }

    // Counts describe the forecast. Further passes share the run's live spending limit.
    internal bool Allows(uint item, int count, uint price) => count > 0 && price > 0
        && Purchases.Any(p => p.Item == item && p.Price == price);

    internal bool Covers(RelicApproval other) => Job == other.Job && Number == other.Number && Quest == other.Quest
        && Previous == other.Previous && Tool == other.Tool && (Gearset || !other.Gearset)
        && (other.Coffer == 0 || Coffer == other.Coffer) && (other.Purchase == null || Purchase == other.Purchase)
        && other.Purchases.All(p => Allows(p.Item, p.Count, p.Price));
}

/// <summary>Forecast only. No projected slot, quest or balance can authorise a press.</summary>
internal sealed record RelicRoute(List<uint> Jobs, List<RelicApproval> Stages, bool CheckStorage = false)
{
    internal RelicJourney Start(bool storageConfirmed = false) => new()
    {
        Jobs = Jobs,
        Approved = Stages.Select(s => s with
        {
            StorageConfirmed = s.Purchase != null && CheckStorage && storageConfirmed,
            Purchases = [.. s.Purchases],
        }).ToList(),
    };

    internal bool Matches(RelicRoute shown) => CheckStorage == shown.CheckStorage && Jobs.SequenceEqual(shown.Jobs) && Stages.Count == shown.Stages.Count
        && Stages.Zip(shown.Stages).All(pair => pair.First.Covers(pair.Second) && pair.Second.Covers(pair.First));

    internal string Consent(Func<uint, string> jobName, Func<uint, string> itemName, string vendor, Func<uint, string> currency)
    {
        var lines = new List<string>
        {
            L("Provenance will work through these stages class after class. You can’t undo the exchanges."),
            L("Equipping a gearset may apply its linked glamour plate."),
        };
        foreach (var group in Stages.GroupBy(s => s.Job))
        {
            var job = jobName(group.Key);
            lines.Add("");
            lines.Add(job);
            foreach (var step in group)
            {
                var previous = itemName(step.Previous);
                if (step.Coffer != 0) lines.Add(RelicStatus.CofferNotice(itemName(step.Coffer), job, previous));
                if (step.Purchase is { } offer)
                    lines.Add(L($"Buy 1 × {previous} from {vendor} for {offer.Cost:N0} {currency(offer.Currency)}."));
                lines.Add(L($"Stage {step.Number} · Give up {previous} and your components for {itemName(step.Tool)}."));
                foreach (var p in step.Purchases)
                    lines.Add(L($"Planned purchase of {p.Count:N0} × {itemName(p.Item)} for {p.Cost:N0} gil."));
            }
            if (group.Any(s => s.Gearset)) lines.Add(RelicExchange.GearsetNotice(job));
        }
        var gil = Stages.Sum(s => s.Purchases.Sum(p => p.Cost) + (s.Purchase is { Gil: true } tool ? tool.Cost : 0));
        var scrips = Stages.Sum(s => s.Purchase is { Gil: false } tool ? (long)tool.Cost : 0);
        lines.Add("");
        lines.Add(L($"Planned purchases total {gil:N0} gil and {scrips:N0} Purple Scrips."));
        return string.Join("\n", lines);
    }

    internal static RelicRoute Plan(IReadOnlyList<RelicLine> lines, uint coffer, RelicReading reading,
        RelicStock stock, int limit, bool produce,
        Func<uint, RelicStatus, long, IReadOnlyDictionary<uint, int>, RelicStatus> prepare, long gil, int scripLimit = 0, RelicGilLimits gilLimit = default)
    {
        var route = new RelicRoute(lines.Select(l => l.ClassJob).Distinct().ToList(), []);
        var used = new Dictionary<uint, int>();
        var held = reading.Held.ToDictionary();
        var accepted = reading.Accepted.ToDictionary();
        var balances = reading.Currencies.ToDictionary();
        long scrips = 0;
        reading = reading with { Held = held, Accepted = accepted, Currencies = balances };
        foreach (var line in lines)
        {
            var job = line.ClassJob;
            while (route.Stages.Count < Math.Max(1, limit))
            {
                var status = RelicProgress.Reconcile(line, coffer, reading);
                if (status.Next == null || status.QuestBlocker != null) break;
                status = prepare(job, status.WithPlan(job, stock, coffer, produce: produce,
                    scripLimit: scripLimit, scripSpent: scrips, gilLimit: gilLimit, gilSpent: gil), gil, used);
                if (!status.CanStart) break;
                var step = RelicApproval.From(job, status);
                route.Stages.Add(step);
                if (step.Purchase is { } purchase)
                {
                    if (purchase.Gil) gil += purchase.Cost;
                    else scrips += purchase.Cost;
                    balances[purchase.Currency] -= purchase.Cost;
                }
                if (status.ProductionPlan is { } plan)
                {
                    gil += plan.VendorGil;
                    foreach (var item in plan.Lines.Where(i => !i.IsTarget))
                        used[item.ItemId] = used.GetValueOrDefault(item.ItemId) + item.FromStock;
                }
                // The next preview may use the reward and the updated sets, never the surrendered tool as its spare.
                accepted.Remove(step.Quest);
                held.Remove(step.Previous);
                held.Remove(step.Coffer);
                held[step.Tool] = 1;
                stock = stock with
                {
                    Slots = [.. stock.Slots.Where(s => s.Item != step.Previous && s.Item != step.Coffer),
                        new(step.Tool, 1, RelicPlace.Chest, -1, -1, Job: job)],
                    Gearsets = stock.Gearsets.Select(s => s.Job == job && s.Tool == step.Previous
                        ? s with { Tool = step.Tool } : s).ToArray(),
                };
            }
        }
        return route with { CheckStorage = reading.StorageUnknown && route.Stages.Any(s => s.Purchase != null) };
    }
}
