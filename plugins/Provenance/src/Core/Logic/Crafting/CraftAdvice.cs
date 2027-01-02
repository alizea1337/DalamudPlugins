using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;
using static Provenance.Core.Logic.Crafting.CraftAdviceReason;

namespace Provenance.Core.Logic.Crafting;

internal enum CraftAdviceReason
{
    Disabled, Activity, Waiting, WrongRecipe, FirstStep, Busy, Mismatch, Unsupported, Unavailable, Finished, Ready,
}

internal readonly record struct CraftAdvice(CraftAdviceReason Reason, uint RaphaelId = 0, int Step = 0);

internal readonly record struct CraftAdviceFrame(uint RecipeId, int Step, CraftReading Reading, uint Job, int Level,
    int Craftsmanship, int Control, int MaxCp);

/// <summary>One manually played synthesis. A suggestion advances only when the game's next step matches it.</summary>
internal sealed class CraftAdviceSession(RecipeInfo recipe, RaphaelSolution solution, int mask, RaphaelRequest request,
    bool enhancedGood = false)
{
    private const int MaxSteps = 128;
    private static readonly SimAction[] Candidates = Array.FindAll(Enum.GetValues<SimAction>(), Allowed);
    private int combos = 1 << (int)SimCombo.SynthesisBegin;
    private CraftAdviceFrame? pending;
    private CraftAdviceFrame? confirmed;
    private CraftAdvice advice;
    private CraftWatch? watch;
    private List<SimAction> remaining = [];

    private CraftAdviceReason? stopped;
    private DateTime? waitingSince;
    private bool expectAdvance;

    private static bool Allowed(SimAction action) => RaphaelSim.UsesStep(action)
        && action is not (SimAction.StellarSteadyHand or SimAction.RapidSynthesis or SimAction.HastyTouch or SimAction.DaringTouch);

    internal CraftAdvice Stop(CraftAdviceReason reason)
        => new(stopped ??= reason);

    internal CraftAdvice WaitForAction(DateTime now)
    {
        if (stopped is { } reason) return new(reason);
        pending = null;
        expectAdvance = confirmed != null;
        return Hold(now);
    }

    private CraftAdvice Hold(DateTime now)
    {
        waitingSince ??= now;
        return now - waitingSince >= TimeSpan.FromSeconds(6) ? Stop(Unavailable) : new(Busy);
    }

    internal CraftAdvice Observe(CraftAdviceFrame frame, DateTime now)
    {
        if (stopped is { } reason) return new(reason);
        if (frame.RecipeId != recipe.RecipeId || frame.RecipeId != request.RecipeId) return Stop(WrongRecipe);
        if (frame.Job != recipe.Job.ClassJobId() || frame.Level != request.Level || frame.Craftsmanship != request.Craftsmanship
            || frame.Control != request.Control || frame.MaxCp != request.Cp)
            return Stop(Mismatch);
        if (confirmed is { } last)
        {
            if (frame.Step == last.Step)
            {
                if (frame != last || pending != null) return Stop(Mismatch);
                return expectAdvance ? Hold(now) : advice;
            }
            if (frame.Step != last.Step + 1) return Stop(Mismatch);
        }
        else if (frame.Step != 1) return Stop(FirstStep);

        if (!solution.Simulable || solution.Sim is not { } settings || solution.FinalQuality < 0
            || solution.Actions.Count is < 1 or > MaxSteps || frame.Step > MaxSteps || request.Food != 0 || request.Potion != 0
            || settings.MaxCp != request.Cp || settings.JobLevel != request.Level || settings.MaxDurability <= 0
            || settings.MaxProgress <= 0 || solution.InitialQuality > solution.MaxQuality || !CraftConditions.SupportedMask(mask))
            return Stop(Unsupported);
        if (frame.Reading.Progress >= settings.MaxProgress || frame.Reading.Durability == 0) return Stop(Finished);
        // Read twice after the animation lock. A partly updated window may carry the previous step's effects.
        if (waitingSince is { } since && now - since >= TimeSpan.FromSeconds(6)) return Stop(Unavailable);
        if (pending != frame)
        {
            pending = frame;
            return Hold(now);
        }
        pending = null;
        waitingSince = null;
        expectAdvance = false;

        var prior = watch?.Predicted;
        if (watch == null)
        {
            if (RaphaelSim.FromIds(solution.Actions) is not { } plan || plan.Exists(a => !Allowed(a))
                || !CraftGoal.CanAttempt(recipe, solution)) return Stop(Unsupported);
            remaining = plan;
            settings = settings with { EnhancedGood = enhancedGood, RequiredGain = CraftGoal.RequiredGain(recipe, solution.InitialQuality) };
            watch = CraftWatch.For(settings, solution.InitialQuality, solution.MaxQuality, solution.Actions,
                solution.FinalQuality, out _, mask, recipe.Expert);
            if (watch == null) return Stop(Unsupported);
        }
        else if (confirmed is { } previous)
        {
            watch.Used(advice.RaphaelId, (CraftCondition)previous.Reading.ConditionCode);
            remaining.RemoveAt(0);
        }

        if (!watch.Active || watch.PredictedQuality != frame.Reading.Quality || watch.Compare(frame.Reading, out var condition) != null)
            return Stop(Mismatch);

        if (prior is { } before && confirmed is { } previousFrame)
            TrackCombos(watch, before, (CraftCondition)previousFrame.Reading.ConditionCode);
        if (remaining.Count == 0) return Stop(Unsupported);
        var s = watch.Settings;
        var state = watch.Predicted;
        var quality = Replanning.Quality(s, state, remaining, condition);
        if (condition != CraftCondition.Normal && quality < s.MaxQuality
            && ConditionReaction.Choose(s, state, remaining, condition, recipe.Expert || mask != CraftConditions.OrdinaryMask,
                describe: false) is { } edit)
        {
            remaining = [.. edit.Rest];
            quality = edit.ChosenQuality;
        }
        var action = remaining[0];
        if (quality < s.RequiredGain || !Allowed(action) || !CraftGoal.CanPlay(s, state, action, condition))
            return Stop(Unsupported);
        var needs = action switch
        {
            SimAction.StandardTouch or SimAction.RefinedTouch => 1 << (int)SimCombo.BasicTouch,
            SimAction.AdvancedTouch => 1 << (int)SimCombo.StandardTouch,
            _ => 0,
        };
        if ((combos & needs) != 0 && combos != needs) return Stop(Mismatch);
        confirmed = frame;
        return advice = new(Ready, RaphaelSim.Id(action), frame.Step);
    }

    // The window hides the combo. At capped quality, for example, Basic and discounted Standard
    // Touch can agree on every displayed value. Keep all compatible combos until a move resolves them.
    private void TrackCombos(CraftWatch live, SimState before, CraftCondition previous)
    {
        var expected = live.Predicted;
        expected.Quality = live.PredictedQuality;
        var possible = 1 << (int)expected.Combo;
        for (var i = 0; i <= (int)SimCombo.StandardTouch; i++)
        {
            if ((combos & (1 << i)) == 0) continue;
            before.Combo = (SimCombo)i;
            foreach (var action in Candidates)
            {
                if (!RaphaelSim.TryUse(before, action, previous, live.Settings, out var other) || other.Cp != expected.Cp)
                    continue;
                var bit = 1 << (int)other.Combo;
                if ((possible & bit) != 0) continue;
                other.Combo = expected.Combo;
                other.Quality = live.Shown(other.Quality);
                if (other.Equals(expected)) possible |= bit;
            }
        }
        combos = possible;
    }
}
