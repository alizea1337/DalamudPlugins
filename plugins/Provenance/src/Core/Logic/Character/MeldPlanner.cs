using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Provenance.Core.Logic.Character;

/// <summary>Craftsmanship, Control and CP, or Gathering, Perception and GP.</summary>
public readonly record struct MeldStats(int Primary, int Secondary, int Points)
{
    public int this[int index] => index switch { 0 => Primary, 1 => Secondary, _ => Points };
    public MeldStats With(int index, int value) => index switch
    {
        0 => this with { Primary = value }, 1 => this with { Secondary = value }, _ => this with { Points = value },
    };
    public static MeldStats operator +(MeldStats a, MeldStats b) => new(a.Primary + b.Primary, a.Secondary + b.Secondary, a.Points + b.Points);
    public static MeldStats operator -(MeldStats a, MeldStats b) => new(a.Primary - b.Primary, a.Secondary - b.Secondary, a.Points - b.Points);
    public MeldStats Min(MeldStats b) => new(Math.Min(Primary, b.Primary), Math.Min(Secondary, b.Secondary), Math.Min(Points, b.Points));
    public int Score(MeldStats weights) => Primary * weights.Primary + Secondary * weights.Secondary + Points * weights.Points;
    public MeldStats Add(MeldMateria? materia, MeldStats room) => materia == null ? this :
        With(materia.Stat, Math.Min(room[materia.Stat], this[materia.Stat] + materia.Value));
}

/// <param name="ReturnRate">Percent chance the materia comes back when it is removed from gear (by grade).</param>
public sealed record MeldMateria(uint ItemId, int Stat, int Value, int RequiredLevel, byte[] HqChances, byte[] NqChances, int ReturnRate = 100)
{
    public int Chance(MeldPiece piece, int slot)
    {
        if (RequiredLevel > piece.ItemLevel || slot >= piece.Slots) return 0;
        if (slot < piece.Guaranteed) return 100;
        var rates = piece.Hq ? HqChances : NqChances;
        var depth = slot - piece.Guaranteed;
        return depth < rates.Length ? rates[depth] : 0;
    }
}

/// <summary>One physical item at character check. Room is the stat cap left after the item's own NQ or HQ stats.</summary>
public sealed record MeldPiece(int Slot, uint ItemId, int Location, bool Hq, int ItemLevel, int Guaranteed, bool Advanced, MeldStats Room, uint[] Current, int Copies = 1)
{
    public int Slots => Guaranteed > 0 && Advanced ? 5 : Math.Clamp(Guaranteed, 0, 5);
    public bool MayBeSameCopy(MeldPiece other) => Location == other.Location ||
        (ItemId == other.ItemId && Hq == other.Hq && Current.AsSpan().SequenceEqual(other.Current));
}

/// <param name="Cost">
/// The materia the change can be expected to use up, rounded: the failed tries of its new advanced melds (100/p - 1 each)
/// and the removed materia that doesn't come back.
/// </param>
public sealed record ItemMeldPlan(MeldPiece Piece, uint[] Melds, MeldStats Gain, int Kept, int Cost = 0)
{
    public int Removed => Piece.Current.Length - Kept;
    public int Added => Melds.Length - Kept;

    public MeldStats GainOn(MeldPiece other, IReadOnlyList<MeldMateria> choices)
    {
        MeldStats Contribution(uint[] ids) => ids.Aggregate(default(MeldStats),
            (stats, id) => stats.Add(choices.FirstOrDefault(m => m.ItemId == id), other.Room));
        return Contribution(Melds) - Contribution(other.Current);
    }
}

public sealed record MeldGoal(uint ItemId, int Level, int Stars, MeldStats Required);
public sealed record MeldPlan(MeldStats After, ItemMeldPlan[] Items, MeldStats Targets, MeldGoal? Goal, bool Complete)
{
    /// <summary>Effect of the whole plan on another job. With identical rings it could wear either physical copy.</summary>
    public (MeldStats Low, MeldStats High) SharedChange(IReadOnlyList<MeldPiece> gear, IReadOnlyList<MeldMateria> choices)
    {
        var seen = new HashSet<int>();
        var low = default(MeldStats);
        var high = default(MeldStats);
        foreach (var piece in gear)
        {
            if (seen.Contains(piece.Location)) continue;
            var worn = gear.Where(piece.MayBeSameCopy).ToArray();
            foreach (var copy in worn) seen.Add(copy.Location);
            var changes = Items.Where(p => piece.MayBeSameCopy(p.Piece) && (p.Added != 0 || p.Removed != 0))
                .Select(p => p.GainOn(piece, choices)).ToArray();
            if (changes.Length == 0) continue;
            var unchanged = Math.Clamp(Math.Max(piece.Copies, worn.Length) - changes.Length, 0, worn.Length);
            for (var stat = 0; stat < 3; stat++)
            {
                var values = changes.Select(g => g[stat]).Concat(Enumerable.Repeat(0, unchanged)).Order().ToArray();
                low = low.With(stat, low[stat] + values.Take(worn.Length).Sum());
                high = high.With(stat, high[stat] + values.TakeLast(worn.Length).Sum());
            }
        }
        return (low, high);
    }
}

/// <summary>Ranks complete legal arrangements of materia. Equal stats favour keeping the existing melds in place.</summary>
public static class MeldPlanner
{
    public const long DefaultSearchBudget = 1_000_000;
    /// <summary>
    /// What a point of weighted stats is worth in materia the plan expects to use up: four. A change must gain more than
    /// a quarter point per expected materia, so a few points never pay for landing advanced melds again, while a real
    /// improvement (a junk or capped meld replaced) does.
    /// </summary>
    public const int PointInMateria = 4;
    // General-purpose priorities. Players can set specific totals when a recipe, fish or node needs them.
    public static MeldStats Weights(uint job) => ClassJobs.IsCrafter(job) ? new(1, 2, 4) : job == 18 ? new(2, 1, 5) : new(1, 1, 4);

    public static MeldPlan Build(uint job, MeldStats before, IReadOnlyList<MeldPiece> pieces, IReadOnlyList<MeldMateria> materia,
        MeldStats targets, CancellationToken cancellation = default, IReadOnlyList<MeldGoal>? goals = null, long searchBudget = DefaultSearchBudget)
    {
        var weights = Weights(job);
        var known = materia.ToDictionary(m => m.ItemId);
        var options = pieces.Select(piece =>
        {
            cancellation.ThrowIfCancellationRequested();
            return Arrangements(piece, materia, known).OrderByDescending(p => Value(p.Gain, p.Cost, weights))
                .ThenBy(p => p.Removed).ThenBy(p => p.Added).ToArray();
        }).ToArray();
        MeldStats Total(ItemMeldPlan[] items) => items.Aggregate(before, (total, item) => total + item.Gain);
        var ordinary = options.Select(o => o[0]).ToArray();
        var examples = new List<ItemMeldPlan[]> { ordinary };
        MeldGoal? goal = null;
        var checkedGoals = true;
        if (goals is { Count: > 0 })
        {
            examples.Add(options.Select(o => o.First(p => p.Removed == 0 && p.Added == 0)).ToArray());
            var ceiling = before;
            for (var stat = 0; stat < 3; stat++)
            {
                var extreme = options.Select(o => o.MaxBy(p => p.Gain[stat])!).ToArray();
                ceiling = ceiling.With(stat, Total(extreme)[stat]);
                examples.Add(extreme);
            }
            var totals = examples.Select(Total).ToArray();
            var remaining = searchBudget;
            var candidates = goals.Where(g => Meets(ceiling, g.Required)).OrderByDescending(g => g.Level)
                .ThenByDescending(g => g.Stars).ThenByDescending(g => g.Required.Primary + g.Required.Secondary)
                .ThenBy(g => g.ItemId).DistinctBy(g => g.Required);
            foreach (var candidate in candidates)
            {
                if (totals.Any(t => Meets(t, candidate.Required))) { goal = candidate; break; }
                if (remaining <= 0) { checkedGoals = false; continue; }
                // Two individually attainable stats may compete for the same slots. Try combinations
                // until one actual set meets both, before using the candidate as a reference.
                var witness = Choose(options, examples, before, weights, default, candidate.Required, true, remaining, cancellation);
                remaining -= witness.Visited;
                if (Meets(witness.After, candidate.Required))
                {
                    goal = candidate;
                    examples.Add(witness.Items);
                    break;
                }
                if (!witness.Complete) checkedGoals = false;
            }
        }
        var effective = targets;
        if (goal != null)
            for (var stat = 0; stat < 3; stat++)
                if (effective[stat] == 0) effective = effective.With(stat, goal.Required[stat]);
        var choice = Choose(options, examples, before, weights, targets, effective, false, searchBudget, cancellation);
        return new(choice.After, choice.Items, effective, goal, checkedGoals && choice.Complete);
    }

    private static bool Meets(MeldStats total, MeldStats targets) => total.Min(targets) == targets;

    /// <summary>Weighted stats less the materia expected to be used up, in quarter points.</summary>
    private static int Value(MeldStats stats, int cost, MeldStats weights) => stats.Score(weights) * PointInMateria - cost;

    private sealed record Selection(MeldStats After, ItemMeldPlan[] Items, bool Complete, long Visited);

    private static Selection Choose(ItemMeldPlan[][] options, List<ItemMeldPlan[]> examples, MeldStats before, MeldStats weights,
        MeldStats personal, MeldStats targets, bool firstFeasible, long budget, CancellationToken cancellation)
    {
        MeldStats Total(ItemMeldPlan[] items) => items.Aggregate(before, (total, item) => total + item.Gain);
        var best = (ItemMeldPlan[])examples[0].Clone();
        var after = Total(best);
        if (Meets(after, targets)) return new(after, best, true, 0);

        // Explicit player targets outrank automatic requirements. After both, more useful stats win, less the materia
        // the changes can be expected to use up (failed advanced melds, removed materia that breaks). Retrieval and new
        // melds only decide ties.
        (int, int, int, int, int) Rank(MeldStats total, int cost, int removed, int added) =>
            ((total.Min(personal) - personal).Score(weights), (total.Min(targets) - targets).Score(weights),
                Value(total, cost, weights), -removed, -added);
        (int, int, int, int, int) RankOf(ItemMeldPlan[] items, MeldStats total) =>
            Rank(total, items.Sum(i => i.Cost), items.Sum(i => i.Removed), items.Sum(i => i.Added));
        var bestRank = RankOf(best, after);
        foreach (var example in examples.Skip(1))
        {
            var total = Total(example);
            var rank = RankOf(example, total);
            if (rank.CompareTo(bestRank) <= 0) continue;
            (best, after, bestRank) = ((ItemMeldPlan[])example.Clone(), total, rank);
        }
        // Start with a wearable plan even when the search needs more than one comparison.
        for (var i = 0; i < options.Length; i++)
        {
            var other = after - best[i].Gain;
            var pick = options[i].MaxBy(p => Rank(other + p.Gain, p.Cost + best.Where((_, j) => j != i).Sum(b => b.Cost), p.Removed, p.Added))!;
            best[i] = pick;
            after = other + pick.Gain;
        }
        bestRank = RankOf(best, after);
        if (firstFeasible && Meets(after, targets)) return new(after, best, true, 0);

        // For each subset of the three stats, how much could all remaining pieces add
        // if they pursued that subset alone? This bounds even competing, unattainable targets.
        var masks = Enumerable.Range(0, 8).Select(m => new MeldStats(
            (m & 1) != 0 ? weights.Primary : 0, (m & 2) != 0 ? weights.Secondary : 0,
            (m & 4) != 0 ? weights.Points : 0)).ToArray();
        var upper = new int[options.Length + 1, 8];
        var upperValue = new int[options.Length + 1];
        var lower = new MeldStats[options.Length + 1];
        for (var i = options.Length - 1; i >= 0; i--)
        {
            upperValue[i] = upperValue[i + 1] + options[i].Max(p => Value(p.Gain, p.Cost, weights));
            for (var mask = 1; mask < masks.Length; mask++)
                upper[i, mask] = upper[i + 1, mask] + options[i].Max(p => p.Gain.Score(masks[mask]));
            lower[i] = lower[i + 1] + new MeldStats(options[i].Min(p => p.Gain.Primary),
                options[i].Min(p => p.Gain.Secondary), options[i].Min(p => p.Gain.Points));
        }
        var path = new ItemMeldPlan[options.Length];
        var seen = new Dictionary<(int, MeldStats), (int, int, int)>();
        long visited = 0;
        Search(0, before, 0, 0, 0);
        return new(after, best, visited <= budget, visited);

        void Search(int index, MeldStats total, int cost, int removed, int added)
        {
            cancellation.ThrowIfCancellationRequested();
            if (++visited > budget) return;
            var personalBound = 0;
            var targetBound = 0;
            for (var mask = 1; mask < masks.Length; mask++)
            {
                personalBound = Math.Min(personalBound, (total - personal).Score(masks[mask]) + upper[index, mask]);
                targetBound = Math.Min(targetBound, (total - targets).Score(masks[mask]) + upper[index, mask]);
            }
            var value = Value(total, cost, weights);
            if ((personalBound, targetBound, value + upperValue[index], -removed, -added).CompareTo(bestRank) <= 0) return;
            if (index == options.Length)
            {
                bestRank = Rank(total, cost, removed, added);
                after = total;
                Array.Copy(path, best, path.Length);
                return;
            }
            // Above this value even the largest future loss leaves the target met.
            var key = (index, total.Min(targets - lower[index]));
            var merit = (value, -removed, -added);
            if (seen.TryGetValue(key, out var previous) && merit.CompareTo(previous) <= 0) return;
            // Bounding the cache only affects repeated work, never the winning plan.
            if (seen.Count == 100_000) seen.Clear();
            seen[key] = merit;
            foreach (var item in options[index])
            {
                path[index] = item;
                Search(index + 1, total + item.Gain, cost + item.Cost, removed + item.Removed, added + item.Added);
                if (visited > budget || firstFeasible && Meets(after, targets)) break;
            }
        }
    }

    private static List<ItemMeldPlan> Arrangements(MeldPiece piece, IReadOnlyList<MeldMateria> materia, Dictionary<uint, MeldMateria> known)
    {
        MeldStats Add(MeldStats stats, uint id) => stats.Add(known.GetValueOrDefault(id), piece.Room);
        var original = piece.Current.Aggregate(default(MeldStats), Add);
        var best = new Dictionary<MeldStats, ItemMeldPlan>();
        var slots = new uint[piece.Slots];
        var legal = Enumerable.Range(0, slots.Length)
            .Select(i => materia.Where(m => m.Chance(piece, i) > 0).OrderBy(m => m.Value).ToArray()).ToArray();
        Search(0, default, 0);
        return best.Values.ToList();

        // Failed tries of the new advanced melds, and removed materia that doesn't come back.
        int Cost(int slot, int kept)
        {
            var expected = 0.0;
            for (var i = kept; i < piece.Current.Length; i++)
                expected += (100 - (known.GetValueOrDefault(piece.Current[i])?.ReturnRate ?? 100)) / 100.0;
            for (var i = kept; i < slot; i++)
                if (i >= piece.Guaranteed && known.GetValueOrDefault(slots[i])?.Chance(piece, i) is > 0 and < 100 and var chance)
                    expected += 100.0 / chance - 1;
            return (int)Math.Round(expected);
        }

        void Search(int slot, MeldStats stats, int kept)
        {
            var gain = stats - original;
            var cost = Cost(slot, kept);
            if (!best.TryGetValue(gain, out var prior) || cost < prior.Cost ||
                (cost == prior.Cost && (kept > prior.Kept || (kept == prior.Kept && slot < prior.Melds.Length))))
                best[gain] = new(piece, slots[..slot], gain, kept, cost);
            if (slot == slots.Length) return;

            var existing = slot < piece.Current.Length ? piece.Current[slot] : 0;
            void Try(uint id)
            {
                slots[slot] = id;
                Search(slot + 1, Add(stats, id), kept == slot && existing == id ? kept + 1 : kept);
            }
            // Retrieval starts at the last meld. Keeping a prefix can save several later melds.
            if (existing != 0 && kept == slot) Try(existing);
            for (var stat = 0; stat < 3; stat++)
            {
                var room = piece.Room[stat] - stats[stat];
                if (room <= 0) continue;
                MeldMateria? pick = null;
                foreach (var m in legal[slot])
                {
                    if (m.Stat != stat) continue;
                    if (pick == null || m.Value > pick.Value) pick = m;
                    if (m.Value >= room) break;
                }
                if (pick != null && (kept != slot || pick.ItemId != existing)) Try(pick.ItemId);
            }
        }
    }
}
