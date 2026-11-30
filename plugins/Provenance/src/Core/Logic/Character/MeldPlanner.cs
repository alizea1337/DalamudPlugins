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

public sealed record MeldMateria(uint ItemId, int Stat, int Value, int RequiredLevel, byte[] HqChances, byte[] NqChances)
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
public sealed record MeldPiece(int Slot, uint ItemId, int Location, bool Hq, int ItemLevel, int Guaranteed, bool Advanced, MeldStats Room, uint[] Current)
{
    public int Slots => Guaranteed > 0 && Advanced ? 5 : Math.Clamp(Guaranteed, 0, 5);
    public bool MayBeSameCopy(MeldPiece other) => Location == other.Location ||
        (ItemId == other.ItemId && Hq == other.Hq && Current.AsSpan().SequenceEqual(other.Current));
}

public sealed record ItemMeldPlan(MeldPiece Piece, uint[] Melds, MeldStats Gain, int Kept)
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
public sealed record MeldPlan(MeldStats After, ItemMeldPlan[] Items, MeldStats Targets, MeldGoal? Goal, bool Complete);

/// <summary>Ranks complete legal arrangements of materia. Equal stats favour keeping the existing melds in place.</summary>
public static class MeldPlanner
{
    public const long DefaultSearchBudget = 1_000_000;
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
            return Arrangements(piece, materia, known).OrderByDescending(p => p.Gain.Score(weights))
                .ThenBy(p => p.Removed).ThenBy(p => p.Added).ToArray();
        }).ToArray();
        MeldStats Total(ItemMeldPlan[] items) => items.Aggregate(before, (total, item) => total + item.Gain);
        var best = options.Select(o => o[0]).ToArray();
        var after = Total(best);
        var examples = new List<ItemMeldPlan[]>();
        MeldGoal? goal = null;
        if (goals is { Count: > 0 })
        {
            // Use a real, wearable set as evidence for an automatic content target. Three more
            // sets show what favouring each stat could open beyond the general-purpose plan.
            examples.Add(options.Select(o => o.First(p => p.Removed == 0 && p.Added == 0)).ToArray());
            for (var stat = 0; stat < 3; stat++)
                examples.Add(options.Select(o => o.MaxBy(p => p.Gain[stat])!).ToArray());
            var totals = examples.Select(Total).Append(after).ToArray();
            goal = goals.Where(g => totals.Any(t => t.Min(g.Required) == g.Required))
                .OrderByDescending(g => g.Level).ThenByDescending(g => g.Stars)
                .ThenByDescending(g => g.Required.Primary + g.Required.Secondary).ThenBy(g => g.ItemId).FirstOrDefault();
            if (goal != null)
                for (var stat = 0; stat < 3; stat++)
                    if (targets[stat] == 0) targets = targets.With(stat, goal.Required[stat]);
        }
        if (after.Min(targets) == targets) return new(after, best, targets, goal, true);

        // Costs only decide ties. A target outranks the general-purpose score; once a
        // target is met, adding more of that stat earns only its usual value.
        (int, int, int, int) Rank(MeldStats total, int removed, int added) =>
            ((total.Min(targets) - targets).Score(weights), total.Score(weights), -removed, -added);
        var bestRank = Rank(after, best.Sum(i => i.Removed), best.Sum(i => i.Added));
        foreach (var example in examples)
        {
            var total = Total(example);
            var rank = Rank(total, example.Sum(i => i.Removed), example.Sum(i => i.Added));
            if (rank.CompareTo(bestRank) <= 0) continue;
            (best, after, bestRank) = (example, total, rank);
        }
        // Start with a complete plan, including when a player stops a long comparison.
        for (var i = 0; i < options.Length; i++)
        {
            var other = after - best[i].Gain;
            var pick = options[i].MaxBy(p => Rank(other + p.Gain, p.Removed, p.Added))!;
            best[i] = pick;
            after = other + pick.Gain;
        }
        bestRank = Rank(after, best.Sum(i => i.Removed), best.Sum(i => i.Added));

        // For each subset of the three stats, how much could all remaining pieces add
        // if they pursued that subset alone? This bounds even competing, unattainable targets.
        var masks = Enumerable.Range(0, 8).Select(m => new MeldStats(
            (m & 1) != 0 ? weights.Primary : 0, (m & 2) != 0 ? weights.Secondary : 0,
            (m & 4) != 0 ? weights.Points : 0)).ToArray();
        var upper = new int[pieces.Count + 1, 8];
        var lower = new MeldStats[pieces.Count + 1];
        for (var i = pieces.Count - 1; i >= 0; i--)
        {
            for (var mask = 1; mask < masks.Length; mask++)
                upper[i, mask] = upper[i + 1, mask] + options[i].Max(p => p.Gain.Score(masks[mask]));
            lower[i] = lower[i + 1] + new MeldStats(options[i].Min(p => p.Gain.Primary),
                options[i].Min(p => p.Gain.Secondary), options[i].Min(p => p.Gain.Points));
        }
        var path = new ItemMeldPlan[pieces.Count];
        var seen = new Dictionary<(int, MeldStats), (int, int, int)>();
        long visited = 0;
        Search(0, before, 0, 0);
        return new(after, best, targets, goal, visited <= searchBudget);

        void Search(int index, MeldStats total, int removed, int added)
        {
            cancellation.ThrowIfCancellationRequested();
            if (++visited > searchBudget) return;
            var shortfall = 0;
            for (var mask = 1; mask < masks.Length; mask++)
                shortfall = Math.Min(shortfall, (total - targets).Score(masks[mask]) + upper[index, mask]);
            var score = total.Score(weights);
            if ((shortfall, score + upper[index, 7], -removed, -added).CompareTo(bestRank) <= 0) return;
            if (index == options.Length)
            {
                bestRank = Rank(total, removed, added);
                after = total;
                Array.Copy(path, best, path.Length);
                return;
            }
            // Above this value even the largest future loss leaves the target met.
            var key = (index, total.Min(targets - lower[index]));
            var merit = (score, -removed, -added);
            if (seen.TryGetValue(key, out var previous) && merit.CompareTo(previous) <= 0) return;
            // Bounding the cache only affects repeated work, never the winning plan.
            if (seen.Count == 100_000) seen.Clear();
            seen[key] = merit;
            foreach (var item in options[index])
            {
                path[index] = item;
                Search(index + 1, total + item.Gain, removed + item.Removed, added + item.Added);
                if (visited > searchBudget) break;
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

        void Search(int slot, MeldStats stats, int kept)
        {
            var gain = stats - original;
            if (!best.TryGetValue(gain, out var prior) || kept > prior.Kept || (kept == prior.Kept && slot < prior.Melds.Length))
                best[gain] = new(piece, slots[..slot], gain, kept);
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
