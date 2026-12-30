using System;
using System.Numerics;
using static Provenance.Core.Logic.Crafting.CraftCondition;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// Rank ways to rescue a compulsory quality target after the certain plans have failed.
/// Compare two choices in sequence. On the second move the condition and the outcome of
/// the first move are known, so a failed touch can take a different route from a hit.
/// </summary>
internal readonly struct ExpertOutlook(SimSettings s, int mask, int cost)
{
    internal SimAction? Choose(in SimState at, CraftCondition c, int left)
    {
        if (at.Quality >= s.RequiredGain || at.FinalAppraisal > 0
            || left < 2 || mask is not (1523 or 1011 or 1459)) return null;
        // Outside the last few touches use the cheaper resource rules. The horizon
        // and CP available below already exclude the last synthesis.
        var dry = mask == 1459;
        // The last three inputs use exact outcomes, so they need none of the
        // ten-stack estimate's restrictions on CP and remaining quality.
        if (left > 3 && (at.InnerQuiet != 10 || at.Cp < cost || at.Cp - cost > (dry ? 260 : 190)
            || s.RequiredGain - at.Quality > (dry ? 41 : 44) * s.BaseQuality))
            return null;
        return Pick(at, c, left - 1, true, out _);
    }

    private SimAction? Pick(in SimState at, CraftCondition c, int turns, bool first, out double loss)
    {
        loss = 0;
        if (CraftGoal.Finish(s, at, c) is { } finish) return finish;
        var canBless = RaphaelSim.TryUse(at, ByregotsBlessing, c, s, out var end) && !end.IsFinal(s);
        if (canBless && CraftGoal.Finish(s, end, CraftConditions.AfterStep(c)) != null) return ByregotsBlessing;
        loss = 1;
        SimAction? choice = null;
        ReadOnlySpan<SimAction> actions = [GreatStrides, Innovation, MasterMend, ImmaculateMend, Manipulation,
            Observe, TrainedPerfection, PreciseTouch, TricksOfTheTrade, TrainedFinesse, AdvancedTouch,
            PrudentTouch, BasicTouch, PreparatoryTouch, HastyTouch, DaringTouch, StandardTouch];
        foreach (var action in actions)
        {
            if (action == StandardTouch && at.Combo != SimCombo.BasicTouch
                || action == AdvancedTouch && at.Combo != SimCombo.StandardTouch) continue;
            double score;
            if (RaphaelSim.TryUse(at, action, c, s, out var hit))
                score = After(hit, c, turns - 1, first);
            else if (RaphaelSim.TryRisk(at, action, c, s, out hit, out var miss))
            {
                var p = RaphaelSim.SuccessRate(at, action, c) / 100d;
                score = p * After(hit, c, turns - 1, first) + (1 - p) * After(miss, c, turns - 1, first);
            }
            else continue;
            if (score >= loss) continue;
            loss = score;
            choice = action;
            if (score == 0) break;
        }
        // A Pliant Delicate or a free touch may still work after Byregot. Only
        // count them inside the exact search, since the estimate assumes ten stacks.
        // Keep the stacks when two lines have the same odds.
        if (canBless && loss > 0 && (turns == 1 || first && turns == 2))
        {
            var score = After(end, c, turns - 1, first);
            if (score < loss)
            {
                loss = score;
                return ByregotsBlessing;
            }
        }
        return choice;
    }

    private double After(in SimState st, CraftCondition previous, int turns, bool first)
    {
        if (st.IsFinal(s)) return 1;
        // Spending the last CP on quality can still leave two free syntheses.
        if (st.Quality >= s.RequiredGain && (st.Cp >= cost
            || turns > 0 && ExpertFinish.Progress(s, st, Normal, turns + 1) != null)) return 0;
        // With less than seven CP the last progress can still come from a Good
        // Intensive, a Pliant Careful or a Malleable Basic Synthesis.
        if (turns > 0 && st.Cp < cost) return 1;
        if (!first && turns > 1) return Estimate(st, previous, turns);
        // Only Delicate can earn quality on the last synthesis, and even with
        // Pliant it costs 16 CP. Avoid expanding a plainly unreachable ending.
        if (turns == 0 && st.Quality < s.RequiredGain
            && (st.Cp < 16 || st.Quality + 9 * s.BaseQuality < s.RequiredGain)) return 1;
        if (previous is GoodOmen or Robust)
            return Next(st, CraftConditions.AfterStep(previous), turns, first);

        // Use the simulator's condition probabilities. No future dice rolls are available.
        var remaining = (uint)mask;
        double total = 0;
        foreach (var weight in CraftForecastConditions.ExpertRates(mask))
        {
            var c = (CraftCondition)BitOperations.TrailingZeroCount(remaining);
            remaining &= remaining - 1;
            total += weight * Next(st, c, turns, first);
        }
        return total / 100;
    }

    private double Next(in SimState st, CraftCondition c, int turns, bool first)
    {
        if (first && turns > 0)
        {
            Pick(st, c, turns, false, out var loss);
            return loss;
        }
        // The only move left may be the synthesis itself. With one spare turn,
        // check Byregot too. An unused Trained Perfection cannot be started in time.
        if (CraftGoal.Finish(s, st, c) != null) return 0;
        if (turns == 1 && RaphaelSim.TryUse(st, ByregotsBlessing, c, s, out var end) && !end.IsFinal(s)
            && CraftGoal.Finish(s, end, CraftConditions.AfterStep(c)) != null) return 0;
        return 1;
    }

    // Estimate a shortfall in CP, then bound it so the two outcomes of a chance action
    // can be compared. This ranks actions only. The reported rate counts finished trials.
    private double Estimate(in SimState st, CraftCondition previous, int turns)
    {
        var dry = mask == 1459;
        var omen = mask == 1011;
        var protectedTouch = st.TrainedPerfectionAvailable || st.TrainedPerfectionActive;
        if (dry && st.TrainedPerfectionAvailable) turns--;
        var cp = st.Cp - cost;
        var d = Math.Min(s.MaxDurability, st.Durability + (protectedTouch ? 10 : 0));
        var buff = st.Innovation;
        var strides = st.GreatStrides;
        var stock = d + 5 * st.Manipulation;
        var available = d + 5 * Math.Min(2, st.Manipulation);
        var want = (s.RequiredGain - st.Quality) / (double)s.BaseQuality;
        var good = s.EnhancedGood ? 1.75 : 1.5;
        var byregot = 6 + (buff > 0 ? 3 : 0) + (strides > 0 ? 6 : 0);
        var reserve = 74 - (buff > 0 ? 18 : 0) - (strides > 0 ? 32 : 0);
        var ready = cp >= 24 && d > 10;
        var afterBuffs = 74 - (buff > 1 ? 18 : 0) - (strides > 1 ? 32 : 0);
        if (ready && want <= byregot || turns >= 3 && cp >= afterBuffs && available > 10 && want <= 15)
            return .001;

        // A short clock limits the useful CP. A full buffed Byregot gains 15 base quality
        // and Trained Finesse gains three under Innovation. Prices are fitted to offline
        // trials with the three condition sets. No Pliant means dearer repairs.
        cp = Math.Min(cp, 32 * turns + 12);
        var speed = 6 * Math.Max(0, 12 - turns) + 7.5 * Math.Max(0, 6 - turns)
            + 9 * Math.Max(0, want - 21 - 3 * (turns - 2)) + 6 * Math.Max(0, want - 15 - 3 * (turns - 3));
        var cpShort = Math.Max(0, reserve - cp);
        var durabilityShort = Math.Max(0, 15 - available);
        var byregotShort = Math.Max(0, 24 - cp);
        var extra = Math.Max(0, stock - 35);
        var beyondGood = Math.Max(0, want - 15 * good);
        var oneGood = ready && want <= byregot * good;

        // Without Pliant a repair always costs full price. An active Great Strides
        // is particularly valuable because we cannot buy another at half price.
        if (dry)
        {
            var shortage = 1.35 * cpShort + 4.25 * durabilityShort + byregotShort;
            var value = cp - 61 + 2.5 * (stock - 15) - .6 * extra + 3.7 * buff + 1.5 * strides
                + (strides > 0 ? 17 : 0) + (st.Expedience ? 2.7 : 0)
                + (previous == Robust ? 2 : 0) + (oneGood ? 4 : 0);
            var bill = 8 * (want - 15) + 2.4 * beyondGood + shortage + speed - value;
            return Loss(bill, 31);
        }

        // Recipes with Good Omen also get a guaranteed Good on the following turn.
        var deficit = .55 * cpShort + 1.2 * durabilityShort + byregotShort;
        var goodValue = omen ? 17 : 12;
        var remaining = cp - (omen ? 32 : 47) + 1.98 * (stock - 15) - .5 * extra
            + 2.8 * buff + 2.5 * strides + (strides > 0 ? 4 : 0) + (st.Expedience ? 1.65 : 0)
            + (previous == GoodOmen ? 22 : 0) + (oneGood ? goodValue : 0);
        var shortfall = (omen ? 6 : 6.85) * (want - 15) + (omen ? 1.8 : .7) * beyondGood
            - .5 * Math.Max(0, 15 - want) + deficit + speed - remaining;
        return Loss(shortfall, omen ? 29 : 27);
    }

    private static double Loss(double shortfall, double spread) => 1 / (1 + Math.Exp(-shortfall / spread));
}
