using System;
using static Provenance.Core.Logic.Crafting.CraftCondition;
using static Provenance.Core.Logic.Crafting.SimAction;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// A single suggestion for a difficult expert recipe. Every step starts at the confirmed game state.
/// Build progress while leaving room for one cheap synthesis after the quality finisher.
/// </summary>
internal sealed class ExpertStrategy(SimSettings settings, int mask)
{
    internal const int Limit = 110;
    private readonly bool discounts = (mask & (1 << (int)Pliant)) != 0;
    private readonly bool centered = (mask & (1 << (int)Centered)) != 0;
    private readonly bool robust = (mask & (1 << (int)Robust)) != 0;
    private int waits, observed;
    private readonly SimAction[] tail = new SimAction[ExpertFinish.Length];
    private int start, length;

    // The failed fixed rotation can be much shorter than the rescue. Reserve roughly one move
    // per base progress and one per three base quality, including upkeep and misses in the replay.
    internal static int EstimatedActions(SimSettings s)
    {
        if (s.BaseProgress <= 0 || s.BaseQuality <= 0) return int.MaxValue;
        return (int)Math.Min(int.MaxValue, Math.Ceiling((double)s.MaxProgress / s.BaseProgress)
            + Math.Ceiling(s.MaxQuality / (3.0 * s.BaseQuality)));
    }

    internal static int PlannedActions(RaphaelSolution solution, bool expert)
        => expert && solution.Sim is { } sim && CanStart(sim, int.MaxValue)
            ? Math.Max(solution.Actions.Count, EstimatedActions(sim)) : solution.Actions.Count;

    internal static bool CanStart(SimSettings s, int budget)
        => EstimatedActions(s) is > 0 and <= Limit and var count && budget >= count;

    // The clock and the player's permission can change while waiting for an action to be ready.
    internal bool CanSend(in SimState at, SimAction action, CraftCondition condition, bool enabled, int budget)
        => enabled && budget > 0 && (budget > 1 || action == CraftGoal.Finish(settings, at, condition))
            && Allows(at, action, condition, budget);

    private bool Allows(in SimState at, SimAction action, CraftCondition condition, int left)
    {
        // A qualifying Delicate Synthesis on Good may be the only chance to make this item.
        if (settings.RequiredGain > 0 && CraftGoal.Finish(settings, at, condition) is { } finish)
            return action == finish;
        if (at.Quality < settings.RequiredGain) return Safe(settings, at, action, condition);
        if (RaphaelSim.TryUse(at, action, condition, settings, out var end)) return CanFinish(end);
        return RaphaelSim.TryRisk(at, action, condition, settings, out var hit, out var miss)
            && CanFinish(miss) && CanFinish(hit);

        bool CanFinish(SimState result) => result.Progress >= settings.MaxProgress
            || ExpertFinish.Progress(settings, result, Normal, left - 1) != null;
    }

    internal SimAction? Choose(SimState at, CraftCondition condition, int step, int budget)
    {
        if (at.IsFinal(settings) || step >= Limit || budget <= 0) return null;
        var left = Math.Min(Limit - step, budget);
        var choice = Pick(at, condition, left);
        if (choice is { } move && NeedsAppraisal(settings, at, move, condition))
            choice = left > 1 ? FinalAppraisal : null;
        if (choice is not { } action || !Allows(at, action, condition, left))
            return ExpertFinish.Progress(settings, at, condition, left);
        waits = action == Observe ? waits + 1 : 0;
        if (action == Observe) observed++;
        return action;
    }

    internal static bool Safe(SimSettings s, in SimState at, SimAction action, CraftCondition condition)
    {
        if (NeedsAppraisal(s, at, action, condition)) return false;
        return CraftGoal.CanPlay(s, at, action, condition)
            || RaphaelSim.TryRisk(at, action, condition, s, out var hit, out var miss)
            && !miss.IsFinal(s) && (!hit.IsFinal(s) || hit.Progress >= s.MaxProgress && hit.Quality >= s.RequiredGain);
    }

    // Before allowing more progress, cover the case where every apparent miss was a delayed hit.
    // The watch checks Final Appraisal's exact remaining duration before each input.
    private static bool NeedsAppraisal(SimSettings s, in SimState at, SimAction action, CraftCondition c)
        => at.PossibleExtraProgress > 0 && at.Quality < s.RequiredGain && at.FinalAppraisal == 0
            && (RaphaelSim.TryUse(at, action, c, s, out var hit) || RaphaelSim.TryRisk(at, action, c, s, out hit, out _))
            && hit.Progress > at.Progress && hit.Progress + at.PossibleExtraProgress >= s.MaxProgress
            && hit.Quality < s.RequiredGain;

    private SimAction? Pick(SimState at, CraftCondition c, int left)
    {
        var want = settings.MaxQuality - at.Quality;
        var gap = settings.MaxProgress - at.Progress;
        var cp = at.Cp;
        var d = at.Durability;
        var good = c is Good or Excellent;
        var sturdy = c is Sturdy or Robust;
        var near = gap <= settings.BaseProgress * 18 / 10;
        var cost = gap <= settings.BaseProgress * 12 / 10 ? 0 : 7;
        var ready = near && cp >= cost;
        var safeLast = CraftGoal.Finish(settings, at, c);
        if (left == 1 || want <= 0 || safeLast != null && (settings.RequiredGain > 0 || cp < 24 + cost && d <= 15 || cp < 7 && cost == 7))
            return safeLast;
        if (at.Combo == SimCombo.SynthesisBegin) return Reflect;
        if (ready && at.InnerQuiet >= 6 && want <= (27 + cp / 10) * settings.BaseQuality
            && PlannedFinish(at, c, left) is { } finish) return finish;

        // Budget CP for a finisher and its last progress action. Durability on hand can pay
        // for Hasty Touch attempts, so spend on certainty only with room to spare.
        var reserve = (discounts && centered ? 60 : 74) + cost;
        var bonus = (d + at.Manipulation * 5) / (centered ? discounts ? 20 : 10 : 5);
        var surplus = (cp - reserve) * (discounts ? 25 : 30) + settings.BaseQuality * (15 + bonus) - want;
        if (at.SteadyHand == 0 && at.SteadyHandCharges > 0 && d > 20 && !near && at.Veneration > 1)
            return StellarSteadyHand;
        if (good && cp + 6 <= settings.MaxCp && (at.Innovation == 0 || d <= 10 || cp < reserve || !discounts && !ready))
            return TricksOfTheTrade;
        if (Upkeep(at, c, near, reserve) is { } upkeep) return upkeep;
        if (!at.TrainedPerfectionActive && d <= (sturdy ? 5 : 10))
            return Recover(at, c, left, near, cost, reserve, surplus, safeLast);
        if (!near && Advance(at, c, gap, sturdy) is { } progress) return progress;
        return ImproveQuality(at, c, ready, cost, reserve, surplus, safeLast);
    }

    // A non-Normal condition may shorten the finish. The next action is always checked before use.
    private SimAction? PlannedFinish(in SimState at, CraftCondition c, int left)
    {
        var remaining = length - start;
        if (remaining > 0 && c == Normal && remaining <= left) return tail[start++];
        var limit = Math.Min(remaining > 0 ? remaining : tail.Length, left);
        var count = ExpertFinish.Plan(settings, at, c, tail.AsSpan(0, limit));
        if (count == 0) return remaining > 0 ? tail[start++] : null;
        start = 1;
        length = count;
        return tail[0];
    }

    private SimAction? Upkeep(in SimState at, CraftCondition c, bool near, int reserve)
    {
        var cp = at.Cp;
        var d = at.Durability;
        if (c == Pliant)
        {
            if (settings.MaxDurability - d >= 45 && at.Manipulation <= 3 && cp >= 56 + reserve) return ImmaculateMend;
            if (at.Manipulation == 0 && cp >= 48 + reserve && (centered || d <= settings.MaxDurability - 10)) return Manipulation;
            if (d <= 10 && cp >= 44 + reserve) return MasterMend;
            if (at.InnerQuiet == 10 && at.Innovation > 0 && cp >= 16 + reserve) return TrainedFinesse;
            if (near && at.Innovation < 2 && cp >= reserve) return Innovation;
        }
        if (at.Manipulation == 0 && d <= settings.MaxDurability - 10 && cp >= 96 + reserve
            && (!discounts || c == Primed && !centered && d <= 20))
            return Manipulation;
        return null;
    }

    private SimAction? Recover(in SimState at, CraftCondition c, int left, bool near, int cost,
        int reserve, int surplus, SimAction? safeLast)
    {
        var cp = at.Cp;
        var d = at.Durability;
        if (at.TrainedPerfectionAvailable && discounts) return TrainedPerfection;
        if (at.Innovation == 0 && near && at.InnerQuiet >= 4 && cp >= reserve) return Innovation;
        if (at.Manipulation > 0 && at.InnerQuiet == 10 && at.Innovation > 0 && cp >= 32 + reserve) return TrainedFinesse;
        if (at.Manipulation > 0 && cp >= 7) return Observe;
        // Only fish for a discounted repair if a full-price one would leave little quality.
        var waitLimit = robust ? 4 : centered ? 2 : 8;
        if (discounts && left >= 24 && cp >= reserve + 7 && observed < 8 && waits < waitLimit
            && surplus < (centered ? 4000 : 1000) && (!centered || settings.RequiredGain > 0)) return Observe;
        if (settings.MaxDurability - d >= 40 && cp >= 112 + reserve) return ImmaculateMend;
        if (cp >= 88 + reserve) return MasterMend;
        if (safeLast != null && cp <= 24 + cost) return safeLast;
        if (at.InnerQuiet != 0 && cp >= 7 + cost && left >= 6 && (c == GoodOmen || waits < (centered ? 5 : 2))) return Observe;
        if (at.TrainedPerfectionAvailable) return TrainedPerfection;
        if (d > 5 && at.InnerQuiet > 0 && cp >= 25 && Safe(settings, at, PrudentTouch, c)) return PrudentTouch;
        return safeLast;
    }

    // Keep progress short of the end. Final Appraisal lets a successful Rapid Synthesis
    // use the current condition without accidentally finishing below the required quality.
    private SimAction? Advance(in SimState at, CraftCondition c, int gap, bool sturdy)
    {
        var cp = at.Cp;
        if (gap > settings.BaseProgress * (discounts && centered ? 8 : 4) && at.Veneration == 0 && cp >= 18
            && (!sturdy || !centered) && c is not (Centered or Malleable))
            return Veneration;
        if (c is Good or Excellent && LeavesRoom(IntensiveSynthesis, at, c)) return IntensiveSynthesis;
        if (CanAdvance(at, RapidSynthesis, c, out var rapid))
        {
            if (rapid.Progress < settings.MaxProgress) return RapidSynthesis;
            if (at.FinalAppraisal == 0 && cp >= 1 && (gap > settings.BaseProgress * (centered ? 3 : 2) || c == Centered))
                return FinalAppraisal;
        }
        ReadOnlySpan<SimAction> trim = [PrudentSynthesis, CarefulSynthesis, BasicSynthesis];
        foreach (var a in trim)
            if (LeavesRoom(a, at, c)) return a;
        if (c == Malleable && cp >= 7) return Observe;
        return null;
    }

    private SimAction? ImproveQuality(in SimState at, CraftCondition c, bool ready, int cost,
        int reserve, int surplus, SimAction? safeLast)
    {
        var cp = at.Cp;
        var d = at.Durability;
        var good = c is Good or Excellent;
        var sturdy = c is Sturdy or Robust;
        var want = settings.MaxQuality - at.Quality;
        if (at.Innovation == 0 && cp >= reserve && !good && c != Centered && !sturdy)
            return Innovation;
        if (good)
        {
            if (cp >= reserve && Safe(settings, at, PreciseTouch, c)) return PreciseTouch;
            if (cp < settings.MaxCp) return TricksOfTheTrade;
        }
        if (at.TrainedPerfectionActive && at.Innovation == 0 && cp >= 18 + reserve) return Innovation;
        if (at.TrainedPerfectionActive && cp >= 40 + reserve) return PreparatoryTouch;
        if (at.TrainedPerfectionAvailable && at.InnerQuiet >= (discounts ? 8 : 5) && c is not (Centered or Sturdy or Robust) && at.Innovation > 1) return TrainedPerfection;
        if (at.InnerQuiet == 10 && at.Innovation > 0 && cp > reserve + 32
            && surplus > (discounts && centered ? 0 : -3000) && (discounts && centered || d <= 35) && c is not (Centered or Sturdy or Robust))
            return TrainedFinesse;
        if (sturdy && at.Innovation > 0 && cp >= 40 + reserve && d > 10 && surplus > (discounts ? 4000 : 1000)) return PreparatoryTouch;

        if (ready && cp < reserve + (discounts ? 50 : 100) && d <= (discounts && centered ? 15 : 20)
            && at.InnerQuiet >= (centered ? 5 : 9) && cp >= 24 + cost)
        {
            if (at.GreatStrides == 0 && cp >= 56 + cost) return GreatStrides;
            if (at.Innovation == 0 && cp >= 42 + cost) return Innovation;
            if (at.GreatStrides > 1 && cp >= 31 + cost && (centered || want > 15 * settings.BaseQuality)) return Observe;
            if (want < settings.BaseQuality * 17 || cp <= 31 + cost || !discounts || settings.RequiredGain == 0) return ByregotsBlessing;
        }
        if (ready && cp < cost + 18 && d <= 15 && safeLast != null) return safeLast;
        return at.Expedience ? DaringTouch : HastyTouch;
    }

    private bool LeavesRoom(SimAction a, in SimState st, CraftCondition c)
        => RaphaelSim.TryUse(st, a, c, settings, out var next) && !next.IsFinal(settings);

    private bool CanAdvance(in SimState at, SimAction a, CraftCondition c, out SimState hit)
        => RaphaelSim.TryUse(at, a, c, settings, out hit) || RaphaelSim.TryRisk(at, a, c, settings, out hit, out _);
}
