using System;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// Look for a short finish using certain actions only. With just one synthesis left the last
/// touch must leave positive durability, even if the synthesis itself would cost more than remains.
/// </summary>
internal static class ExpertFinish
{
    internal const int Length = 16;

    internal static int Plan(SimSettings s, SimState at, CraftCondition c, Span<SimAction> plan)
    {
        if (at.IsFinal(s) || plan.IsEmpty || s.MaxProgress - at.Progress > s.BaseProgress * 18 / 10) return 0;
        var count = End(s, at, c, plan, 2);
        if (count != 0 || plan.Length < 3 || at.InnerQuiet < 6) return count;
        // A fast line spends durability, an economical one spends CP. Keep the shorter valid line.
        Span<SimAction> trial = stackalloc SimAction[Length];
        var limit = Math.Min(Length, plan.Length);
        for (var mode = 0; mode < 3; mode++)
        {
            var st = at;
            var condition = c;
            for (var i = 0; i + 1 < limit; i++)
            {
                var action = Touch(st, condition, mode);
                if (!RaphaelSim.TryUse(st, action, condition, s, out st) || st.IsFinal(s)) break;
                trial[i] = action;
                condition = CraftConditions.AfterStep(condition);
                var used = End(s, st, condition, trial[(i + 1)..limit], 2);
                if (used == 0) continue;
                count = i + 1 + used;
                trial[..count].CopyTo(plan);
                limit = count - 1;
                break;
            }
        }
        return count;
    }

    private static SimAction Touch(in SimState st, CraftCondition c, int mode)
    {
        if (c == CraftCondition.Good && (st.TrainedPerfectionActive || st.Durability > 20)) return PreciseTouch;
        if (st.Innovation == 0 && st.GreatStrides == 0) return Innovation;
        if (st.TrainedPerfectionAvailable && (st.Durability <= 30 || mode == 0)) return TrainedPerfection;
        if (st.TrainedPerfectionActive || mode == 0 && st.Durability > 30) return PreparatoryTouch;
        if (st.Durability <= 15 || mode == 2) return TrainedFinesse;
        return st.WasteNot == 0 ? PrudentTouch : BasicTouch;
    }

    private static int End(SimSettings s, SimState st, CraftCondition c, Span<SimAction> plan, int buffs)
    {
        if (plan.IsEmpty || st.IsFinal(s)) return 0;
        if (st.Quality >= s.MaxQuality && CraftGoal.Finish(s, st, c) is { } finish)
        {
            plan[0] = finish;
            return 1;
        }
        if (st.Quality + 6 * s.BaseQuality >= s.MaxQuality
            && RaphaelSim.TryUse(st, DelicateSynthesis, c, s, out var end) && end.Progress >= s.MaxProgress && end.Quality >= s.MaxQuality)
        {
            plan[0] = DelicateSynthesis;
            return 1;
        }
        if (plan.Length < 2 || st.Cp < 12 || st.Quality + 27 * s.BaseQuality < s.MaxQuality) return 0;
        var after = CraftConditions.AfterStep(c);
        if (RaphaelSim.TryUse(st, ByregotsBlessing, c, s, out var next) && !next.IsFinal(s)
            && next.Quality >= s.MaxQuality && CraftGoal.Finish(s, next, after) is { } last)
        {
            plan[0] = ByregotsBlessing;
            plan[1] = last;
            return 2;
        }
        if (buffs == 0 || plan.Length < 3) return 0;
        ReadOnlySpan<SimAction> options = [GreatStrides, Innovation];
        foreach (var action in options)
        {
            if (action == GreatStrides ? st.GreatStrides > 0 : st.Innovation > 0) continue;
            if (!RaphaelSim.TryUse(st, action, c, s, out next)) continue;
            var used = End(s, next, after, plan[1..], buffs - 1);
            if (used == 0) continue;
            plan[0] = action;
            return used + 1;
        }
        return 0;
    }

    // Once any compulsory quality is covered, never gamble the last route to progress. A constructive check is
    // sufficient: replay a cheap line, a durability-saving line or a fast line. None depends
    // on a future condition, an unconfirmed charge or a further chance of success.
    internal static SimAction? Progress(SimSettings s, SimState at, CraftCondition c, int left)
    {
        if (left <= 0 || at.IsFinal(s)) return null;
        if (CraftGoal.Finish(s, at, c) is { } finish) return finish;
        if (at.Quality < s.RequiredGain) return null;
        for (var mode = 0; mode < 3; mode++)
        {
            var st = at;
            var condition = c;
            var first = BasicSynthesis;
            for (var i = 0; i < Math.Min(32, left - 1); i++)
            {
                var move = Advance(s, st, mode);
                if (i == 0) first = move;
                if (!RaphaelSim.TryUse(st, move, condition, s, out st)) break;
                if (st.Progress >= s.MaxProgress) return first;
                if (st.Durability == 0) break;
                condition = CraftCondition.Normal;
                if (CraftGoal.Finish(s, st, condition) != null) return first;
            }
        }
        return null;
    }

    private static SimAction Advance(SimSettings s, in SimState st, int mode)
    {
        if (mode == 0) return st.Cp >= 7 ? CarefulSynthesis : BasicSynthesis;
        if (st.Durability <= 10 && !st.TrainedPerfectionActive)
        {
            if (st.TrainedPerfectionAvailable) return TrainedPerfection;
            if (st.Cp >= 112 && s.MaxDurability - st.Durability > 30) return ImmaculateMend;
            if (st.Cp >= 88) return MasterMend;
        }
        if (st.Veneration == 0 && st.Cp >= 18 && s.MaxProgress - st.Progress > 3 * s.BaseProgress)
            return Veneration;
        if (st.Cp >= 18)
        {
            if (st.TrainedPerfectionActive || mode == 2 && st.Durability > 20) return Groundwork;
            if (st.WasteNot == 0) return PrudentSynthesis;
        }
        return st.Cp >= 7 ? CarefulSynthesis : BasicSynthesis;
    }
}
