using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Lumina.Excel.Sheets;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Workers;
using Provenance.Modules.Workbench.Game;
using Provenance.Modules.Workbench.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Workbench.Data;

/// <summary>What the solver would do with the open recipe, as Raphael answered (or is still working out).</summary>
/// <param name="Steps">The rotation's length.</param>
/// <param name="Quality">The quality it ends at, -1 when Raphael didn't say.</param>
/// <param name="MaxQuality">The recipe's most quality, -1 when Raphael didn't say.</param>
/// <param name="HqPercent">How often it comes out HQ with the Good and Excellent steps that come along; null until worked out (or not needed).</param>
internal sealed record SolverView(int Steps, int Quality, int MaxQuality, bool AimsForQuality, double? HqPercent,
    RotationProof Fixed, bool Expert);

/// <summary>
/// The Crafter page's look at the open recipe: what the bags allow, the materials, what's in the way, and what the solver
/// would do. Worked out on the framework thread, again when the bags, the recipe or the page's choices change. A recipe
/// from the Cosmic crafting log is counted on its own (<see cref="CosmicLogCrafts"/>): the planner doesn't know it.
/// </summary>
internal sealed class WorkbenchPreview(CoreContext core)
{
    private readonly record struct Choices(uint Recipe, int Crafts, bool Many, bool Hq, bool Supplies, bool Specialist, bool React,
        bool Risk, (uint Item, bool Hq) Food, (uint Item, bool Hq) Medicine);
    private Choices shownFor;
    private Choices Selected
    {
        get
        {
            var (food, medicine) = core.Config.Consumables.For(Discipline.Hand);
            var crafting = core.Config.Crafting;
            return new(Settings.Recipe, Settings.Crafts, Settings.AsManyAsPossible, Settings.AimForHq, Settings.UseConsumables,
                crafting.UseSpecialistActions, crafting.ReactToConditions, crafting.AllowExpertRisk,
                (food.ItemId, food.Hq), (medicine.ItemId, medicine.Hq));
        }
    }

    private Dictionary<uint, int>? bags;
    private Dictionary<uint, int> bagsHq = new();
    private DateTime nextLook, nextPlan;
    /// <summary>The items whose count in the bags can change what the recipe's crafts allow, for <see cref="treeOf"/>.</summary>
    private IReadOnlySet<uint> tree = new HashSet<uint>();
    private uint treeOf;
    private Task<RaphaelSolution>? solving;
    private RaphaelRequest? request;
    private DateTime solveBy;
    private CraftFloors? floors;
    private FloorCheck batch;
    private WorkbenchQuality? assessed;
    private bool enhancedGood, estimating;
    /// <summary>A Cosmic recipe's materials held (bags and Cosmopouch) and the mission under way, when last planned.</summary>
    private (string Held, uint Mission, int SteadyHand) cosmicSeen;

    private WorkbenchSettings Settings => core.Config.Workbench;

    /// <summary>Both Start buttons must use a preview for the current recipe and choices.</summary>
    public bool Current => shownFor == Selected && DateTime.UtcNow <= nextLook.AddSeconds(1);

    /// <summary>The first craft as previewed and all required recipes, including the parts the bags don't hold.</summary>
    public FloorCheck Qualification { get; private set; } = new(FloorState.Ready);

    /// <summary>The open recipe as the catalogue knows it; null when none was seen, or Provenance can't craft it.</summary>
    public RecipeInfo? Recipe { get; private set; }

    /// <summary>The recipe comes from the Cosmic crafting log: its mission's, crafted for full quality.</summary>
    public bool Cosmic { get; private set; }

    /// <summary>The recipe's item is always made as a collectable.</summary>
    public bool Collectable { get; private set; }

    /// <summary>The most crafts the bags allow.</summary>
    public int Most { get; private set; }

    /// <summary>The crafts the page asks for (the most the bags allow when that's picked), and what the bags lack for them.</summary>
    public BagPlan? Wanted { get; private set; }

    /// <summary>The crafts the page asks for; 0 before anything is worked out.</summary>
    public int Crafts { get; private set; }

    /// <summary>What the bags lack for <see cref="Crafts"/>; empty when they hold everything.</summary>
    public IReadOnlyList<BagShortfall> Short { get; private set; } = [];

    /// <summary>The recipe's own materials: per craft, in the bags, crafted first (for the crafts asked for).</summary>
    public IReadOnlyList<BagMaterial> Materials { get; private set; } = [];

    /// <summary>Why the character can't craft it now (job level, gearset, a Cosmic recipe's mission); null when nothing is in the way.</summary>
    public string? Blocker { get; private set; }

    /// <summary>The rotation's numbers; null while Raphael works it out or when the character's stats aren't known.</summary>
    public SolverView? Solver { get; private set; }

    /// <summary>Why there's no rotation to show ("Check your character on the Character page", Raphael's answer), or null.</summary>
    public string? SolverNote { get; private set; }

    /// <summary>About how long the crafts asked for take, intermediate parts included; null when none can be made.</summary>
    public TimeSpan? Duration { get; private set; }

    /// <summary>The bags couldn't be read (still loading).</summary>
    public bool BagsUnknown => bags == null;

    /// <summary>The recipe the page shows: from the normal crafting log, else from the Cosmic one; null when Provenance doesn't know it.</summary>
    public static RecipeInfo? RecipeFor(GameCatalog? catalog, uint recipeId)
        => catalog == null || recipeId == 0 ? null : catalog.Recipe(recipeId) ?? catalog.CosmicRecipe(recipeId);

    /// <summary>Looks again: about once a second, at once when the recipe or the page's choices changed. Framework thread.</summary>
    public void Refresh()
    {
        var now = DateTime.UtcNow;
        var key = Selected;
        if (now < nextLook && key == shownFor) { UpdateSolver(); return; }
        nextLook = now.AddSeconds(1);
        var hq = new Dictionary<uint, int>();
        var fresh = Stock.InBagsLessReserved(core.Config, hq);
        if (treeOf != Settings.Recipe && core.Plans.Catalog is { } catalog)
        {
            treeOf = Settings.Recipe;
            tree = catalog.Recipe(treeOf) is { } r ? BagCrafts.TreeItems(r, catalog) : new HashSet<uint>();
        }
        // Only the recipe's own materials (all the way down) count; levels, gearsets and food are looked at now and then.
        // A Cosmic recipe's materials can sit in the Cosmopouch, and its mission can end: both are looked at each time.
        var cosmic = CosmicNow();
        // A periodic refresh must not restart a pending queue's timeout.
        var refresh = now >= nextPlan && Qualification.State is not (FloorState.Waiting or FloorState.TimedOut);
        var changed = key != shownFor || refresh ||
            !Same(fresh, bags, tree) || !Same(hq, bagsHq, tree) || cosmic != cosmicSeen;
        shownFor = key;
        bags = fresh;
        bagsHq = hq;
        cosmicSeen = cosmic;
        if (!changed) { UpdateSolver(); return; }
        nextPlan = now.AddSeconds(10);
        var previous = solving;
        Plan();
        if (previous != solving) solveBy = now.AddMinutes(3);
        UpdateSolver();
    }

    /// <summary>For a Cosmic recipe: its materials held and the mission under way, to see when either changes.</summary>
    private (string, uint, int) CosmicNow()
    {
        if (core.Plans.Catalog?.CosmicRecipe(Settings.Recipe) is not { } r) return ("", 0u, 0);
        // A moment the planet's state can't be read is no change of mission (as for the run).
        if (CraftingLog.Mission is not { } mission) return cosmicSeen;
        var actions = CraftingLog.ActionsFor(mission, r.RecipeId);
        var steady = actions.SteadyHand > 0 ? CosmicCraftActions.Remaining(actions.SteadyHand, core.SteadyHand.Balance.Left(actions.SteadyHand)) : 0;
        return (string.Join(",", r.Ingredients.Select(i => GameState.BagCount(i.ItemId))), mission, steady);
    }

    private void Plan()
    {
        var catalog = core.Plans.Catalog;
        Recipe = RecipeFor(catalog, Settings.Recipe);
        Cosmic = catalog != null && Recipe != null && catalog.Recipe(Recipe.RecipeId) == null;
        Collectable = Recipe != null && Services.Data.GetExcelSheet<Item>().GetRowOrDefault(Recipe.ItemId) is { IsCollectable: true };
        Wanted = null;
        Materials = [];
        Short = [];
        Crafts = 0;
        var last = Most;
        Most = 0;
        Duration = null;
        Blocker = null;
        request = null;
        solving = null;
        Solver = null;
        assessed = null;
        floors = null;
        batch = Qualification = new(FloorState.Ready);
        if (catalog == null || Recipe is not { } recipe || bags == null) return;
        if (Cosmic)
        {
            PlanCosmic(recipe);
            return;
        }
        var options = core.Plans.OptionsFor(catalog);
        // From the last answer: a bag change of a craft or two costs a few plans, not a whole search, on the framework thread.
        Most = BagCrafts.Most(recipe, catalog, bags, options, last);
        var crafts = Settings.AsManyAsPossible ? Math.Max(1, Most) : Settings.Crafts;
        Wanted = BagCrafts.For(recipe, crafts, catalog, bags, options);
        Crafts = Wanted.Crafts;
        Short = Wanted.Short;
        Materials = BagCrafts.Materials(Wanted, bags);
        Blocker = JobBlocker(Wanted.Plan.CraftSteps.Select(l => l.Recipe!).Prepend(recipe));
        if (Wanted.Fits)
        {
            Duration = Wanted.Plan.CraftSteps.Aggregate(TimeSpan.Zero, (sum, l) => sum + core.Plans.PerCraft(l.Recipe!, Hq(l.Recipe!)) * l.Crafts);
            if (Blocker == null)
                floors = Crafter.CheckList(Wanted.Plan.CraftSteps.Select(l => new CraftJob(l.Recipe!, l.Crafts,
                    Hq(l.Recipe!), UseConsumables: Settings.UseConsumables)));
        }
        request = Request(recipe);
        solving = request == null ? null : core.Raphael.Solve(request);
    }

    /// <summary>A Cosmic recipe: the recipe alone, from the bags and the Cosmopouch, while its mission is under way.</summary>
    private void PlanCosmic(RecipeInfo recipe)
    {
        Most = CosmicLogCrafts.Most(recipe, GameState.BagCount);
        Crafts = Math.Clamp(Settings.AsManyAsPossible ? Math.Max(1, Most) : Settings.Crafts, 1, BagCrafts.Limit);
        Short = CosmicLogCrafts.Short(recipe, Crafts, GameState.BagCount);
        Materials = CosmicLogCrafts.Materials(recipe, GameState.BagCount);
        Blocker = CraftingLog.CosmicBlocker(recipe.RecipeId) ?? JobBlocker([recipe]);
        if (Short.Count == 0)
        {
            Duration = core.Plans.PerCraft(recipe, true) * Crafts;
            if (Blocker == null)
                floors = Crafter.CheckList([new CraftJob(recipe, Crafts, true, Cosmic: true, SteadyHand: cosmicSeen.SteadyHand,
                    UseConsumables: Settings.UseConsumables, ShareSteadyHand: true)]);
        }
        request = Request(recipe);
        solving = request == null ? null : core.Raphael.Solve(request);
    }

    /// <summary>
    /// The first of these recipes whose job can't craft it: not unlocked, too low, or no gearset to switch to (a master
    /// book still to read is one of the plan's shortfalls). Null when every one can.
    /// </summary>
    public static string? JobBlocker(IEnumerable<RecipeInfo> recipes)
    {
        foreach (var recipe in recipes)
        {
            var level = PlanService.JobLevel(recipe.Job);
            if (level <= 0) return L($"This character hasn't unlocked {recipe.Job}.");
            if (level < recipe.Level) return L($"Needs {recipe.Job} level {recipe.Level}; yours is {level}.");
            if (GameState.BestGearset(recipe.Job.ClassJobId()) < 0) return L($"Save a gearset for {recipe.Job} to craft this recipe.");
        }
        return null;
    }

    /// <summary>Aims for quality: the page says so and the recipe can come out HQ. A Cosmic recipe always aims for full quality.</summary>
    public bool Hq(RecipeInfo recipe) => Cosmic && recipe.RecipeId == Recipe?.RecipeId || Settings.AimForHq && recipe.CanHq;

    /// <summary>
    /// The rotation request the crafter will make, as near as the page can tell before it starts: the stats of the job's
    /// gearset from the last character check, the food and medicine picked that are in the bags, the HQ ingredients in the
    /// bags, specialist actions only with enough Crafter's Delineations. A Cosmic recipe as the crafter asks for it: full
    /// quality with the food and medicine and its share of the mission's remaining Stellar Steady Hand charges.
    /// </summary>
    private RaphaelRequest? Request(RecipeInfo recipe)
    {
        var job = core.Plans.Profile?.Job(recipe.Job.ClassJobId());
        if (job == null || job.Source == StatSource.None || job.Stats.Length < 3 || job.Level < recipe.Level || job.Level <= 0) return null;
        var (food, medicine) = core.Config.Consumables.For(Discipline.Hand);
        // Copies reserved for another activity (a levequest) are never eaten or drunk.
        var foodId = Settings.UseConsumables && food.ItemId != 0 && Reservations.Free(core.Config, food.ItemId) > 0 ? food.ItemId : 0;
        var potionId = Settings.UseConsumables && medicine.ItemId != 0 && Reservations.Free(core.Config, medicine.ItemId) > 0 ? medicine.ItemId : 0;
        var foodHq = foodId != 0 && food.Hq && Reservations.Free(core.Config, foodId, true) > 0;
        var potionHq = potionId != 0 && medicine.Hq && Reservations.Free(core.Config, potionId, true) > 0;
        // A Cosmic craft eats as any craft on this page does, but takes no HQ ingredients or specialist actions.
        if (Cosmic) return new RaphaelRequest(recipe.RecipeId, job.Level, job.Stats[0], job.Stats[1], job.Stats[2], job.Manipulation, false, null,
            null, SteadyHandSplit.ForCraft(cosmicSeen.SteadyHand, Crafts), foodId, foodHq, potionId, potionHq);
        var hq = Hq(recipe);
        enhancedGood = hq && CraftActions.EnhancedGood(job);
        int[]? hqIn = hq
            ? recipe.Ingredients.Where(i => !Items.IsCrystal(i.ItemId) && GameState.CanBeHq(i.ItemId))
                .Select(i => Math.Min(i.Amount, bagsHq.GetValueOrDefault(i.ItemId))).ToArray()
            : null;
        var specialist = core.Config.Crafting.UseSpecialistActions && job.Specialist && GameState.Delineations >= 2;
        return new RaphaelRequest(recipe.RecipeId, job.Level, job.Stats[0], job.Stats[1], job.Stats[2], job.Manipulation, specialist,
            CraftGoal.Target(recipe, hq), hqIn, 0, foodId, foodHq, potionId, potionHq);
    }

    private void UpdateSolver()
    {
        if (Recipe == null || BagsUnknown) { SolverNote = null; return; }
        if (floors != null)
        {
            batch = core.Plans.CheckFloors(floors);
            if (batch.State is not (FloorState.Waiting or FloorState.TimedOut)) floors = null;
        }
        // The displayed first craft may include HQ ingredients. The worker also checks the entire
        // batch with ordinary inputs before spending anything. Neither check substitutes for the other.
        var pending = solving is { IsCompleted: false };
        var quality = pending
            ? WorkbenchQuality.Pending(Recipe, DateTime.UtcNow >= solveBy)
            : (assessed ??= WorkbenchQuality.Assess(Recipe, request?.TargetQuality, solving is { IsCompletedSuccessfully: true } ? solving.Result : null,
                CraftActions.ConditionMask(Recipe.RecipeId), shownFor.React, shownFor.Risk));
        Qualification = quality.ForStart(batch);
        if (Solver != null && !estimating) return;
        if (request == null || solving == null) { SolverNote = L($"Check your character on the Character page so the solver knows {Recipe.Job}'s stats."); return; }
        if (pending) { SolverNote = quality.Minimum.State == FloorState.TimedOut ? null : L("Working out the rotation…"); return; }
        if (!solving.IsCompletedSuccessfully)
        {
            var why = solving.Exception?.GetBaseException().Message ?? "";
            SolverNote = request.TargetQuality != 0 ? L($"No rotation for this recipe with {Recipe.Job}'s gear: {why}") : L("Raphael found no rotation, so each craft is finished with Basic Synthesis.");
            return;
        }
        SolverNote = null;
        var solution = solving.Result;
        var aims = request.TargetQuality != 0;
        if (Solver == null)
            estimating = shownFor.Hq && Recipe.CanHq && !Collectable && !Cosmic && quality.CanEstimateHq(solution.MaxQuality)
                && CraftActions.NormalConditions(Recipe.RecipeId);
        var chance = estimating ? core.Raphael.HqEstimateFor(request, solution, shownFor.React, enhancedGood)?.HqPercent : null;
        if (chance != null) estimating = false;
        else if (Solver != null) return;
        Solver = new SolverView(solution.Actions.Count, quality.Fixed.NormalQuality ?? solution.FinalQuality, solution.MaxQuality, aims,
            chance, quality.Fixed, quality.Expert);
    }

    /// <summary>The two hold the same counts of these items (both unread counts as the same).</summary>
    private static bool Same(IReadOnlyDictionary<uint, int>? a, IReadOnlyDictionary<uint, int>? b, IReadOnlySet<uint> items)
    {
        if (a == null || b == null) return a == b;
        foreach (var id in items)
            if (a.GetValueOrDefault(id) != b.GetValueOrDefault(id)) return false;
        return true;
    }
}
