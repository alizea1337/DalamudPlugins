using System;
using static Provenance.Core.Logic.Crafting.CraftCondition;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// Estimate the next touch, repair or buff on a recipe with Pliant. The score is in CP.
/// A short clock makes getting quality this turn more valuable than keeping a large reserve.
/// </summary>
internal static class ExpertQuality
{
    internal static SimAction? Choose(SimSettings s, in SimState at, CraftCondition c, int left,
        int reserve, bool robust, bool centered)
    {
        var stock = at.Durability + 5 * at.Manipulation;
        // Leave five moves for the finish. Good Omen gives advance notice of a high-value touch.
        var omen = !robust && centered;
        var resources = at.Cp - reserve + (omen ? stock * 3 / 2 : (stock + 8) * 5 / 4);
        var pace = resources / (left - 5);
        if (omen) pace += 2;
        if (robust && s.RequiredGain > 0)
        {
            // After reserving a buffed Byregot (15 units), allow about eight CP per
            // base quality and ten per missing stack. Spend sooner when that leaves
            // at least one more finisher's worth of CP, sparing unnecessary Observes.
            var remaining = (s.RequiredGain - at.Quality) / s.BaseQuality;
            var margin = resources - 8 * (remaining - 15) - 10 * (10 - at.InnerQuiet);
            pace += margin > 75 ? 4 : 2;
        }
        var shortBar = s.MaxDurability < 50;
        int urgency = pace switch { <= 7 => 0, <= 9 => 1, <= 12 => 2, <= 16 => 3, <= 21 => 4, _ => 5 };
        var prices = Estimate(urgency, robust, centered, shortBar);

        SimAction? choice = null;
        double best = double.NegativeInfinity;
        var touch = at.Expedience ? DaringTouch : HastyTouch;
        if (RaphaelSim.TryRisk(at, touch, c, s, out var hit, out var miss) && !hit.IsFinal(s) && !miss.IsFinal(s))
        {
            // Compare against both outcomes. Discount a volatile gain when a certain touch
            // of similar value is available.
            var p = RaphaelSim.SuccessRate(at, touch, c) / 100d;
            var floor = prices.Value(miss, s.BaseQuality);
            var gain = prices.Value(hit, s.BaseQuality) - floor;
            best = omen
                ? floor + gain * p * (1 - gain * (1 - p) / 120)
                : floor - prices.Risk * Math.Log(1 - p + p * Math.Exp(-gain / prices.Risk));
            choice = touch;
        }
        ReadOnlySpan<SimAction> actions = [Observe, Innovation, MasterMend, ImmaculateMend, Manipulation,
            TricksOfTheTrade, PreciseTouch, TrainedFinesse, PrudentTouch, PreparatoryTouch, BasicTouch, AdvancedTouch];
        foreach (var move in actions)
        {
            if (move == AdvancedTouch && at.Combo != SimCombo.StandardTouch) continue;
            if (!RaphaelSim.TryUse(at, move, c, s, out var next) || next.IsFinal(s) || next.Cp < reserve) continue;
            var value = prices.Value(next, s.BaseQuality);
            if (value <= best) continue;
            best = value;
            choice = move;
        }
        return choice;
    }

    // Approximate marginal values fitted offline to the simulator's expert condition rates.
    // The groups differ in the availability of half-cost touches and guaranteed Good turns.
    private static Prices Estimate(int u, bool robust, bool centered, bool shortBar)
    {
        if (robust)
        {
            ReadOnlySpan<double> rates = [6.4, 8.2, 8.2, 9.2, 10.4, 12];
            return new(rates[u], 7.8 + .38 * u, 9.5 + .4 * u, 1.65 + .55 * u, .55 + .35 * u,
                u switch { 0 => 80, 1 => 30, _ => 50 }, u, true, shortBar);
        }
        if (!centered)
            return new(8 + Math.Max(0, u - 1) * .84, 8.75 + .46 * u, 10.7 + .66 * u,
                1.5 + .46 * u, 1.1 + .61 * u, 140, u, false, shortBar);
        if (shortBar)
        {
            ReadOnlySpan<double> rates = [6.4, 8.4, 8.5, 9.3, 10.15, 11.5];
            return new(rates[u], 8.3 + .7 * u, 10.4 + 1.1 * u, 1 + .5 * u, 1 + .65 * u, 60, u, false, true);
        }
        ReadOnlySpan<double> longRates = [4.9, 7.4, 7.6, 8.5, 9.6, 11];
        return new(longRates[u], 6.3 + Math.Sqrt(u) * 1.3, 7 + Math.Sqrt(u) * 1.35,
            1.55 + .45 * u, .45 + .34 * u, 60, u, false, false);
    }

    private readonly record struct Prices(double Quality, double Repair, double Durability,
        double Innovation, double Quiet, double Risk, int Urgency, bool HasRobust, bool ShortBar)
    {
        public double Value(in SimState next, int baseQuality)
        {
            // Measure stocks relative to full stacks and the 15 durability needed for
            // Byregot and one synthesis. Repair turns lose value near a full bar.
            var stacks = next.InnerQuiet - 10;
            var spare = next.Durability / 5 - 3;
            var repair = next.Manipulation;
            var buff = next.Innovation;
            var crowding = HasRobust ? .1 : ShortBar ? .25 + .05 * Urgency : .035;
            var overlap = HasRobust ? .12 : ShortBar ? .15 + .025 * Urgency : .04;
            var early = HasRobust ? .48 + .08 * Urgency : .32 + .12 * Urgency;
            var value = next.Cp + Quality * next.Quality / baseQuality
                + stacks * (Quiet - stacks * early) + buff * (Innovation + .09 * stacks);
            if (next.Expedience && spare >= 0)
                value += HasRobust ? 1.25 + .64 * buff : ShortBar ? 1.5 : 2.5;
            value += spare * (Durability - spare * crowding - repair * overlap) + repair * Repair;
            value += buff * (spare * (ShortBar ? .22 : .1) + repair * (ShortBar ? .09 : .04) - .02 * buff);
            if (ShortBar) value -= .03 * repair * repair;
            if (spare >= 0) return value;
            if (repair == 0) return value - (ShortBar ? -spare : spare == -1 ? .5 : 0);
            if (HasRobust) return value + spare * (-1 + .25 * repair + .32 * buff);
            return value - spare * (ShortBar ? 1.5 - .24 * repair : -.5 - .2 * repair - .3 * buff);
        }
    }
}
