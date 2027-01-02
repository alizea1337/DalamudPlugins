using System;
using static Provenance.Core.Logic.Crafting.CraftCondition;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Core.Logic.Crafting;

/// <summary>Budget for discounted repairs, use promising conditions for progress, then build quality.</summary>
internal static class ExpertPliant
{
    internal static SimAction? Choose(SimSettings s, in SimState at, CraftCondition c, int mask,
        int step, int left, int waits)
    {
        if (at.InnerQuiet < 2 || at.GreatStrides > 0 || at.WasteNot > 0 || at.TrainedPerfectionActive
            || s.SteadyHandCharges > 0 || at.SteadyHand > 0 || left <= 4) return null;
        var robust = (mask & (1 << (int)Robust)) != 0;
        var centered = (mask & (1 << (int)Centered)) != 0;
        var gap = s.MaxProgress - at.Progress;
        var canTouch = at.Durability > (c is Robust or Sturdy ? 5 : 10);
        var shortBar = s.MaxDurability < 50;
        var primed = shortBar && c == Primed && at.Manipulation == 0;
        if (gap > s.BaseProgress * 18 / 10)
        {
            if (s.RequiredGain == 0 || !centered || left <= 10 || at.Cp < 120) return null;
            if (robust && (s.MaxDurability < 55 || !canTouch && !at.TrainedPerfectionAvailable)) return null;
            if (robust && ExpertOpening.Choose(s, at, c, left, waits) is { } opening) return opening;
            var move = Advance(s, at, c, gap, left, waits, robust, canTouch);
            // Even a certain synthesis may finish early, including after a delayed Rapid hit.
            return at.FinalAppraisal == 0 && !ExpertStrategy.Safe(s, at, move, c)
                ? FinalAppraisal : move;
        }

        if (c == GoodOmen)
        {
            // Cover the guaranteed Good touch, leaving Great Strides to the ordinary
            // finish logic if Innovation is already active for the next turn.
            if (centered && at.Cp >= 95 && at.Innovation < 2
                && at.Durability + (at.Manipulation > 0 ? 5 : 0) > 10) return Innovation;
            return null;
        }
        if (centered && primed && at.Durability <= 25 && at.Cp >= 155 && (at.Innovation == 0 || !canTouch))
            return Manipulation;
        var reserve = (robust || !centered ? 58 : 56) + (gap > s.BaseProgress * 12 / 10 ? 7 : 0);
        if (at.Cp < reserve || left <= 8) return null;
        // For optional quality, aim for a move per base quality. The real deadline
        // still governs what the caller may send and the progress it must preserve.
        if (s.RequiredGain == 0) left = Math.Min(left, Math.Max(9, s.MaxQuality / s.BaseQuality - step));
        var touch = ExpertQuality.Choose(s, at, c, left, reserve, robust, centered);
        return touch == Observe && at.Manipulation == 0 && waits >= (robust ? 4 : 8) ? null : touch;
    }

    private static SimAction Advance(SimSettings s, in SimState at, CraftCondition c, int gap,
        int left, int waits, bool robust, bool canTouch)
    {
        var d = at.Durability;
        var m = at.Manipulation;
        var unit = s.BaseProgress;
        var unbuffed = at.Veneration == 0;
        // A buffed Rapid gains 7.5 units, against 5 unbuffed. Leave at most 1.8
        // for Careful Synthesis and save the buff if it would not buy a step.
        var one = gap > unit * 68 / 10 && gap <= unit * 93 / 10;
        var far = gap > unit * 118 / 10;
        var shortBar = s.MaxDurability < 50;
        // On a short bar, another missed Rapid can also cost a repair turn. With over
        // 14 CP per input still available, save time by buying certain progress.
        if (shortBar && at.Cp > 14 * left)
        {
            if (c == Good && canTouch) return IntensiveSynthesis;
            if (canTouch && RaphaelSim.TryUse(at, BasicSynthesis, c, s, out var basic)
                && s.MaxProgress - basic.Progress <= unit * 18 / 10) return BasicSynthesis;
            if (d > 5 && RaphaelSim.TryUse(at, PrudentSynthesis, c, s, out var prudent)
                && s.MaxProgress - prudent.Progress <= unit * 18 / 10) return PrudentSynthesis;
        }
        if (c is Good or Excellent)
        {
            // Larger bars have time to build stacks. Allow one turn per three base
            // progress still needed before pricing a Good turn as 20 extra CP.
            var hurry = !shortBar && at.Cp > 14 * (left - gap / (3 * unit));
            var nearCap = at.Cp + (robust ? 6 : 18) > s.MaxCp;
            return canTouch && (hurry || nearCap) ? PreciseTouch : TricksOfTheTrade;
        }
        if (c == Pliant)
        {
            if (s.MaxDurability - d >= 45) return ImmaculateMend;
            if (m == 0 && (!robust || d > 10)) return Manipulation;
            if (d <= (robust ? 25 : shortBar ? 10 : 20)) return MasterMend;
            if (unbuffed && (robust ? one || far : gap > 6 * unit)) return Veneration;
            if (robust) return RapidSynthesis;
        }

        var qualityTurns = (s.MaxQuality - at.Quality) / s.BaseQuality * 4 / 5;
        if (robust)
        {
            if (!canTouch)
            {
                if (m == 0 && (waits >= 4 || left < qualityTurns - 2 || d <= 5 && (c == Robust || !unbuffed)))
                    return ImmaculateMend;
                return Observe;
            }
            if (c is Centered or Sturdy or Robust or Malleable) return RapidSynthesis;
            if (unbuffed && (one || far && (c == Primed || left < qualityTurns))) return Veneration;
            if (waits < 4 && left > qualityTurns && d + 3 * m < (unbuffed ? 50 : 22)) return Observe;
            return RapidSynthesis;
        }

        // On a short bar a Primed Manipulation gives up to 50 durability across ten turns.
        if (shortBar && c == Primed && m == 0 && d <= 30) return Manipulation;
        var time = left >= qualityTurns + gap / unit / 3 + 10 && waits < 8;
        if (!canTouch)
        {
            if (m > 0 || c == GoodOmen || time) return Observe;
            return shortBar ? Manipulation : ImmaculateMend;
        }
        var limit = unbuffed ? (shortBar ? 45 : 50) : (shortBar ? 25 : 15);
        var wait = time && (shortBar || m == 0) && d + 3 * m <= limit;
        if (wait && unbuffed && c is Normal or GoodOmen && gap > 10 * unit) return Observe;
        if (unbuffed && (one || far) && c is not (Centered or Sturdy or Malleable)) return Veneration;
        if (wait && c is Normal or GoodOmen or Primed) return Observe;
        return RapidSynthesis;
    }
}
