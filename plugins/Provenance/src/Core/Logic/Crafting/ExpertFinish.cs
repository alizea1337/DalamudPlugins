using System;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// Look for a short finish using certain actions only. The last touch must leave positive
/// durability, even if the final synthesis itself would cost more than remains.
/// </summary>
internal static class ExpertFinish
{
    internal const int Length = 16;

    internal static int Plan(SimSettings s, SimState at, CraftCondition c, Span<SimAction> plan, bool allowMinimum = true)
    {
        if (at.IsFinal(s) || plan.IsEmpty || s.MaxProgress - at.Progress > s.BaseProgress * 18 / 10) return 0;
        var full = PlanFor(s, at, c, plan, s.MaxQuality);
        // A delivery can be certain even when the last few points on the bar are out of reach.
        return full == 0 && allowMinimum && s.RequiredGain > 0 && s.RequiredGain < s.MaxQuality
            ? PlanFor(s, at, c, plan, s.RequiredGain) : full;
    }

    private static int PlanFor(SimSettings s, SimState at, CraftCondition c, Span<SimAction> plan, int target)
    {
        var count = End(s, at, c, plan, 2, target);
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
                if (MustDeliver(s, st, condition, target)) break;
                var action = Touch(st, condition, mode);
                if (!RaphaelSim.TryUse(st, action, condition, s, out st) || st.IsFinal(s)) break;
                trial[i] = action;
                condition = CraftConditions.AfterStep(condition);
                var used = End(s, st, condition, trial[(i + 1)..limit], 2, target);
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

    // Delicate Synthesis still adds quality after Byregot has used all the stacks.
    internal static SimAction? Last(SimSettings s, in SimState st, CraftCondition c, int target)
    {
        if (st.Quality >= target) return CraftGoal.Finish(s, st, c);
        // Once the minimum is met the worker takes its first certain finish. Do not
        // promise an extra touch on a synthesis that would already finish the craft.
        if (s.RequiredGain > 0 && st.Quality >= s.RequiredGain && CraftGoal.Finish(s, st, c) != null) return null;
        return st.Quality + 9 * s.BaseQuality >= target
            && RaphaelSim.TryUse(st, DelicateSynthesis, c, s, out var end)
            && end.Progress >= s.MaxProgress && end.Quality >= target ? DelicateSynthesis : null;
    }

    // The sender takes a certain mandatory finish immediately, including a Delicate that
    // just clears the minimum. Extending that line to the cap would promise an illegal step.
    private static bool MustDeliver(SimSettings s, in SimState st, CraftCondition c, int target)
        => s.RequiredGain > 0 && target > s.RequiredGain && st.Quality + 9 * s.BaseQuality >= s.RequiredGain
            && CraftGoal.Finish(s, st, c) != null;

    private static int End(SimSettings s, SimState st, CraftCondition c, Span<SimAction> plan, int buffs, int target)
    {
        if (plan.IsEmpty || st.IsFinal(s)) return 0;
        if (Last(s, st, c, target) is { } finish)
        {
            plan[0] = finish;
            return 1;
        }
        // Enhanced Good Byregot, a Preparatory Touch and Delicate under Innovation
        // can contribute 26.25 + 3 + 1.8 base quality in three inputs.
        if (plan.Length < 2 || st.Cp < 12 || st.Quality + 32 * s.BaseQuality < target
            || MustDeliver(s, st, c, target)) return 0;
        var after = CraftConditions.AfterStep(c);
        if (RaphaelSim.TryUse(st, ByregotsBlessing, c, s, out var next) && !next.IsFinal(s))
        {
            var used = AfterByregot(s, next, after, plan[1..], target);
            if (used > 0)
            {
                plan[0] = ByregotsBlessing;
                return 1 + used;
            }
        }
        // With two moves left a buff can push Delicate over the line by itself.
        if (buffs == 0) return 0;
        ReadOnlySpan<SimAction> options = [GreatStrides, Innovation];
        foreach (var action in options)
        {
            if (action == GreatStrides ? st.GreatStrides > 0 : st.Innovation > 0) continue;
            if (!RaphaelSim.TryUse(st, action, c, s, out next)) continue;
            var used = End(s, next, after, plan[1..], buffs - 1, target);
            if (used == 0) continue;
            plan[0] = action;
            return used + 1;
        }
        return 0;
    }

    // Spending Good on Byregot can leave too little CP for Careful or Delicate.
    // Try two free syntheses, or one more touch before the last synthesis.
    private static int AfterByregot(SimSettings s, in SimState at, CraftCondition c, Span<SimAction> plan, int target)
    {
        if (Last(s, at, c, target) is { } last)
        {
            plan[0] = last;
            return 1;
        }
        if (plan.Length < 2 || MustDeliver(s, at, c, target)) return 0;
        // A delayed Rapid hit could make the first synthesis finish early.
        var after = CraftConditions.AfterStep(c);
        ReadOnlySpan<SimAction> moves = at.Quality >= target
            ? [BasicSynthesis] : [BasicTouch, PrudentTouch, PreparatoryTouch];
        foreach (var move in moves)
        {
            if (!RaphaelSim.TryUse(at, move, c, s, out var next) || next.IsFinal(s)
                || Last(s, next, after, target) is not { } end) continue;
            plan[0] = move;
            plan[1] = end;
            return 2;
        }
        // Observe and Advanced Touch cost 25 CP together. Simulate both turns to
        // account for Manipulation restoring durability and Innovation expiring.
        if (at.Quality < target && plan.Length >= 3 && at.Cp >= 25
            && RaphaelSim.TryUse(at, Observe, c, s, out var observed)
            && !MustDeliver(s, observed, after, target)
            && RaphaelSim.TryUse(observed, AdvancedTouch, after, s, out var touched)
            && !touched.IsFinal(s)
            && Last(s, touched, CraftConditions.AfterStep(after), target) is { } finish)
        {
            plan[0] = Observe;
            plan[1] = AdvancedTouch;
            plan[2] = finish;
            return 3;
        }
        return 0;
    }

    // Search a few less common lines only if the fast plans all fell short. Use a shared
    // node budget across branches. No roll, chance action or unobserved buff can fund a line.
    internal static int Rescue(SimSettings s, in SimState at, CraftCondition c, Span<SimAction> plan)
    {
        if (at.InnerQuiet != 10 || at.Quality >= s.RequiredGain || at.Cp > 210) return 0;
        var nodes = 800;
        return Search(s, at, c, plan[..Math.Min(9, plan.Length)], ref nodes);
    }

    private static int Search(SimSettings s, in SimState at, CraftCondition c, Span<SimAction> plan, ref int nodes)
    {
        if (--nodes < 0 || plan.IsEmpty || at.IsFinal(s)) return 0;
        var count = End(s, at, c, plan, 0, s.RequiredGain);
        if (count > 0) return count;
        if (plan.Length < 2 || at.Cp < 19 && c is not (CraftCondition.Good or CraftCondition.GoodOmen)) return 0;

        // A quick estimate avoids spending the search on unlikely lines. Only End can
        // certify a finish, including the durability needed before the final synthesis.
        var want = s.RequiredGain - at.Quality;
        var allowance = 15 + (at.Cp + 3) / 4 + (c is CraftCondition.Good or CraftCondition.GoodOmen ? 12 : 0)
            + (c == CraftCondition.Pliant ? 6 : 0) + (at.GreatStrides > 0 ? 6 : 0);
        if (want > allowance * s.BaseQuality) return 0;
        Span<SimAction> choices = stackalloc SimAction[16];
        var n = 0;
        if (c == CraftCondition.Good)
        {
            choices[n++] = PreciseTouch;
            choices[n++] = TricksOfTheTrade;
        }
        if (at.Innovation == 0 || at.Innovation == 1 && want > 9 * s.BaseQuality) choices[n++] = Innovation;
        if (at.GreatStrides == 0 && want <= 18 * s.BaseQuality) choices[n++] = GreatStrides;
        if (at.Durability <= 15)
        {
            if (at.TrainedPerfectionAvailable) choices[n++] = TrainedPerfection;
            if (at.Manipulation == 0)
            {
                choices[n++] = MasterMend;
                choices[n++] = ImmaculateMend;
                choices[n++] = Manipulation;
            }
        }
        if (at.Combo == SimCombo.BasicTouch) choices[n++] = StandardTouch;
        if (at.Combo == SimCombo.StandardTouch) choices[n++] = AdvancedTouch;
        if (at.Durability >= 20 || c is CraftCondition.Robust or CraftCondition.Sturdy or CraftCondition.Good)
            choices[n++] = PreparatoryTouch;
        if (at.Durability >= 10)
        {
            choices[n++] = PrudentTouch;
            choices[n++] = BasicTouch;
        }
        choices[n++] = TrainedFinesse;
        if (c == CraftCondition.GoodOmen || at.Manipulation > 0
            || at.Cp >= 25 && at.Durability >= 20 && at.Combo != SimCombo.StandardTouch)
            choices[n++] = Observe;
        // Pliant may cover a stronger touch without the usual combo. Try these last
        // so they cannot spend the search budget needed for the cheaper lines.
        if (c == CraftCondition.Pliant)
        {
            if (at.Combo != SimCombo.BasicTouch) choices[n++] = StandardTouch;
            if (at.Combo != SimCombo.StandardTouch) choices[n++] = AdvancedTouch;
        }
        var next = CraftConditions.AfterStep(c);
        foreach (var action in choices[..n])
        {
            if (nodes <= 0) break;
            if (!RaphaelSim.TryUse(at, action, c, s, out var after) || after.IsFinal(s)) continue;
            var used = Search(s, after, next, plan[1..], ref nodes);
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
