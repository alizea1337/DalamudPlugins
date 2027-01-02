using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// What the game shows at one step of a synthesis: the Synthesis window's progress, quality, durability and condition
/// (see <see cref="CraftCondition"/> for the game's condition codes), the
/// crafter's CP, and the crafting buffs on the player (Stellar Steady Hand's effect too).
/// </summary>
public readonly record struct CraftReading(int Progress, int Quality, int Durability, int Cp, int ConditionCode,
    int InnerQuiet, int Innovation, int Veneration, int GreatStrides, int WasteNot, int Manipulation, int MuscleMemory,
    bool HeartAndSoul, bool TrainedPerfection, bool SteadyHand = false, bool Expedience = false, int FinalAppraisal = 0)
{
    public override string ToString()
        => $"progress {Progress}, quality {Quality}, durability {Durability}, CP {Cp}, condition {ConditionCode}, Inner Quiet {InnerQuiet}, Innovation {Innovation}, "
           + $"Veneration {Veneration}, Great Strides {GreatStrides}, Waste Not {WasteNot}, Manipulation {Manipulation}, Muscle Memory {MuscleMemory}"
           + (HeartAndSoul ? ", Heart and Soul" : "") + (TrainedPerfection ? ", Trained Perfection" : "") + (SteadyHand ? ", Steady Hand" : "") + (Expedience ? ", Expedience" : "")
           + (FinalAppraisal > 0 ? $", Final Appraisal {FinalAppraisal}" : "");
}

/// <summary>
/// Follows one real synthesis with the simulator: predicts every step, checks the game's numbers against the prediction,
/// and checks possible rotation edits against the current condition. Once anything differs from the
/// prediction (or the simulator can't follow an action), it stops for the rest of the craft.
/// </summary>
public sealed class CraftWatch
{
    private readonly SimSettings settings;
    private int initialQuality;
    private bool openingChecked;
    private readonly int recipeMaxQuality;
    private readonly int conditionMask;
    private readonly bool expert;
    private SimState predicted;
    private SimState? possibleMiss;
    private CraftReading? pendingReading;
    private DateTime unchangedSince;
    /// <summary>The condition of the step the last action was used on; null before the first action.</summary>
    private CraftCondition? lastCondition;
    private bool miracleRoll;
    /// <summary>The last action used (null before the first).</summary>
    private SimAction? lastAction;
    /// <summary>The condition the solve backing the rest priced the coming step at (Normal unless a re-plan was asked on it).</summary>
    private CraftCondition backedCondition = CraftCondition.Normal;

    /// <param name="initialQuality">The quality the HQ ingredients start the craft with (raphael-cli's <c>initial_quality</c>).</param>
    /// <param name="recipeMaxQuality">The recipe's most quality (the game caps quality there).</param>
    public CraftWatch(SimSettings settings, int initialQuality, int recipeMaxQuality, int conditionMask = CraftConditions.OrdinaryMask, bool expert = false,
        bool enhancedGood = false)
    {
        this.settings = enhancedGood ? settings with { EnhancedGood = true } : settings;
        this.initialQuality = initialQuality;
        this.recipeMaxQuality = recipeMaxQuality;
        this.conditionMask = conditionMask;
        this.expert = expert || conditionMask != CraftConditions.OrdinaryMask;
        predicted = SimState.Start(settings);
    }

    /// <summary>Still following the craft (nothing has differed yet).</summary>
    public bool Active { get; private set; } = true;
    /// <summary>Why it stopped (null while active).</summary>
    public string? Stopped { get; private set; }
    public int GoodReactions { get; private set; }
    public int ExcellentReactions { get; private set; }
    public int PoorReactions { get; private set; }
    /// <summary>Rotation changes on all conditions besides Good, Excellent and Poor.</summary>
    public int OtherReactions { get; private set; }
    public int Reactions => GoodReactions + ExcellentReactions + PoorReactions + OtherReactions;

    /// <summary>
    /// Material Miracle's timed status currently affects the craft's rolls.
    /// </summary>
    public bool Miracle { get; set; }

    /// <summary>A confirmed Material Miracle can change the displayed condition without taking a step or ticking effects.</summary>
    public void ConditionRerolled()
    {
        miracleRoll = true;
        Unback();
    }

    /// <summary>
    /// The rest of the rotation is backed by a solve from the state it assumed: Raphael's starting rotation, or the last
    /// re-plan taken. A condition that changed what an action did, a cheap edit, a refused action or Material Miracle
    /// leaves it unbacked until a re-plan is taken.
    /// </summary>
    public bool Backed { get; private set; } = true;

    /// <summary>Re-plans asked on Normal steps that failed, timed out or weren't taken, in a row (since the last one taken).</summary>
    public int FailedSolves { get; private set; }

    /// <summary>The craft no longer stands where the rest of the rotation was worked out from.</summary>
    public void Unback() => Backed = false;

    /// <summary>
    /// The mission lends this craft only <paramref name="left"/> Stellar Steady Hand charges now (another craft or the player
    /// used some): the prediction keeps no more than that, and the rest, worked out with more, is unbacked. True when it
    /// had more.
    /// </summary>
    public bool LimitSteadyHand(int left)
    {
        left = Math.Max(0, left);
        if (!Active || predicted.SteadyHandCharges <= left) return false;
        predicted.SteadyHandCharges = left;
        Unback();
        return true;
    }

    /// <summary>A re-plan asked on a step with this condition failed, timed out or wasn't taken: counted, the rest stays as backed as it was.</summary>
    public void SolveFailed(CraftCondition condition)
    {
        if (condition == CraftCondition.Normal) FailedSolves++;
    }

    /// <summary>
    /// The game refused this action: the prediction goes on without it and what it rules out (<see cref="Refusal.RuledOut"/>),
    /// and the rest is unbacked. False, with nothing changed, when what it rules out isn't known.
    /// </summary>
    public bool RuleOut(uint raphaelId)
    {
        if (!Active || RaphaelSim.FromId(raphaelId) is not { } a || Refusal.RuledOut(predicted, a) is not { } adjusted) return false;
        predicted = adjusted;
        Unback();
        return true;
    }

    /// <summary>Raphael's answer after a refusal replaced the rest of the rotation (<see cref="Refusal.Settle"/>).</summary>
    public void RefusalReplanned(CraftCondition condition)
    {
        Count(condition);
        Replans++;
        SolveTaken(condition);
    }

    /// <summary>Raphael's answer from this very state is the rest as it stands (it backs it, taken or not).</summary>
    private void SolveTaken(CraftCondition condition)
    {
        Backed = true;
        FailedSolves = 0;
        backedCondition = condition;
    }

    /// <summary>Conditions eligible for a local edit when no full re-plan is available.</summary>
    public bool Special(CraftCondition c) => expert || ConditionReaction.IsSpecial(c) || Miracle && c >= CraftCondition.Centered;
    /// <summary>Of the reactions, the ones where Raphael worked out the rest of the rotation afresh (<see cref="Replanning"/>).</summary>
    public int Replans { get; private set; }
    public SimState Predicted => predicted;
    public SimSettings Settings => settings;

    /// <summary>The quality the game should show now, as the simulator has it.</summary>
    public int PredictedQuality => Math.Min(recipeMaxQuality, initialQuality + predicted.Quality);

    public void Stop(string why)
    {
        if (!Active) return;
        Active = false;
        Stopped = why;
    }

    /// <summary>
    /// Sets up a watch for a rotation, or says why not: an action the simulator doesn't know, or the rotation under Normal
    /// steps doesn't end where Raphael said (<paramref name="plannedQuality"/>, counting the starting quality).
    /// </summary>
    public static CraftWatch? For(SimSettings settings, int initialQuality, int recipeMaxQuality, IReadOnlyList<uint> rotation, int plannedQuality, out string why,
        int conditionMask = CraftConditions.OrdinaryMask, bool expert = false, bool enhancedGood = false)
    {
        if (!CraftConditions.SupportedMask(conditionMask))
        {
            why = $"unrecognised recipe condition mask {conditionMask}";
            return null;
        }
        if (RaphaelSim.FromIds(rotation) is not { } plan)
        {
            why = "the rotation has an action the simulator doesn't know";
            return null;
        }
        if (RaphaelSim.Play(settings, SimState.Start(settings), plan) is not { } end)
        {
            why = "the simulator can't play the rotation as planned";
            return null;
        }
        if (end.Progress < settings.MaxProgress)
        {
            why = $"the simulator doesn't finish the rotation (progress {end.Progress} of {settings.MaxProgress})";
            return null;
        }
        if (plannedQuality >= 0 && initialQuality + end.Quality != plannedQuality)
        {
            why = $"the simulator ends at quality {initialQuality + end.Quality}, Raphael said {plannedQuality}";
            return null;
        }
        why = "";
        return new CraftWatch(settings, initialQuality, recipeMaxQuality, conditionMask, expert, enhancedGood);
    }

    /// <summary>
    /// Compares what the game shows with the prediction. Null when they agree (<paramref name="condition"/> is then this
    /// step's condition); otherwise what differs.
    /// </summary>
    public string? Compare(CraftReading r, out CraftCondition condition, DateTime? observedAt = null)
    {
        condition = CraftCondition.Normal;
        // A live step can advance before progress or quality changes. That first frame can
        // exactly match a miss. Keep both outcomes until the whole reading has settled.
        // WatchStep bounds this wait like other lagging status reads. Replays are atomic.
        if (possibleMiss != null && observedAt is { } now)
        {
            if (pendingReading != r)
            {
                pendingReading = r;
                unchangedSince = now;
            }
            if (now - unchangedSince < TimeSpan.FromMilliseconds(150)) return "waiting for the chance action to settle";
        }
        if ((uint)r.ConditionCode > (int)CraftCondition.Robust) return $"unrecognised condition code {r.ConditionCode}";
        condition = (CraftCondition)r.ConditionCode;
        // The condition already on the window survives the timed status expiring between actions.
        var fromMiracle = Miracle || miracleRoll;
        var allowed = conditionMask | (fromMiracle ? CraftConditions.MiracleMask : 0);
        // Robust can force Sturdy even on a recipe whose natural rolls don't include Sturdy.
        if ((allowed & (1 << r.ConditionCode)) == 0 && !(lastCondition == CraftCondition.Robust && condition == CraftCondition.Sturdy))
            return $"condition {condition} is outside this recipe's conditions";
        if (!fromMiracle || lastAction == SimAction.FinalAppraisal)
        {
            if (lastCondition is { } last)
            {
                var follows = CraftConditions.CanFollow(last, condition, expert && conditionMask != CraftConditions.OrdinaryMask);
                // Final Appraisal and Heart and Soul preserve the condition. Quick Innovation can reroll it.
                var valid = lastAction switch
                {
                    SimAction.HeartAndSoul or SimAction.FinalAppraisal => condition == last,
                    SimAction.QuickInnovation => condition == last || follows,
                    _ => follows,
                };
                if (!valid) return $"condition {condition} after {last} ({lastAction})";
            }
            else if (condition != CraftCondition.Normal) return $"condition {condition} on the first step";
        }
        // Resolve a chance action only after a complete reading agrees. A partly refreshed
        // window can still show the old progress and the new durability, or vice versa.
        var p = predicted;
        if (possibleMiss is { } miss && r.Progress == miss.Progress && r.Quality == Shown(miss.Quality)
            && r.InnerQuiet == miss.InnerQuiet && r.FinalAppraisal == miss.FinalAppraisal && r.MuscleMemory == miss.MuscleMemory)
            p = miss;
        var diffs = new List<string>();
        void Check(string what, int game, int sim)
        {
            if (game != sim) diffs.Add($"{what} {game} (predicted {sim})");
        }
        Check("progress", r.Progress, p.Progress);
        // Progress-only solves omit HQ ingredients. Learn their contribution once, after the other readings agree.
        var learnQuality = settings.MaxQuality == 0 && !openingChecked && lastAction == null
            && initialQuality == 0 && r.Quality >= 0 && r.Quality <= recipeMaxQuality;
        if (!learnQuality) Check("quality", r.Quality, Shown(p.Quality));
        Check("durability", r.Durability, p.Durability);
        Check("CP", r.Cp, p.Cp);
        Check("Inner Quiet", r.InnerQuiet, p.InnerQuiet);
        Check("Innovation", r.Innovation, p.Innovation);
        Check("Veneration", r.Veneration, p.Veneration);
        Check("Great Strides", r.GreatStrides, p.GreatStrides);
        Check("Waste Not", r.WasteNot, p.WasteNot);
        Check("Manipulation", r.Manipulation, p.Manipulation);
        Check("Muscle Memory", r.MuscleMemory, p.MuscleMemory);
        Check("Final Appraisal", r.FinalAppraisal, p.FinalAppraisal);
        if (r.HeartAndSoul != p.HeartAndSoulActive) diffs.Add($"Heart and Soul {(r.HeartAndSoul ? "on" : "off")}");
        if (r.TrainedPerfection != p.TrainedPerfectionActive) diffs.Add($"Trained Perfection {(r.TrainedPerfection ? "on" : "off")}");
        // How many steps the game's Steady Hand still covers isn't read; on or off must agree (a chance action is only certain under it).
        if (r.SteadyHand != p.SteadyHand > 0) diffs.Add($"Steady Hand {(r.SteadyHand ? "on" : "off")}");
        if (r.Expedience != p.Expedience) diffs.Add($"Expedience {(r.Expedience ? "on" : "off")}");
        if (diffs.Count != 0) return string.Join(", ", diffs);
        predicted = p;
        possibleMiss = null;
        pendingReading = null;
        if (learnQuality) initialQuality = r.Quality;
        openingChecked = true;
        return null;
    }

    /// <summary>
    /// The watch knows the remaining rotation and its first action advances a step on a condition it follows.
    /// </summary>
    public bool CanReact(CraftCondition condition, IReadOnlyList<uint> rest)
        => Active && (condition == CraftCondition.Normal || Special(condition)) && rest.Count > 0 && RaphaelSim.FromId(rest[0]) is { } first && RaphaelSim.UsesStep(first)
           && RaphaelSim.FromIds(rest) != null;

    /// <summary>
    /// The edit for this step of the rotation (<paramref name="rest"/>: Raphael's ids from this step on), or null to keep
    /// it. Counts the reaction.
    /// </summary>
    public (List<uint> Actions, ReactionChoice Choice)? React(CraftCondition condition, IReadOnlyList<uint> rest)
    {
        if (Cheap(condition, rest) is not { } choice) return null;
        Count(condition);
        Unback();
        return (choice.Rest.Select(RaphaelSim.Id).ToList(), choice);
    }

    /// <summary>
    /// The rotation as it stands already ends at the most quality it aims for (the recipe's most, or a collectable's target)
    /// from this step: nothing to re-plan for.
    /// </summary>
    public bool RestReachesCap(CraftCondition condition, IReadOnlyList<uint> rest)
        => RaphaelSim.FromIds(rest) is { } plan && Replanning.Quality(settings, predicted, plan, condition) >= settings.MaxQuality;

    /// <summary>Remaining actions estimated from the current mission timer. Unrestricted without a timer.</summary>
    public int ActionBudget { get; set; } = int.MaxValue;

    /// <summary>Keep a known finish that exactly fits. Only rush a plan that actually overruns.</summary>
    public (ReplanStep Step, TimeSpan Wait) PlanStep(CraftCondition condition, IReadOnlyList<uint> rest, double secondsPerAction)
    {
        var step = Replanning.ForStep(condition, Backed, FailedSolves);
        var wait = SolveWait(condition, rest, secondsPerAction, out var fitsExactly);
        if (wait > TimeSpan.Zero) return (step, wait);
        return (fitsExactly ? ReplanStep.Follow : ReplanStep.Cheap, wait);
    }

    public TimeSpan SolveWait(CraftCondition condition, IReadOnlyList<uint> rest, double secondsPerAction)
        => SolveWait(condition, rest, secondsPerAction, out _);

    private TimeSpan SolveWait(CraftCondition condition, IReadOnlyList<uint> rest, double secondsPerAction, out bool fitsExactly)
    {
        fitsExactly = false;
        if (ActionBudget == int.MaxValue) return Replanning.Wait;
        // The server clock is in whole seconds. Leave another half second to poll and dispatch.
        const double dispatchMargin = 1.5;
        var perAction = Math.Max(3, secondsPerAction);
        if ((ActionBudget - rest.Count) * perAction >= Replanning.Wait.TotalSeconds + dispatchMargin)
            return Replanning.Wait;
        // A rescue without a known finish must still leave time for at least one action.
        var used = 1;
        if (RaphaelSim.FromIds(rest) is { } plan
            && Replanning.Quality(settings, predicted, plan, condition, out var count) >= 0)
        {
            used = count;
            fitsExactly = used == ActionBudget;
        }
        var spare = (ActionBudget - used) * perAction - dispatchMargin;
        return TimeSpan.FromSeconds(Math.Clamp(spare, 0, Replanning.Wait.TotalSeconds));
    }

    /// <summary>What the cheap reaction would do on this step (nothing counted).</summary>
    private ReactionChoice? Cheap(CraftCondition condition, IReadOnlyList<uint> rest)
        => !Active || !Special(condition) || RaphaelSim.FromIds(rest) is not { } plan ? null
            : ConditionReaction.Choose(settings, predicted, plan, condition, expert || Miracle, ActionBudget);

    private void Count(CraftCondition condition)
    {
        if (condition == CraftCondition.Good) GoodReactions++;
        else if (condition == CraftCondition.Excellent) ExcellentReactions++;
        else if (condition == CraftCondition.Poor) PoorReactions++;
        else OtherReactions++;
    }

    /// <summary>
    /// Raphael's new rest of the rotation for this step (<paramref name="replanned"/>, worked out from <see cref="Predicted"/>
    /// under <paramref name="condition"/>), checked with the simulator against the cheap reaction (<see cref="Replanning.Accept"/>).
    /// Null, with why, when it isn't taken; the cheap reaction then takes the step. Counts the reaction when the rotation
    /// changes.
    /// </summary>
    /// <param name="quality">The quality the new rest reaches, and <paramref name="beaten"/> what the cheap reaction would (simulator numbers).</param>
    public List<uint>? Replan(CraftCondition condition, IReadOnlyList<uint> rest, IReadOnlyList<uint> replanned, out int quality, out int beaten, out string why)
    {
        quality = beaten = -1;
        why = "";
        if (!Active || RaphaelSim.FromIds(rest) is not { } plan)
        {
            why = "not watching any more";
            return null;
        }
        if (RaphaelSim.FromIds(replanned) is not { } actions)
        {
            why = "it has an action the simulator doesn't know";
            return null;
        }
        quality = Replanning.Accept(settings, predicted, plan, actions, condition, Cheap(condition, rest), out beaten, ActionBudget);
        if (quality < 0)
        {
            quality = Replanning.Quality(settings, predicted, actions, condition);
            if (quality >= 0 && replanned.SequenceEqual(rest)) SolveTaken(condition);
            else SolveFailed(condition);
            why = quality < 0 ? "the simulator says it doesn't finish"
                : quality > beaten ? "the longer re-plan exceeds the mission time budget"
                : "the simulator says the cheap reaction does as well, in as few actions";
            return null;
        }
        if (!replanned.SequenceEqual(rest))
        {
            Count(condition);
            Replans++;
        }
        SolveTaken(condition);
        return replanned.ToList();
    }

    /// <summary>The quality an edit's numbers mean on screen (counting the starting quality, capped at the recipe's most).</summary>
    public int Shown(int simQuality) => simQuality < 0 ? simQuality : Math.Min(recipeMaxQuality, initialQuality + simQuality);

    /// <summary>
    /// An action went to the game on a step with this condition: the prediction moves on. Stops watching when the simulator
    /// can't follow it.
    /// </summary>
    public void Used(uint raphaelId, CraftCondition condition, bool allowRisk = false)
    {
        if (!Active) return;
        if (RaphaelSim.FromId(raphaelId) is not { } a)
        {
            Stop($"action {raphaelId} isn't one the simulator knows");
            return;
        }
        if (possibleMiss != null)
        {
            Stop("the previous chance action has no confirmed outcome");
            return;
        }
        if (!RaphaelSim.TryUse(predicted, a, condition, settings, out var next))
        {
            if (!allowRisk || !expert || !RaphaelSim.TryRisk(predicted, a, condition, settings, out next, out var miss))
            {
                Stop($"the simulator says {ConditionReaction.Name(a)} can't be used here");
                return;
            }
            possibleMiss = miss;
            Unback();
        }
        // Played on another condition than the backing solve priced: unbacked once that changed what the action did.
        if (Backed && condition != backedCondition
            && (!RaphaelSim.TryUse(predicted, a, backedCondition, settings, out var assumed) || !Same(assumed, next))) Unback();
        if (a == SimAction.FinalAppraisal) Unback(); // serve 1 cannot model the protected step.
        if (RaphaelSim.UsesStep(a)) backedCondition = CraftCondition.Normal;
        predicted = next;
        miracleRoll = Miracle || !RaphaelSim.UsesStep(a) && miracleRoll;
        lastCondition = condition;
        lastAction = a;
    }

    private static bool Same(in SimState a, in SimState b)
        => a.Cp == b.Cp && a.Durability == b.Durability && a.Progress == b.Progress && a.Quality == b.Quality && a.InnerQuiet == b.InnerQuiet
           && a.WasteNot == b.WasteNot && a.Innovation == b.Innovation && a.Veneration == b.Veneration && a.GreatStrides == b.GreatStrides
           && a.MuscleMemory == b.MuscleMemory && a.Manipulation == b.Manipulation && a.TrainedPerfectionAvailable == b.TrainedPerfectionAvailable
           && a.HeartAndSoulAvailable == b.HeartAndSoulAvailable && a.QuickInnovationAvailable == b.QuickInnovationAvailable
           && a.TrainedPerfectionActive == b.TrainedPerfectionActive && a.HeartAndSoulActive == b.HeartAndSoulActive && a.Combo == b.Combo
           && a.FinalAppraisal == b.FinalAppraisal && a.SteadyHandCharges == b.SteadyHandCharges && a.SteadyHand == b.SteadyHand && a.Expedience == b.Expedience;
}
