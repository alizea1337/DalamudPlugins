using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Crafting;

internal sealed record CraftFloor(RecipeInfo Recipe, int? Target, bool Supplies = true, bool Cosmic = false, int SteadyHand = 0);
internal enum FloorState { Waiting, Ready, Short, Unverified, TimedOut }
internal readonly record struct FloorCheck(FloorState State, RecipeInfo? Recipe = null, bool Risk = false);

internal sealed class CraftFloors
{
    private readonly HashSet<CraftFloor> required = [];
    private readonly Queue<CraftFloor> pending = new();
    private readonly Dictionary<CraftFloor, RaphaelRequest> requested = new();
    private Task<RaphaelSolution>? waiting;
    private DateTime timeout;
    private RecipeInfo? firstRisk, firstRescue;

    internal CraftFloors(IEnumerable<CraftFloor> jobs)
    {
        foreach (var job in jobs)
            if (job.Recipe.RequiredQuality > 0 && required.Add(job)) pending.Enqueue(job);
    }

    internal bool Empty => pending.Count == 0;

    // Stock refreshes can add or remove a recipe. A routine rebuild of the same order must
    // preserve completed checks and the pending solve's original deadline.
    internal CraftFloors ForCurrentPlan(CraftFloors current) => required.SetEquals(current.required) ? this : current;

    internal FloorCheck CheckCurrent(DateTime now, Func<CraftFloor, RaphaelRequest?> preview, Func<RaphaelRequest, Task<RaphaelSolution>> solve,
        Func<uint, int> mask, bool allowExpertRisk)
    {
        Task<RaphaelSolution>? Solve(CraftFloor floor)
        {
            if (preview(floor) is not { } request) return null;
            requested[floor] = request;
            return solve(request);
        }

        var result = Check(now, Solve, mask, allowExpertRisk);
        if (result.State != FloorState.Ready) return result;
        // Gear, supplies and specialist permissions can change while a later recipe is solving.
        // Never authorise spending stock against a rotation for different inputs.
        foreach (var (floor, request) in requested)
            if (preview(floor) != request) return new(FloorState.Unverified, floor.Recipe);
        return result;
    }

    // Duty allowances are cumulative across a queue. Assume every earlier craft spends its
    // share. The first copies take the remainder, so a batch can need two distinct plans.
    internal static CraftFloors ForBatch(IEnumerable<(CraftFloor Floor, int Crafts, bool Shared)> jobs)
    {
        var batch = jobs.Where(j => j.Crafts > 0 && (j.Floor.Recipe.RequiredQuality > 0 || j.Floor.Cosmic)).ToArray();
        var remaining = batch.Where(j => j.Shared).Sum(j => j.Crafts);
        var spent = 0;
        var plans = new List<CraftFloor>();
        foreach (var (floor, copies, shared) in batch)
        {
            var left = Math.Max(0, floor.SteadyHand - spent);
            var share = shared ? left / remaining : 0;
            var extra = shared ? Math.Min(left % remaining, copies) : 1;
            if (extra > 0) plans.Add(floor with { SteadyHand = shared ? share + 1 : left });
            if (copies > extra) plans.Add(floor with { SteadyHand = share });
            spent += shared ? share * copies + extra : left;
            if (shared) remaining -= copies;
        }
        return new(plans);
    }

    // Called on the framework thread. Queue only one solve at a time and limit cached work per frame.
    internal FloorCheck Check(DateTime now, Func<CraftFloor, Task<RaphaelSolution>?> solve, Func<uint, int> mask, bool allowExpertRisk)
    {
        // Permission can change while a later recipe is still solving. A normal plan
        // vulnerable to poor conditions does not itself need chance-based actions.
        if (!allowExpertRisk && firstRescue != null) return new(FloorState.Short, firstRescue);
        for (var i = 0; i < 6 && pending.TryPeek(out var job); i++)
        {
            if (waiting == null)
            {
                waiting = solve(job);
                if (waiting == null) return new(FloorState.Unverified, job.Recipe);
                timeout = now.AddMinutes(3);
            }
            if (!waiting.IsCompleted) return new(now >= timeout ? FloorState.TimedOut : FloorState.Waiting, job.Recipe);
            if (!waiting.IsCompletedSuccessfully)
            {
                _ = waiting.Exception;
                return new(FloorState.Unverified, job.Recipe);
            }
            var result = Assess(job.Recipe, waiting.Result, mask(job.Recipe.RecipeId), allowExpertRisk);
            if (result.State != FloorState.Ready) return result;
            if (result.Risk) firstRisk ??= job.Recipe;
            if (!CraftGoal.CanAttempt(job.Recipe, waiting.Result)) firstRescue ??= job.Recipe;
            waiting = null;
            pending.Dequeue();
        }
        return pending.TryPeek(out var next) ? new(FloorState.Waiting, next.Recipe) : new(FloorState.Ready, firstRisk, firstRisk != null);
    }

    internal static FloorCheck Assess(RecipeInfo recipe, RaphaelSolution? solution, int mask, bool allowExpertRisk)
    {
        if (recipe.RequiredQuality == 0) return new(FloorState.Ready);
        if (solution is not { Simulable: true } || solution.FinalQuality < 0 || !CraftConditions.SupportedMask(mask))
            return new(FloorState.Unverified, recipe);
        var proof = RotationSafety.Check(solution, mask, recipe.RequiredQuality);
        if (proof.NormalQuality == null) return new(FloorState.Unverified, recipe);
        if (CraftGoal.CanAttempt(recipe, solution))
            return new(FloorState.Ready, recipe, proof.Verdict != RotationVerdict.Guaranteed);
        return allowExpertRisk && CraftGoal.UseExpert(recipe, solution, mask)
            ? new(FloorState.Ready, recipe, true) : new(FloorState.Short, recipe);
    }
}
