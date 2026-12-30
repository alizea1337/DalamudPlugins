using System;
using static Provenance.Core.Logic.Crafting.CraftCondition;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Core.Logic.Crafting;

/// <summary>When there are no Pliant turns, spend durability on favourable rolls and bank CP for the finish.</summary>
internal static class ExpertWithoutPliant
{
    internal static SimAction? Choose(SimSettings s, in SimState at, CraftCondition c,
        int left, int waits, bool near, int finishCost)
    {
        if (c == Pliant || left < 8 || at.InnerQuiet < 2 || at.SteadyHandCharges > 0 || at.SteadyHand > 0
            || at.TrainedPerfectionActive || at.WasteNot > 0 || at.GreatStrides > 0) return null;
        // Allow two progress units or one and a half quality units per turn, then four for the finish.
        var pace = (s.MaxProgress - at.Progress) / (2 * s.BaseProgress)
            + Math.Max(0, (s.MaxQuality - at.Quality) / s.BaseQuality - 15) * 2 / 3 + 4;
        // At 45 or more, an almost empty bar can recover more than 30 durability
        // from Immaculate Mend. A short bar needs to start Manipulation earlier.
        var large = s.MaxDurability >= 45;
        var hurry = !large && left < pace + 2;
        var canWait = left >= pace + (large ? 10 : 0);
        if (!near)
        {
            if (at.Cp < 170) return null;
            var move = Advance(s, at, c, large, hurry, hurry ? waits < 2 : canWait && left > 40 && waits < 3);
            // Cover a successful Rapid before risking it, even when the quality target is optional.
            if (at.FinalAppraisal == 0 && (RaphaelSim.TryUse(at, move, c, s, out var hit)
                || RaphaelSim.TryRisk(at, move, c, s, out hit, out _)) && hit.Progress >= s.MaxProgress)
                return FinalAppraisal;
            return move;
        }
        // Keep enough for Innovation, Great Strides, Byregot and one synthesis.
        var reserve = 74 + finishCost;
        if (at.Cp < reserve) return null;
        if (hurry && at.Durability <= 15)
        {
            // Use the free durability now, while there is still CP for Preparatory Touch.
            if (at.TrainedPerfectionAvailable && at.Cp >= reserve + 40 && at.Manipulation <= 1 && c != Good)
                return TrainedPerfection;
            if (c == Centered && at.Durability > 10 && at.Innovation > 0 && at.InnerQuiet <= 8 && at.Cp >= reserve + 25)
                return PrudentTouch;
        }
        var touch = Improve(s, at, c, large, hurry, canWait && left > 18 && waits < (large ? 3 : 1));
        return at.Cp >= reserve + RaphaelSim.CpCost(at, touch, c) && ExpertStrategy.Safe(s, at, touch, c)
            ? touch : null;
    }

    private static SimAction Advance(SimSettings s, in SimState at, CraftCondition c, bool large, bool hurry, bool canWait)
    {
        var d = at.Durability;
        var sturdy = c is Sturdy or Robust;
        var spare = d > (sturdy ? 5 : 10);
        var buff = at.Veneration > 0;
        var gap = s.MaxProgress - at.Progress;
        var unit = s.BaseProgress;
        if (c == Good)
        {
            if (spare && at.Cp + 6 > s.MaxCp) return PreciseTouch;
            if (s.RequiredGain > 0 && hurry && spare && !buff && at.InnerQuiet < 7) return PreciseTouch;
            if (!large && spare && buff && gap > 6 * unit && (hurry || gap <= unit * 78 / 10)) return IntensiveSynthesis;
            return TricksOfTheTrade;
        }
        // Trim the last bit cheaply when it would leave one Careful Synthesis.
        if (gap <= 6 * unit)
        {
            if (spare && RaphaelSim.TryUse(at, BasicSynthesis, c, s, out var basic)
                && s.MaxProgress - basic.Progress <= unit * 18 / 10) return BasicSynthesis;
            if (d > 5 && RaphaelSim.TryUse(at, PrudentSynthesis, c, s, out var prudent)
                && s.MaxProgress - prudent.Progress <= unit * 18 / 10)
                return d > 10 && c == Malleable ? CarefulSynthesis : PrudentSynthesis;
        }
        if (c == Primed && at.Manipulation <= 1) return Manipulation;
        if (!spare)
        {
            if (hurry && at.Manipulation > 0 && !buff && gap > 7 * unit) return Veneration;
            if (at.Manipulation > 0 || d == 10 && large && canWait) return Observe;
            if (large) return ImmaculateMend;
            return d <= 5 ? MasterMend : Manipulation;
        }
        if (sturdy || c == Centered) return RapidSynthesis;
        if (!large && at.Manipulation == 0 && (d <= 20 || d <= 25 && (hurry || !buff))) return Manipulation;
        if (hurry)
        {
            if (!buff && gap > 7 * unit) return Veneration;
            if (buff && c == Malleable) return PrudentSynthesis;
            return buff && d <= 15 && canWait && at.Manipulation > 0 ? Observe : RapidSynthesis;
        }
        if (!buff && gap > unit * (large ? 11 : 7) && (c != Malleable || large && gap > unit * 15)
            && (d > (large ? 10 : 20) || c == Primed || !canWait)) return Veneration;
        var low = buff ? d <= 15 || !large && at.Veneration >= 3 && d <= 20 : d <= (large ? 45 : 30);
        if (c != Malleable && canWait && low) return Observe;
        return RapidSynthesis;
    }

    private static SimAction Improve(SimSettings s, in SimState at, CraftCondition c, bool large, bool hurry, bool canWait)
    {
        var d = at.Durability;
        var repair = at.Manipulation;
        var buff = at.Innovation;
        var full = at.InnerQuiet == 10;
        var sturdy = c is Sturdy or Robust;
        var spare = d > (sturdy ? 5 : 10);
        var combo = at.Combo == SimCombo.StandardTouch;
        var chance = at.Expedience ? DaringTouch : HastyTouch;
        if (c == Good) return spare && (hurry || buff > 0 || at.Cp + 6 > s.MaxCp) ? PreciseTouch : TricksOfTheTrade;
        // On a short clock favour a paid, certain touch over waiting for the next condition.
        if (hurry)
        {
            if (sturdy && spare && buff == 0) return chance;
            if (c == Primed && repair <= 1) return Manipulation;
            if (s.RequiredGain > 0 && c == Primed && buff < 2) return Innovation;
            if (repair == 0 && d <= 20 && !(sturdy && spare)) return d <= 5 ? MasterMend : Manipulation;
            if (buff == 0) return Innovation;
            if (combo && spare) return AdvancedTouch;
            if (c == Centered && spare) return chance;
            if (at.Combo == SimCombo.BasicTouch && spare) return StandardTouch;
            if (sturdy && spare) return full || at.Expedience ? chance : BasicTouch;
            if (full) return TrainedFinesse;
            if (d <= 10) return Observe;
            return d >= 30 && buff >= 2 ? BasicTouch : PrudentTouch;
        }
        if (sturdy && spare)
        {
            if (buff > 0 && combo) return AdvancedTouch;
            if (buff > 0 && at.Combo == SimCombo.BasicTouch) return StandardTouch;
            if (!large && buff >= 3 && !at.Expedience && at.InnerQuiet < 9 && (c == Robust || d >= 20))
                return BasicTouch;
            return chance;
        }
        if (c == Primed && repair <= 1) return Manipulation;
        if (!spare)
        {
            if (buff == 0 && repair > 0 && (c == Primed || !large && at.InnerQuiet >= 8)) return Innovation;
            if (buff > 0 && full && repair > 0) return TrainedFinesse;
            if (repair > 0 || large && d == 10 && canWait) return Observe;
            return large ? ImmaculateMend : Manipulation;
        }
        if (c == Centered) return buff == 0 && full && !at.Expedience ? Innovation : chance;
        if (buff > 0 && combo) return AdvancedTouch;
        if (buff > 0 && at.Combo == SimCombo.BasicTouch) return StandardTouch;
        if (!large && repair == 0 && d <= 20) return Manipulation;
        if (c == Primed && buff <= (large ? 2 : 1)) return Innovation;
        if (buff > 0)
        {
            if (at.Expedience && d >= 20 || d >= s.MaxDurability - (large ? 5 : 0) && repair > 0) return chance;
            if (full && (d <= 30 || repair == 0)) return TrainedFinesse;
            if (buff == 1 && large) return Innovation;
            if (!large && (buff == 1 && !full || d >= 20 && at.InnerQuiet <= 4)) return PrudentTouch;
            return buff >= 2 || canWait ? Observe : chance;
        }
        if (full || repair > 0 && d >= (large ? 35 : 15) || !canWait) return Innovation;
        return Observe;
    }
}
