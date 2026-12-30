using System;
using static Provenance.Core.Logic.Crafting.CraftCondition;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Core.Logic.Crafting;

/// <summary>On a long expert craft with Robust, build both bars while saving the final synthesis.</summary>
internal static class ExpertOpening
{
    // One score in CP for both bars. A cheap touch now can leave a Rapid for Veneration
    // or Malleable. Trained Perfection stays available for the quality finisher.
    internal static SimAction? Choose(SimSettings s, in SimState at, CraftCondition c, int left, int waits)
    {
        // A short clock needs progress first. Estimate one move per three progress units
        // and four moves per five quality units, including repairs and missed actions.
        var progress = (s.MaxProgress - at.Progress) / s.BaseProgress;
        var quality = (s.MaxQuality - at.Quality) / s.BaseQuality;
        if (left < quality * 4 / 5 + progress / 3 || left < 25 || at.Cp < 130
            || !at.TrainedPerfectionAvailable || waits >= 6) return null;
        SimAction? choice = null;
        double best = double.NegativeInfinity;
        ReadOnlySpan<SimAction> actions = [RapidSynthesis, CarefulSynthesis, BasicSynthesis, PrudentSynthesis,
            DelicateSynthesis, IntensiveSynthesis, Groundwork, TricksOfTheTrade, Observe, Veneration,
            Manipulation, MasterMend, ImmaculateMend, PreciseTouch, HastyTouch, DaringTouch];
        foreach (var move in actions)
        {
            if (move == Veneration && at.Veneration > 0 || move == Manipulation && at.Manipulation > 0) continue;
            double score;
            if (move is RapidSynthesis or HastyTouch or DaringTouch)
            {
                if (!RaphaelSim.TryRisk(at, move, c, s, out var hit, out var miss) || miss.IsFinal(s)) continue;
                var p = RaphaelSim.SuccessRate(at, move, c) / 100d;
                var floor = Value(miss);
                score = floor - 50 * Math.Log(1 - p + p * Math.Exp((floor - Value(hit)) / 50));
                if (hit.Progress >= s.MaxProgress) score--; // One CP for Final Appraisal.
            }
            else
            {
                if (!RaphaelSim.TryUse(at, move, c, s, out var hit) || hit.Durability <= 0) continue;
                score = Value(hit);
                if (hit.Progress >= s.MaxProgress) score--;
            }
            if (score <= best) continue;
            best = score;
            choice = move;
        }
        if (choice is { } action && !ExpertStrategy.Safe(s, at, action, c))
            return at.FinalAppraisal == 0 ? FinalAppraisal : null;
        return choice;

        double Value(in SimState next)
        {
            // Approximate marginal values fitted to simulated progress and repair decisions.
            // Repairs crowd one another near a full bar. Robust guarantees Sturdy on the next step.
            var d = next.Durability;
            var m = next.Manipulation;
            var v = next.Veneration;
            var stacks = 10 - next.InnerQuiet;
            var excess = Math.Max(0, d + 5 * m - 45);
            var stock = d * (2 - .003 * d - .06 * m) + m * (10 - .125 * m)
                - .4 * Math.Max(0, 15 - d) + .005 * excess * excess - .13 * Math.Max(0, d + 2 * m - 60);
            if (c == Robust) stock += .02 * d + .08 * m + (v > 0 ? 1 : 0) - (d < 10 ? 7.5 : 0);
            var need = s.MaxProgress - next.Progress;
            var cost = need <= s.BaseProgress * 12 / 10 ? 0
                : need <= s.BaseProgress * 18 / 10 ? 7 : ProgressCost((double)need / s.BaseProgress, v);
            return next.Cp + stock - cost + 7.25 * next.Quality / s.BaseQuality
                - .48 * stacks * (stacks + 1) + (next.Expedience ? 1 : 0);
        }
    }

    // Remaining progress in base units. Breaks line up with one or two synthesis actions
    // plus the 1.2 units from Basic or 1.8 from Careful, avoiding a final paid repair.
    private static double ProgressCost(double need, int v)
    {
        var buff = 2.3 * v;
        var imminent = Math.Min(v, 1) * 2 + Math.Min(v, 3) * 2 + v * .85;
        return need switch
        {
            <= 2.4 => 11,
            <= 3 => v > 0 ? 11 : 16,
            <= 4.05 => v > 0 ? 17 : 21,
            <= 6.2 => 22.5,
            <= 6.8 => 29 - .3 * buff,
            <= 7.5 => 32 - .5 * buff,
            <= 8.7 => 38 - imminent,
            <= 9.3 => 42 - .88 * imminent,
            <= 11.2 => 44 - .6 * buff,
            <= 13.7 => 4 * need + 3 - .77 * buff,
            _ => 3.85 * need + 5.25 - buff,
        };
    }
}
