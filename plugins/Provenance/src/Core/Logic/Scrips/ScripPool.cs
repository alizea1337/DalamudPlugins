using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Scrips;

/// <summary>A collectable that could earn a scrip, with the work its materials take (planned like an order).</summary>
/// <param name="Task">The collectable counted for the whole shortfall on its own (<see cref="ScripPlanner.Candidates"/>).</param>
/// <param name="Effort">The work for that count, in points of about five seconds (a gathered item is one).</param>
/// <param name="Timed">Its node is a timed one: it can only be gathered while its window is open.</param>
/// <param name="Zones">Where it is gathered, so kinds in one zone are planned together.</param>
/// <param name="Estimated">The effort comes from the time estimate; without one it is a rough count and the candidate ranks after the estimated ones.</param>
public sealed record ScripCandidate(ScripTask Task, double Effort, bool Timed, IReadOnlySet<uint> Zones, bool Estimated = true)
{
    /// <summary>Work per scrip it pays: the candidates cover the same shortfall, but not all to the scrip.</summary>
    public double EffortPerScrip => Effort / Math.Max(1, Task.Expected);
}

/// <summary>How a scrip round stands, from what the bags hold now.</summary>
public enum ScripRoundState
{
    /// <summary>Still short and room in the bags: gather whichever kind can be gathered now.</summary>
    Gathering,
    /// <summary>The collectables in the bags pay what was short: the round is done.</summary>
    Covered,
    /// <summary>The bags are nearly full of collectables: turn these in first, the next round earns the rest.</summary>
    BagsFull,
}

/// <summary>A round in scrips: what the collectables in the bags pay, of what was short, and how many of each kind are in.</summary>
/// <param name="PerKind">Collectables in the bags that pay, per kind of the round (in the round's order).</param>
public sealed record ScripProgress(int Earned, int Missing, IReadOnlyList<(uint ItemId, int Count)> PerKind)
{
    public float Fraction => Missing > 0 ? Math.Clamp(Earned / (float)Missing, 0f, 1f) : 1f;

    /// <summary>"1,240 of 3,722 Purple Gatherers' Scrips" and "12× Rarefied Sand · 31× Rarefied Log" (kinds with none in yet left out).</summary>
    public (string Main, string Detail) Text(string scrips, Func<uint, string> name)
        => (L($"{Math.Min(Earned, Missing):N0} of {Missing:N0} {scrips}"),
            string.Join(" · ", PerKind.Where(k => k.Count > 0).Select(k => $"{k.Count}× {name(k.ItemId)}")));

    /// <summary>A round earning two scrips at once (purple and orange, say): both read, the bar at the mean of the two.</summary>
    public static (string Main, string Detail, float Fraction) Combine(IReadOnlyList<(ScripProgress Progress, string Scrips)> rounds,
        Func<uint, string> name)
    {
        var texts = rounds.Select(r => r.Progress.Text(r.Scrips, name)).ToList();
        return (string.Join("; ", texts.Select(t => t.Main)),
            string.Join(" · ", texts.Select(t => t.Detail).Where(d => d.Length > 0)),
            rounds.Count == 0 ? 1f : rounds.Average(r => r.Progress.Fraction));
    }
}

/// <summary>
/// The collectables one scrip round earns with: several gathered kinds at once, so the run gathers whichever can be
/// gathered now instead of standing beside one closed timed node, and the round ends as soon as the ones in the bags pay
/// what was short. Collectables don't stack, so no kind is planned past what the bags hold. Pure, so it is tested
/// without the game.
/// </summary>
/// <param name="Missing">Scrips short for this round, before the collectables already in the bags.</param>
/// <param name="Kinds">
/// Each kind with its cap (<see cref="ScripTask.Count"/>, on top of <see cref="ScripTask.Held"/>): how many alone pay the
/// rest, never more than the bags hold. Kinds only in the bags have a cap of none: they are turned in, not gathered.
/// </param>
/// <param name="CutByBags">No kind alone covers the shortfall in the room the bags have: it takes several rounds.</param>
public sealed record ScripPool(uint Currency, int Missing, IReadOnlyList<ScripTask> Kinds, bool CutByBags = false)
{
    /// <summary>
    /// Every collectable of each kind in the bags when the round was worked out, whatever its collectability. Ones below
    /// the appraiser's minimum stay in the bags for good, so a kind's cap counts only what came in since.
    /// </summary>
    public IReadOnlyDictionary<uint, int> InBagsAtPlan { get; init; } = new Dictionary<uint, int>();

    /// <summary>The round with what the bags hold of each kind now, as worked out (see <see cref="InBagsAtPlan"/>).</summary>
    public ScripPool Planned(Func<uint, IReadOnlyList<int>> inBags)
        => this with { InBagsAtPlan = Kinds.Select(k => k.Option.ItemId).Distinct().ToDictionary(id => id, id => inBags(id).Count) };

    /// <summary>Most kinds a round earns with: more would spread the gatherer over too many places.</summary>
    public const int MaxKinds = 4;

    /// <summary>How much more work per scrip than the best a kind may be and still join.</summary>
    public const double SlowestAllowed = 3.0;

    /// <summary>
    /// Seconds a timed node adds to a candidate's estimate: the time estimate doesn't model waiting for a window or the
    /// walk to a node that spawns on the clock, so each timed item gets the old fixed allowance (60 s) on top.
    /// </summary>
    public const double TimedNodeWaitSeconds = 60;

    /// <summary>The estimate for a candidate with <paramref name="timedNodes"/> timed items: no estimate (zero or less) stays none.</summary>
    public static double WithTimedWait(double seconds, int timedNodes)
        => seconds > 0 ? seconds + timedNodes * TimedNodeWaitSeconds : seconds;

    /// <summary>
    /// Free slots kept above the run's "stop at free slots" setting while gathering collectables: a node is finished
    /// once opened and hands out a few more, so the round ends with this much room left.
    /// </summary>
    public const int BagMargin = 8;

    /// <summary>
    /// Fewest collectables a round plans to gather: with less room each round would be a trip to the appraiser for one or
    /// two, so the round plans none and the run asks for room instead.
    /// </summary>
    public const int MinRoom = 5;

    public bool Has(uint itemId) => Kinds.Any(k => k.Option.ItemId == itemId);

    /// <summary>How many a round may gather in this much bag room: none below <see cref="MinRoom"/>.</summary>
    public static int Room(int slotBudget) => slotBudget >= MinRoom ? slotBudget : 0;

    /// <summary>
    /// The kinds to earn <paramref name="missing"/> of a scrip with. A crafted best stays one recipe, as before. Otherwise
    /// the gathered kinds within <see cref="SlowestAllowed"/> times the best work per scrip join, at most
    /// <see cref="MaxKinds"/>; a timed best always brings the best normal node with it; on equal work a kind gathered in
    /// a zone already chosen goes first. Every candidate already in the bags at the appraiser's minimum joins as well and
    /// counts toward the round. Null when there is nothing to earn with.
    /// </summary>
    /// <param name="ranked">The usable candidates in the planner's order (<see cref="ScripPlanner.Candidates"/>).</param>
    /// <param name="inBags">The collectability of each one of an item in the bags.</param>
    /// <param name="slotBudget">How many more collectables the bags take this round.</param>
    public static ScripPool? Choose(uint currency, int missing, IReadOnlyList<ScripCandidate> ranked,
        Func<uint, IReadOnlyList<int>>? inBags, int slotBudget)
    {
        if (missing <= 0 || ranked.Count == 0) return null;
        inBags ??= _ => Array.Empty<int>();
        // Scrips per minute of making or gathering; the planner's order (fewest items) breaks ties and orders the unestimated.
        var order = ScripRanking.ByScripsPerMinute(ranked, c => c.Estimated ? c.Effort * 5 : null, c => c.Task.Expected).ToList();
        var best = order[0];
        if (best.Task.Option.Crafted)
        {
            var held = HeldValue(best.Task.Option, inBags);
            return Build(currency, missing, new[] { best.Task.Option }, Array.Empty<CollectableOption>(), inBags, slotBudget, held);
        }

        var gathered = order.Where(c => !c.Task.Option.Crafted).ToList();
        var chosen = new List<ScripCandidate> { best };
        if (best.Timed && gathered.FirstOrDefault(c => !c.Timed) is { } normal) chosen.Add(normal);
        // Effort of an estimated candidate (time) and of an unestimated one (rough count) are different units: the work
        // limit only compares like with like, so the best's own group is the one that can join by it.
        var limit = best.EffortPerScrip * SlowestAllowed;
        while (chosen.Count < MaxKinds)
        {
            var left = gathered.Where(c => !chosen.Contains(c) && c.Estimated == best.Estimated && c.EffortPerScrip <= limit).ToList();
            if (left.Count == 0) break;
            var least = left[0].EffortPerScrip;
            var zones = chosen.SelectMany(c => c.Zones).ToHashSet();
            // Equal work: a kind where the round already gathers saves a trip.
            chosen.Add(left.Where(c => c.EffortPerScrip <= least).FirstOrDefault(c => c.Zones.Overlaps(zones)) ?? left[0]);
        }
        var heldOnly = order.Where(c => !chosen.Contains(c) && HeldValue(c.Task.Option, inBags) > 0).Select(c => c.Task.Option).ToList();
        var gather = chosen.Select(c => c.Task.Option).ToList();
        var value = gather.Concat(heldOnly).Sum(o => HeldValue(o, inBags));
        return Build(currency, missing, gather, heldOnly, inBags, slotBudget, value);
    }

    private static ScripPool Build(uint currency, int missing, IReadOnlyList<CollectableOption> gather, IReadOnlyList<CollectableOption> heldOnly,
        Func<uint, IReadOnlyList<int>> inBags, int slotBudget, int heldValue)
    {
        var rest = Math.Max(0, missing - heldValue);
        var room = Room(slotBudget);
        var kinds = new List<ScripTask>();
        var cut = rest > 0;
        foreach (var o in gather)
        {
            var alone = (rest + o.LowReward - 1) / o.LowReward;
            var count = Math.Min(alone, room);
            if (count == alone) cut = false;
            kinds.Add(Kind(o, count, inBags));
        }
        kinds.AddRange(heldOnly.Select(o => Kind(o, 0, inBags)));
        return new ScripPool(currency, missing, kinds, cut).Planned(inBags);
    }

    private static ScripTask Kind(CollectableOption o, int count, Func<uint, IReadOnlyList<int>> inBags)
    {
        var paying = inBags(o.ItemId).Select(c => ScripPlanner.Reward(o, c)).Where(r => r > 0).ToList();
        return new ScripTask(o, count, paying.Sum() + count * o.LowReward, paying.Count);
    }

    private static int HeldValue(CollectableOption o, Func<uint, IReadOnlyList<int>> inBags)
        => inBags(o.ItemId).Sum(c => ScripPlanner.Reward(o, c));

    /// <summary>What every collectable of the round's kinds in the bags pays: none below the minimum, the higher steps more.</summary>
    public static int Earned(ScripPool pool, Func<uint, IReadOnlyList<int>> inBags)
        => pool.Kinds.Sum(k => HeldValue(k.Option, inBags));

    /// <summary>Covered once the bags pay what was short; bags full once a node more would leave less than the margin.</summary>
    /// <param name="minFree">The run's "stop at free slots" setting.</param>
    public static ScripRoundState State(ScripPool pool, Func<uint, IReadOnlyList<int>> inBags, int freeSlots, int minFree)
    {
        if (Earned(pool, inBags) >= pool.Missing) return ScripRoundState.Covered;
        // Only collectables of the round free slots when turned in; bags full of other things are the slot stop's business.
        if (freeSlots - minFree <= BagMargin && pool.Kinds.Any(k => inBags(k.Option.ItemId).Count > 0)) return ScripRoundState.BagsFull;
        return ScripRoundState.Gathering;
    }

    /// <summary>
    /// How many more of one kind to gather now: what pays the rest of the shortfall at its lowest reward, never past its
    /// cap (counting every one of it gathered since the round was worked out, as each takes a slot). None once the round is
    /// covered or the bags are full.
    /// </summary>
    /// <param name="unreachable">Kinds the gatherer found it can't get to: none left of them once the bags hold something to
    /// turn in, so the round ends with what the other kinds brought instead of the run stopping.</param>
    public static int Left(ScripPool pool, uint itemId, Func<uint, IReadOnlyList<int>> inBags, int freeSlots, int minFree,
        Func<uint, bool>? unreachable = null, Func<CollectableOption, bool>? allowed = null)
    {
        if (pool.Kinds.FirstOrDefault(k => k.Option.ItemId == itemId) is not { Count: > 0 } kind
            || allowed?.Invoke(kind.Option) == false) return 0;
        if (State(pool, inBags, freeSlots, minFree) != ScripRoundState.Gathering) return 0;
        var earned = Earned(pool, inBags);
        if (earned > 0 && unreachable?.Invoke(itemId) == true) return 0;
        var rest = pool.Missing - earned;
        var low = kind.Option.LowReward;
        var room = kind.Count - (inBags(itemId).Count - pool.InBagsAtPlan.GetValueOrDefault(itemId));
        return Math.Max(0, Math.Min((rest + low - 1) / low, room));
    }

    /// <summary>
    /// The round ended for want of bag room rather than with enough scrips: the bags are nearly full of collectables, or
    /// the round was planned to the bags' room and its kinds are at their caps short of the scrips (a slot freed on the
    /// way, a cordial used up, leaves the bags just above "nearly full"). Either way it earned what fitted: progress.
    /// </summary>
    public static bool EndedForRoom(ScripPool pool, Func<uint, IReadOnlyList<int>> inBags, int freeSlots, int minFree)
        => State(pool, inBags, freeSlots, minFree) switch
        {
            ScripRoundState.BagsFull => true,
            ScripRoundState.Covered => false,
            _ => pool.CutByBags,
        };

    /// <summary>The round in scrips, and the collectables that pay per kind, for the Run page and the compact card alike.</summary>
    public static ScripProgress Progress(ScripPool pool, Func<uint, IReadOnlyList<int>> inBags)
        => new(Earned(pool, inBags), pool.Missing,
            pool.Kinds.Select(k => (k.Option.ItemId, inBags(k.Option.ItemId).Count(c => ScripPlanner.Reward(k.Option, c) > 0))).ToList());
}
