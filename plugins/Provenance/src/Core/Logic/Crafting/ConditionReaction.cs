using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// The recipe's condition mask, guaranteed transitions and the probabilities used for ordinary HQ estimates.
/// See the game descriptions (Addon 14213–14219) and Artisan's <c>Simulator.GetNextCondition</c>.
/// </summary>
public static class CraftConditions
{
    public const double ExcellentChance = 0.04;
    public const int OrdinaryMask = 15;
    internal const int MiracleMask = (1 << (int)CraftCondition.Good) | (1 << (int)CraftCondition.Centered)
        | (1 << (int)CraftCondition.Sturdy) | (1 << (int)CraftCondition.Pliant) | (1 << (int)CraftCondition.Malleable) | (1 << (int)CraftCondition.Primed);

    /// <summary>A recipe includes Normal and every condition it can roll is modelled here.</summary>
    public static bool SupportedMask(int conditionMask)
        => (conditionMask & 1) != 0 && (conditionMask >> ((int)CraftCondition.Robust + 1)) == 0;

    /// <summary>The known condition of the next advancing step, or Normal for a future roll.</summary>
    public static CraftCondition AfterStep(CraftCondition condition) => condition switch
    {
        CraftCondition.Excellent => CraftCondition.Poor,
        CraftCondition.GoodOmen => CraftCondition.Good,
        CraftCondition.Robust => CraftCondition.Sturdy,
        _ => CraftCondition.Normal,
    };

    public static double GoodChance(int crafterLevel) => crafterLevel >= 63 ? 0.25 : 0.2;

    /// <summary>The next step's condition, for a roll in [0, 1).</summary>
    public static CraftCondition Next(CraftCondition current, double roll, int crafterLevel) => current switch
    {
        CraftCondition.Good or CraftCondition.Poor => CraftCondition.Normal,
        CraftCondition.Excellent => CraftCondition.Poor,
        _ => roll < GoodChance(crafterLevel) ? CraftCondition.Good
            : roll < GoodChance(crafterLevel) + ExcellentChance ? CraftCondition.Excellent
            : CraftCondition.Normal,
    };

    /// <summary>Whether a step can have condition <paramref name="next"/> after one with <paramref name="previous"/>.</summary>
    public static bool CanFollow(CraftCondition previous, CraftCondition next, bool expert = false) => previous switch
    {
        CraftCondition.Excellent or CraftCondition.GoodOmen or CraftCondition.Robust => next == AfterStep(previous),
        CraftCondition.Poor => next == CraftCondition.Normal,
        CraftCondition.Good when !expert => next == CraftCondition.Normal,
        _ => expert || next is CraftCondition.Normal or CraftCondition.Good or CraftCondition.Excellent,
    };
}

/// <summary>An edit to the rest of a rotation on a Good, Excellent or Poor step.</summary>
/// <param name="Rest">The rotation from this step on, with the edit (the craft ends where it finishes, which can be before its end).</param>
/// <param name="Edit">What changed, for the debug log.</param>
/// <param name="KeptQuality">The quality the rotation as planned reaches from here (this step's condition, then Normal steps, Poor after Excellent); -1 when it wouldn't finish.</param>
/// <param name="ChosenQuality">The same for the edited rotation.</param>
/// <param name="Added">The edit's first action isn't from the plan (Precise Touch, Tricks of the Trade or Intensive Synthesis put in).</param>
public sealed record ReactionChoice(IReadOnlyList<SimAction> Rest, string Edit, int KeptQuality, int ChosenQuality, bool Added);

/// <summary>
/// The cheap reaction to Good, Excellent and Poor steps: the planned rotation stays, and on such a step one small edit is
/// tried (Precise Touch, Tricks of the Trade or Intensive Synthesis in place of or before the planned action, or one of the
/// next eight planned actions pulled forward: on a Poor step, a planned action that adds no quality before the touch that
/// would lose half). Each is simulated under the step's condition with Normal steps after it (the step after an Excellent
/// one is always Poor); the best final quality that still finishes wins, ties keep the plan. Quality above what the
/// rotation aims for (the target of a collectable, the recipe's most) counts for nothing.
/// </summary>
public static class ConditionReaction
{
    /// <summary>How many planned actions ahead one can be pulled forward from.</summary>
    public const int PullAhead = 8;

    /// <summary>Actions that only work on a Good or Excellent step (or with Heart and Soul): tried in place of or before the planned one.</summary>
    public static readonly SimAction[] Additions = { SimAction.PreciseTouch, SimAction.TricksOfTheTrade, SimAction.IntensiveSynthesis };
    // A Cosmic step can change progress, CP, durability or buff duration. Try the known actions once each;
    // the simulator rejects unavailable actions and plays the complete remaining rotation for each legal edit.
    // Stellar Steady Hand is the mission's to lend: only Raphael's rotations spend its charges, a small edit never adds one.
    private static readonly SimAction[] ExpertAdditions = Enum.GetValues<SimAction>()
        .Where(a => RaphaelSim.UsesStep(a) && a != SimAction.StellarSteadyHand).ToArray();

    /// <summary>The steps of an ordinary craft worth an edit: Good and Excellent add quality, Poor halves it.</summary>
    public static bool IsSpecial(CraftCondition c) => c is CraftCondition.Good or CraftCondition.Excellent or CraftCondition.Poor;

    /// <summary>
    /// The quality a rotation reaches from <paramref name="st"/> (capped at what it aims for), or -1 when an action can't be
    /// used or it doesn't finish. The next step has condition <paramref name="next"/>, every one after it Normal. When the
    /// item is finished before the last action, the rest is cut (the craft ends there in the game too).
    /// </summary>
    public static int FinalQuality(SimSettings s, SimState st, IReadOnlyList<SimAction> plan, int from = 0, CraftCondition next = CraftCondition.Normal)
    {
        var c = next;
        for (var i = from; i < plan.Count && !st.IsFinal(s); i++)
        {
            if (!RaphaelSim.TryUse(st, plan[i], c, s, out st)) return -1;
            if (RaphaelSim.UsesStep(plan[i])) c = CraftConditions.AfterStep(c);
        }
        return st.Progress >= s.MaxProgress ? Math.Min(st.Quality, s.MaxQuality) : -1;
    }

    /// <summary>The quality a candidate reaches: its first action under <paramref name="c"/>, the rest after it; -2 when its first action can't be used here.</summary>
    private static int Evaluate(SimSettings s, in SimState st, IReadOnlyList<SimAction> candidate, CraftCondition c)
    {
        if (candidate.Count == 0 || !RaphaelSim.UsesStep(candidate[0]) || !RaphaelSim.TryUse(st, candidate[0], c, s, out var n)) return -2;
        return FinalQuality(s, n, candidate, 1, CraftConditions.AfterStep(c));
    }

    /// <summary>A replacement, an insertion, an action brought forward, or two planned actions exchanged.</summary>
    private readonly record struct Candidate(SimAction Addition, bool Replace, int Pulled, int SwapWith = -1)
    {
        public List<SimAction> Apply(IReadOnlyList<SimAction> rest)
        {
            var list = new List<SimAction>(rest.Count + 1);
            if (SwapWith >= 0)
            {
                list.AddRange(rest);
                (list[Pulled], list[SwapWith]) = (list[SwapWith], list[Pulled]);
                return list;
            }
            if (Pulled > 0)
            {
                list.Add(rest[Pulled]);
                for (var i = 0; i < rest.Count; i++)
                    if (i != Pulled) list.Add(rest[i]);
                return list;
            }
            list.Add(Addition);
            for (var i = Replace ? 1 : 0; i < rest.Count; i++) list.Add(rest[i]);
            return list;
        }

        public string Describe(IReadOnlyList<SimAction> rest)
            => SwapWith >= 0 ? L($"{Name(rest[SwapWith])} before {Name(rest[Pulled])}")
                : Pulled > 0 ? L($"{Name(rest[Pulled])} pulled forward from {Pulled + 1} actions ahead, before {Name(rest[0])}")
                : Replace ? L($"{Name(Addition)} in place of {Name(rest[0])}")
                : L($"{Name(Addition)} before {Name(rest[0])}");
    }

    private static IEnumerable<Candidate> Candidates(IReadOnlyList<SimAction> rest, bool expert, CraftCondition condition)
    {
        foreach (var x in expert ? ExpertAdditions : Additions)
        {
            yield return new Candidate(x, true, 0);
            yield return new Candidate(x, false, 0);
        }
        for (var j = 1; j <= Math.Min(PullAhead, rest.Count - 1); j++)
            yield return new Candidate(default, false, j);
        // Keep the useful Malleable synthesis and make room for a later touch before progress finishes the item.
        if (expert && condition == CraftCondition.Malleable)
            for (var i = 1; i < Math.Min(PullAhead, rest.Count - 1); i++)
                if (rest[i] is SimAction.BasicSynthesis or SimAction.CarefulSynthesis or SimAction.Groundwork or SimAction.PrudentSynthesis)
                    for (var j = i + 1; j <= Math.Min(i + PullAhead, rest.Count - 1); j++)
                        yield return new Candidate(default, false, i, j);
    }

    /// <summary>
    /// The best finishing edit found by the bounded search. Ordinary recipes search Good, Excellent and Poor steps;
    /// Cosmic recipes consider their current condition and the expanded action choices on each advancing step.
    /// </summary>
    public static ReactionChoice? Choose(SimSettings s, SimState st, IReadOnlyList<SimAction> rest, CraftCondition c, bool expert = false)
    {
        if (!(expert || IsSpecial(c)) || rest.Count == 0 || !RaphaelSim.UsesStep(rest[0])) return null;
        var kept = Evaluate(s, st, rest, c);
        var bestQuality = kept;
        (Candidate Edit, List<SimAction> Actions)? best = null;
        foreach (var cand in Candidates(rest, expert, c))
        {
            var actions = cand.Apply(rest);
            var q = Evaluate(s, st, actions, c);
            // Only an edit that still finishes the item.
            if (q > bestQuality && q >= 0)
            {
                best = (cand, actions);
                bestQuality = q;
            }
        }
        return best is { } b ? new ReactionChoice(b.Actions, b.Edit.Describe(rest), kept, bestQuality, b.Edit.Pulled == 0) : null;
    }

    /// <summary>"Precise Touch" for <see cref="SimAction.PreciseTouch"/>.</summary>
    public static string Name(SimAction a) => a switch
    {
        SimAction.ByregotsBlessing => "Byregot's Blessing",
        SimAction.TricksOfTheTrade => "Tricks of the Trade",
        SimAction.HeartAndSoul => "Heart and Soul",
        SimAction.WasteNot2 => "Waste Not II",
        _ => Regex.Replace(a.ToString(), "(?<=[a-z])(?=[A-Z])", " "),
    };

    /// <summary>
    /// The run log's line for a craft that reacted: "Reacted to 2 Good steps and 1 Excellent step: quality 16,820 instead of
    /// the planned 14,286." With steps Raphael re-planned (<paramref name="replanned"/> of them): "Reacted to 3 Good steps
    /// (2 re-planned): …". Null when it didn't react.
    /// </summary>
    public static string? Summary(int good, int excellent, int finalQuality, int plannedQuality, int replanned = 0, int other = 0, int poor = 0)
    {
        var total = good + excellent + poor + other;
        if (total == 0) return null;
        var parts = new List<string>();
        if (good > 0) parts.Add(good == 1 ? L("1 Good step") : L($"{good} Good steps"));
        if (excellent > 0) parts.Add(excellent == 1 ? L("1 Excellent step") : L($"{excellent} Excellent steps"));
        if (poor > 0) parts.Add(poor == 1 ? L("1 Poor step") : L($"{poor} Poor steps"));
        if (other > 0)
            parts.Add(parts.Count == 0
                ? (other == 1 ? L("1 step") : L($"{other} steps"))
                : (other == 1 ? L("1 other step") : L($"{other} other steps")));
        var line = L($"Reacted to {string.Join(L(" and "), parts)}");
        if (replanned > 0) line += total == 1 ? L(" (re-planned)") : L($" ({replanned} re-planned)");
        if (finalQuality < 0) return line + ".";
        return plannedQuality >= 0
            ? L($"{line}: quality {finalQuality:N0} instead of the planned {plannedQuality:N0}.")
            : L($"{line}: quality {finalQuality:N0}.");
    }
}

/// <summary>What a quick Monte Carlo of many crafts gives for one rotation.</summary>
/// <param name="HqPercent">The average chance in percent that a craft comes out HQ.</param>
/// <param name="MeanQuality">The average final quality.</param>
public sealed record HqEstimate(double HqPercent, double MeanQuality, int Crafts, bool Reacting);

/// <summary>
/// A realistic HQ chance for a rotation: many crafts with random conditions (<see cref="CraftConditions"/>), playing the
/// rotation as planned or with the <see cref="ConditionReaction"/> edits.
/// </summary>
public static class HqChance
{
    public const int DefaultCrafts = 2000;

    /// <summary>
    /// "about 59% of crafts come out HQ", for an average HQ chance in percent. <paramref name="floor"/>: the estimate is the
    /// cheap reaction's while the crafter re-plans in full (<see cref="Replanning"/>), which does better: "at least about
    /// 59% of crafts come out HQ".
    /// </summary>
    public static string Describe(double hqPercent, bool floor = false)
    {
        var n = (int)Math.Round(hqPercent, MidpointRounding.AwayFromZero);
        return n >= 100 ? L("nearly every craft comes out HQ")
            : n < 1 ? L("hardly any craft comes out HQ")
            : floor ? L($"at least about {n}% of crafts come out HQ")
            : L($"about {n}% of crafts come out HQ");
    }

    /// <param name="initialQuality">The quality the HQ ingredients start the craft with.</param>
    /// <param name="recipeMaxQuality">The recipe's most quality (the HQ table's 100 %).</param>
    public static HqEstimate Estimate(SimSettings s, int initialQuality, int recipeMaxQuality, IReadOnlyList<SimAction> plan, bool react,
        int crafts = DefaultCrafts, int seed = 12345)
    {
        var rng = new Random(seed);
        double hq = 0, quality = 0;
        for (var i = 0; i < crafts; i++)
        {
            var st = react ? PlayReacting(s, plan, rng) : PlayFixed(s, plan, rng);
            var final = Math.Min(recipeMaxQuality, initialQuality + Math.Min(st.Quality, s.MaxQuality));
            hq += RaphaelSim.HqPercent(final, recipeMaxQuality);
            quality += final;
        }
        return new HqEstimate(crafts == 0 ? 0 : hq / crafts, crafts == 0 ? 0 : quality / crafts, crafts, react);
    }

    /// <summary>The rotation as planned under random conditions (an action that can't be used is skipped).</summary>
    public static SimState PlayFixed(SimSettings s, IReadOnlyList<SimAction> plan, Random rng)
        => PlayFixed(s, plan, c => CraftConditions.Next(c, rng.NextDouble(), s.JobLevel));

    /// <summary>The rotation as planned; <paramref name="next"/> gives the condition after each step.</summary>
    public static SimState PlayFixed(SimSettings s, IReadOnlyList<SimAction> plan, Func<CraftCondition, CraftCondition> next)
    {
        var st = SimState.Start(s);
        var c = CraftCondition.Normal;
        foreach (var a in plan)
        {
            if (!RaphaelSim.TryUse(st, a, c, s, out var n)) continue;
            st = n;
            if (RaphaelSim.UsesStep(a)) c = next(c);
        }
        return st;
    }

    /// <summary>The rotation with the reactions to Good, Excellent and Poor steps under random conditions.</summary>
    public static SimState PlayReacting(SimSettings s, IReadOnlyList<SimAction> plan, Random rng)
        => PlayReacting(s, plan, c => CraftConditions.Next(c, rng.NextDouble(), s.JobLevel), out _);

    /// <summary>The rotation with the reactions; <paramref name="next"/> gives the condition after each step.</summary>
    public static SimState PlayReacting(SimSettings s, IReadOnlyList<SimAction> plan, Func<CraftCondition, CraftCondition> next, out int edits)
    {
        var st = SimState.Start(s);
        var c = CraftCondition.Normal;
        IReadOnlyList<SimAction> rest = plan;
        var at = 0;
        edits = 0;
        while (at < rest.Count && !st.IsFinal(s))
        {
            if (ConditionReaction.IsSpecial(c) && ConditionReaction.Choose(s, st, Tail(rest, at), c) is { } choice)
            {
                rest = choice.Rest;
                at = 0;
                edits++;
            }
            var a = rest[at++];
            if (!RaphaelSim.TryUse(st, a, c, s, out var n)) continue;
            st = n;
            if (RaphaelSim.UsesStep(a)) c = next(c);
        }
        return st;
    }

    private static IReadOnlyList<SimAction> Tail(IReadOnlyList<SimAction> list, int from)
        => from == 0 ? list : list.Skip(from).ToList();
}
