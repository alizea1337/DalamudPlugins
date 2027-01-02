using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>What one crafting-log entry would take, from planning its one synthesis with what's in the bags now.</summary>
/// <param name="Blocked">Why it can't be made at all (a material no one sells, a locked recipe); null when it can.</param>
/// <param name="Obtain">Materials the run still gathers, fishes, buys, exchanges or reduces for it (timed ones included).</param>
/// <param name="TimedObtain">The part of <paramref name="Obtain"/> that comes from timed nodes.</param>
/// <param name="NewStackItems">Materials and outputs not in the bags yet (crystals left out): each takes a new bag slot.</param>
/// <param name="Gil">What its vendor purchases cost.</param>
internal sealed record LogBatchFacts(string? Blocked, IReadOnlySet<uint> Obtain, IReadOnlySet<uint> TimedObtain,
    IReadOnlySet<uint> NewStackItems, long Gil)
{
    /// <summary>Actual gathering point IDs for materials planned for gathering, including alternative points.</summary>
    public IReadOnlyList<(uint Item, uint Point)> Nodes { get; init; } = [];

    /// <summary>The run buys something for it with scrips, and may have to earn them first.</summary>
    public bool Scrips { get; init; }

    /// <summary>Some of its materials are with a retainer: a visit to a bell comes first.</summary>
    public bool FromRetainers { get; init; }

    /// <summary>Bag slots guaranteed to be released by this direct synthesis, net of its result.</summary>
    public int SpaceGain { get; init; }

    public static LogBatchFacts BlockedBy(string reason) => new(reason, new HashSet<uint>(), new HashSet<uint>(), new HashSet<uint>(), 0);

    /// <summary>Everything it needs is in the bags: it can be crafted straight away.</summary>
    public bool ReadyNow => Blocked == null && Obtain.Count == 0 && !FromRetainers;

    public bool MakesRoom(LogBatchLimits limits) => SpaceGain > 0 && ReadyNow && TimedObtain.Count == 0 && !Scrips && Gil == 0
        && limits.Tight && limits.LimitReason(NewStackItems.Count, Gil) == null;
}

internal sealed record LogBatchCandidate(LogEntry Entry, LogBatchFacts Facts);

/// <param name="FreeSlots">Free bag slots now.</param>
/// <param name="Reserve">Slots the run keeps free (Security's minimum).</param>
/// <param name="GilLeft">Gil the run may still spend; null without a limit.</param>
internal sealed record LogBatchLimits(int FreeSlots, int Reserve, long? GilLeft)
{
    /// <summary>New stacks a batch may bring: the reserve stays free, and one more slot for a craft's output.</summary>
    public int FreeStacks => FreeSlots - Reserve - 1;
    public bool Tight => FreeSlots > Reserve && (FreeSlots < LogSession.SellBelowFreeSlots || InventorySpace.NearLimit(FreeSlots, Reserve));
    public string? LimitReason(int stacks, long gil)
    {
        if (stacks > FreeStacks) return L("Planning fewer recipes together to keep enough bag space free.");
        if (gil > GilLeft) return L("Planning fewer recipes together to stay within the gil limit.");
        return null;
    }
}

/// <param name="Entries">The batch, in the order chosen (empty when nothing can go now).</param>
/// <param name="Blocked">Candidates that can't be made, with why.</param>
/// <param name="RestOnly">The entries need a parked item as well: the batch gets the rest of what they take meanwhile.</param>
internal sealed record LogBatchChoice(IReadOnlyList<LogEntry> Entries, IReadOnlyList<(LogEntry Entry, string Reason)> Blocked,
    string? LimitReason = null, bool RestOnly = false);

/// <summary>
/// Chooses which missing crafting-log entries one run works on together, so one visit to a node gathers for all of them.
/// Pure: the facts come from the plans, the ranking from the survey.
/// </summary>
internal static class LogBatch
{
    /// <summary>The most entries one run plans together (a bigger plan only grows the risk of one failure costing them all).</summary>
    public const int MaxEntries = 10;

    /// <remarks>
    /// Entries that need scrips never share a batch with others: earning them can take hours, and what goes wrong there is no reason to
    /// leave out the rest. They have their turn when no other candidate is left.
    /// </remarks>
    /// <param name="ranked">Candidates, best first.</param>
    /// <param name="due">Entries waiting for a timed node that is about to open: when any is a candidate, the batch is that
    /// group, the candidates its trip brings everything for and the entries ready to craft, nothing else.</param>
    /// <param name="dueItems">The items the due group waits for.</param>
    /// <param name="parkedItems">Items on nodes that other entries wait for and that aren't due yet: candidates that need
    /// one join that group later instead.</param>
    /// <param name="restFor">
    /// Those of <paramref name="parkedItems"/> whose node opens in time to go back for: when no candidate can go, the ones held back for
    /// these alone go for the rest of what they need. The group that goes back takes along only what needs nothing from elsewhere.
    /// </param>
    /// <param name="restLimits">
    /// The limits of a batch that only gets the rest: what it brings stays in the bags until the node opens, so its first entry has to fit too.
    /// </param>
    /// <param name="zones">The zones an entry's materials come from; entries in the same zones go together first.</param>
    public static LogBatchChoice Choose(IReadOnlyList<LogBatchCandidate> ranked, LogBatchLimits limits,
        IReadOnlySet<LogEntry>? due = null, IReadOnlySet<uint>? dueItems = null, IReadOnlySet<uint>? parkedItems = null,
        Func<LogEntry, IReadOnlyCollection<uint>>? zones = null, IReadOnlySet<uint>? restFor = null, LogBatchLimits? restLimits = null)
    {
        var blocked = ranked.Where(c => c.Facts.Blocked != null).Select(c => (c.Entry, c.Facts.Blocked!)).ToList();
        // A due entry is never held back for another group's node: its own group's turn is now.
        var open = ranked.Where(c => c.Facts.Blocked == null
            && (due?.Contains(c.Entry) == true || !(parkedItems != null && c.Facts.Obtain.Overlaps(parkedItems)))).ToList();
        var restOnly = open.Count == 0 && restFor != null;
        if (restOnly) limits = restLimits ?? limits;
        if (restOnly)
            open = ranked.Where(c => c.Facts.Blocked == null && (c.Facts.FromRetainers || !c.Facts.Obtain.IsSubsetOf(restFor!))
                && c.Facts.Obtain.All(i => restFor!.Contains(i) || parkedItems?.Contains(i) != true)).ToList();

        var batch = new List<LogBatchCandidate>();
        string? limitReason = null;
        var items = new HashSet<uint>();
        var stacks = new HashSet<uint>();
        long gil = 0;
        var obtained = new HashSet<uint>();
        var timed = new HashSet<uint>();
        var batchNodes = new HashSet<uint>();
        var batchZones = new HashSet<uint>();
        var zoneOf = open.ToDictionary(c => c.Entry, c => zones?.Invoke(c.Entry) ?? []);

        if (due != null && open.Any(c => due.Contains(c.Entry)))
        {
            var waitedFor = dueItems ?? new HashSet<uint>();
            var dueNodes = open.Where(c => due.Contains(c.Entry)).SelectMany(c => c.Facts.Nodes)
                .Where(n => waitedFor.Contains(n.Item)).Select(n => n.Point).ToHashSet();
            foreach (var c in open.Where(c => due.Contains(c.Entry))) TryAdd(c);
            // Nothing that has to be fetched elsewhere as well, be it at a bell: the window might be missed for it.
            var fetched = waitedFor.Union(batch.SelectMany(c => c.Facts.Obtain)).ToHashSet();
            var atBell = batch.Any(c => c.Facts.FromRetainers);
            open.RemoveAll(c => c.Facts.FromRetainers && !atBell);
            var along = open.Where(c => !due.Contains(c.Entry) && !c.Facts.ReadyNow && c.Facts.Obtain.All(i =>
                fetched.Contains(i) || c.Facts.Nodes.Any(n => n.Item == i && dueNodes.Contains(n.Point)))).ToList();
            foreach (var c in along.OrderByDescending(c => c.Facts.Obtain.Overlaps(waitedFor))) TryAdd(c);
            foreach (var c in open.Where(c => c.Facts.ReadyNow)) TryAdd(c);
            return Result();
        }

        if (open.Count == 0) return new LogBatchChoice([], blocked);
        var first = open.FirstOrDefault(c => !c.Facts.Scrips) ?? open[0];
        TryAdd(first);
        var rest = open.Where(c => c != first).Select((c, rank) => (Candidate: c, Rank: rank)).ToList();
        while (rest.Count > 0 && batch.Count < MaxEntries)
        {
            var best = rest
                .OrderByDescending(r => r.Candidate.Facts.TimedObtain.Overlaps(timed))
                .ThenByDescending(r => r.Candidate.Facts.Obtain.Count(obtained.Contains))
                .ThenByDescending(r => r.Candidate.Facts.Nodes.Any(n => batchNodes.Contains(n.Point)))
                .ThenByDescending(r => zoneOf[r.Candidate.Entry].Count(batchZones.Contains))
                .ThenBy(r => r.Rank)
                .First();
            rest.Remove(best);
            TryAdd(best.Candidate);
        }
        return Result();

        LogBatchChoice Result() => new(batch.Select(c => c.Entry).ToList(), blocked, batch.Count < MaxEntries ? limitReason : null, restOnly);

        void TryAdd(LogBatchCandidate c)
        {
            if (batch.Count >= MaxEntries || items.Contains(c.Entry.ItemId)) return;
            if (batch.Count > 0 && c.Facts.Scrips != batch[0].Facts.Scrips) return;
            if (batch.Count > 0 || restOnly)
            {
                // One entry alone always goes (as before batching); a bigger batch must fit the bags and the gil.
                if (limits.LimitReason(stacks.Union(c.Facts.NewStackItems).Count(), gil + c.Facts.Gil) is { } why)
                {
                    limitReason ??= why;
                    return;
                }
            }
            batch.Add(c);
            items.Add(c.Entry.ItemId);
            stacks.UnionWith(c.Facts.NewStackItems);
            gil += c.Facts.Gil;
            obtained.UnionWith(c.Facts.Obtain);
            timed.UnionWith(c.Facts.TimedObtain);
            foreach (var node in c.Facts.Nodes) batchNodes.Add(node.Point);
            batchZones.UnionWith(zoneOf[c.Entry]);
        }
    }
}
