using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Crafting;

internal enum ForecastMethod { Fixed, Adaptive, Expert }
internal readonly record struct CraftSample(bool Made, int Quality, int HqPercent, int Actions, int Risks, int Misses);

internal readonly record struct CraftSummary(int Made, int MetTarget, int Capped, double? MeanQuality, double HqPercent, double MeanActions, int Risks, int Misses)
{
    /// <summary>Average quality is per item made. An unsuccessful attempt contributes no HQ item.</summary>
    internal static CraftSummary From(ReadOnlySpan<CraftSample> samples, int cap, int target)
    {
        int made = 0, met = 0, capped = 0, hq = 0, actions = 0, risks = 0, misses = 0;
        long quality = 0;
        foreach (var sample in samples)
        {
            actions += sample.Actions;
            risks += sample.Risks;
            misses += sample.Misses;
            if (!sample.Made) continue;
            made++;
            quality += sample.Quality;
            hq += sample.HqPercent;
            if (sample.Quality >= target) met++;
            if (sample.Quality >= cap) capped++;
        }
        var n = (double)Math.Max(1, samples.Length);
        return new(made, met, capped, made == 0 ? null : (double)quality / made, hq / n, actions / n, risks, misses);
    }
}

/// <summary>Offline trials over one solver snapshot. Adaptive trials use local edits, never a live server or game input.</summary>
internal sealed class CraftForecast
{
    private readonly SimSettings settings;
    private readonly IReadOnlyList<SimAction> plan;
    private readonly int mask;
    private readonly bool miracle, expert;
    public int InitialQuality { get; }
    public int Maximum { get; }
    public int Target => Math.Min(Maximum, InitialQuality + settings.MaxQuality);
    public ForecastMethod Method { get; }

    private CraftForecast(SimSettings settings, IReadOnlyList<SimAction> plan, int mask, int initial, int max, ForecastMethod method, bool miracle, bool expert)
        => (this.settings, this.plan, this.mask, InitialQuality, Maximum, Method, this.miracle, this.expert) =
            (settings, plan, mask, initial, max, method, miracle, expert);

    internal static CraftForecast? Prepare(RecipeInfo recipe, RaphaelSolution solution, int mask, bool react,
        bool allowRisk, bool enhancedGood, bool miracle = false, bool cosmic = false)
    {
        if (!solution.Simulable || solution.Sim is not { } s || !CraftForecastConditions.Supports(mask)
            || solution.Actions.Count is 0 or > 128 || solution.InitialQuality > solution.MaxQuality
            || RaphaelSim.FromIds(solution.Actions) is not { } plan
            || CraftWatch.For(s, solution.InitialQuality, solution.MaxQuality, solution.Actions,
                solution.FinalQuality, out _, mask, recipe.Expert || cosmic) == null) return null;
        var method = !react ? ForecastMethod.Fixed
            : allowRisk && CraftGoal.UseExpert(recipe, solution, mask) ? ForecastMethod.Expert : ForecastMethod.Adaptive;
        s = s with { EnhancedGood = enhancedGood, RequiredGain = CraftGoal.RequiredGain(recipe, solution.InitialQuality) };
        return new(s, plan, mask, solution.InitialQuality, solution.MaxQuality, method,
            react && miracle && !solution.ReachesMax, recipe.Expert || cosmic || mask != CraftConditions.OrdinaryMask || miracle);
    }

    public CraftSample Sample(Random rng)
    {
        var st = SimState.Start(settings);
        var strategy = Method == ForecastMethod.Expert ? new ExpertStrategy(settings, mask) : null;
        var local = Method == ForecastMethod.Adaptive ? new CraftWatch(settings, InitialQuality, Maximum, mask, expert) : null;
        if (miracle) local?.ConditionRerolled();
        var c = CraftCondition.Normal;
        var remaining = miracle ? 45000 : 0;
        if (miracle) c = CraftForecastConditions.Next(mask, c, settings.JobLevel, rng.NextDouble(), miracle: true);
        int index = 0, used = 0, risks = 0, misses = 0;
        var rest = plan;
        while (!st.IsFinal(settings) && used < 160)
        {
            SimAction action;
            if (strategy != null)
            {
                if (strategy.Choose(st, c, used, int.MaxValue) is not { } choice) break;
                action = choice;
            }
            else
            {
                if (index >= rest.Count) break;
                if (local != null && local.Special(c) && (c != CraftCondition.Normal || !local.Backed)
                    && RaphaelSim.UsesStep(rest[index]))
                {
                    var tail = index == 0 ? rest : rest.Skip(index).ToArray();
                    if (Replanning.Quality(settings, st, tail, c) < settings.MaxQuality
                        && ConditionReaction.Choose(settings, st, tail, c, expert, describe: false) is { } edit)
                    {
                        local.Unback();
                        rest = edit.Rest;
                        index = 0;
                    }
                }
                action = rest[index++];
                if (Method == ForecastMethod.Adaptive && settings.RequiredGain > 0 && !CraftGoal.CanPlay(settings, st, action, c))
                {
                    if (CraftGoal.Finish(settings, st, c) is not { } finish) break;
                    action = finish;
                }
            }

            if (strategy != null && RaphaelSim.TryRisk(st, action, c, settings, out var hit, out var miss))
            {
                risks++;
                if (rng.Next(100) < RaphaelSim.SuccessRate(st, action, c)) st = hit;
                else { st = miss; misses++; }
            }
            else if (local != null)
            {
                local.Used(RaphaelSim.Id(action), c);
                if (!local.Active) break;
                st = local.Predicted;
            }
            else if (!RaphaelSim.TryUse(st, action, c, settings, out st)) break;
            used++;
            if (remaining > 0) remaining -= DurationMs(action);
            if (RaphaelSim.UsesStep(action) && !st.IsFinal(settings))
                c = CraftForecastConditions.Next(mask, c, settings.JobLevel, rng.NextDouble(), remaining > 0);
        }
        var made = st.Progress >= settings.MaxProgress && st.Quality >= settings.RequiredGain;
        var quality = Math.Min(Maximum, InitialQuality + st.Quality);
        return new(made, quality, made ? RaphaelSim.HqPercent(quality, Maximum) : 0, used, risks, misses);
    }

    // Only the estimated duration of the 45-second Miracle uses animation times.
    internal static int DurationMs(SimAction action) => action is SimAction.FinalAppraisal or SimAction.StellarSteadyHand
        or SimAction.Manipulation or SimAction.GreatStrides or SimAction.Innovation or SimAction.WasteNot or SimAction.WasteNot2
        or SimAction.Veneration ? 1250 : 2500;
}
