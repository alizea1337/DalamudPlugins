using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Crafting;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Workbench.Game;

/// <summary>One selected recipe. Take no supplies from inventory and never change job or the open log.</summary>
internal sealed record CraftForecastSnapshot(RecipeInfo Recipe, string Name, RaphaelRequest Request, int Mask,
    bool SavedGear, bool EnhancedGood, bool Miracle, bool Cosmic, bool IngredientsKnown)
{
    internal static CraftForecastSnapshot? Read(CoreContext core, uint recipeId, out string? issue)
    {
        issue = L("Select a recipe in the Crafting Log and open the simulator again.");
        if (!Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded
            || Services.Objects.LocalPlayer == null || GameState.AreaLoads.Loading || core.Plans.Catalog is not { } catalog
            || (catalog.Recipe(recipeId) ?? catalog.CosmicRecipe(recipeId)) is not { } recipe) return null;

        var job = recipe.Job.ClassJobId();
        var level = GameState.JobLevel(job);
        var savedGear = GameState.CurrentJob != job;
        var saved = core.Plans.Profile?.Job(job);
        issue = L($"Equip your {recipe.Job} gear or run a character check to get current stats.");
        if (level <= 0 || savedGear && !JobStats.CanForecast(saved, job, level)) return null;
        var stats = savedGear ? saved!.Stats : GameState.LiveStats(Discipline.Hand);
        if (stats is not [> 0, > 0, > 0]) return null;

        var mask = CraftActions.ConditionMask(recipeId);
        issue = L("There are no condition estimates for this recipe.");
        if (!CraftForecastConditions.Supports(mask)) return null;

        var cosmic = catalog.Recipe(recipeId) == null;
        var actions = cosmic ? CraftingLog.ActionsFor(CraftingLog.ActiveMission, recipeId) : default;
        var steady = actions.SteadyHand == 0 ? 0
            : CosmicCraftActions.Remaining(actions.SteadyHand, core.SteadyHand.Balance.Left(actions.SteadyHand));
        var miracle = actions.MaterialMiracle > 0 && DutyActions.Charges(CosmicCraftActions.MiracleId) > 0;
        var manipulation = catalog.ManipulationQuest.TryGetValue(job, out var quest) && QuestManager.IsQuestComplete(quest);
        var specialist = !cosmic && core.Config.Crafting.UseSpecialistActions && GameState.Delineations >= 2
            && (savedGear ? saved!.Specialist : GameState.SpecialistEquipped());
        var enhanced = savedGear ? CraftActions.EnhancedGood(saved) : CraftActions.EnhancedGood();
        var ingredients = cosmic ? null : ForecastIngredients.SelectedHq(recipe);
        var request = new RaphaelRequest(recipeId, level, stats[0], stats[1], stats[2], manipulation,
            specialist, null, ingredients, steady);
        issue = null;
        return new(recipe, catalog.ItemName(recipe.ItemId), request, mask, savedGear, enhanced, miracle, cosmic, cosmic || ingredients != null);
    }
}
