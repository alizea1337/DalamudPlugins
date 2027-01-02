using System;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using ECommons;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Workers;
using static Provenance.Core.Logic.Crafting.CraftAdviceReason;

namespace Provenance.Core.Game;

/// <summary>Read-only on the framework thread. An open manual or trial synthesis owns one prediction.</summary>
internal sealed unsafe class CraftAdviceWatch(uint recipeId, RaphaelSolution solution, int conditionMask, RaphaelRequest request)
{
    private CraftAdviceSession? session;
    private bool openingChecked;
    private DateTime? unavailableSince;

    internal CraftAdvice Update(CoreContext core, bool enabled)
    {
        if (!enabled) return Reset(Disabled);
        if (!Services.Framework.IsInFrameworkUpdateThread) return Reset(Unavailable);
        if (core.Activities.AnyActive) return Reset(Activity);
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || GameState.AreaLoads.Loading
            || Services.Condition[ConditionFlag.LoggingOut] || Services.GameGui.GameUiHidden
            || Services.Objects.LocalPlayer is not { IsDead: false } player)
            return Reset(Unavailable);
        if (!GenericHelpers.TryGetAddonByName<AtkUnitBase>("Synthesis", out var synth) || synth == null || !synth->IsVisible)
            return Reset(Waiting);

        if (recipeId == 0 || request.RecipeId != recipeId || core.Plans.Catalog?.Recipe(recipeId) is not { } recipe
            || solution.Sim == null)
            return Reset(Unsupported);
        session ??= new(recipe, solution, conditionMask, request, CraftActions.EnhancedGood());
        var now = DateTime.UtcNow;
        var manager = ActionManager.Instance();
        if (manager == null || !GenericHelpers.IsAddonReady(synth) || manager->ActionQueued || manager->AnimationLock > 0
            || Services.Condition[ConditionFlag.ExecutingCraftingAction])
            return session.WaitForAction(now);

        var active = Crafter.ActiveRecipe();
        if (active == 0) return session.WaitForAction(now);
        if (active != recipeId) return session.Stop(WrongRecipe);
        var step = SynthesisStep.Read(synth);
        if (step < 1) return session.Stop(Unavailable);
        if (!openingChecked)
        {
            if (step != 1) return session.Stop(FirstStep);
            var addon = (AddonSynthesis*)synth;
            var progress = Crafter.Number(addon->MaxProgress);
            var quality = Crafter.Number(addon->MaxQuality);
            var durability = Crafter.Number(addon->StartingDurability);
            if (progress <= 0 || quality <= 0 || durability <= 0) return session.WaitForAction(now);
            if (!CraftGoal.MatchesWindow(solution, progress, quality, durability)
                || CraftActions.ConditionMask(recipeId) != conditionMask)
                return session.Stop(Mismatch);
            openingChecked = true;
        }

        if (player.StatusList.Any(s => s.StatusId == Crafter.MaterialMiracleStatus)) return session.Stop(Unsupported);
        var stats = GameState.LiveStats(Discipline.Hand);
        var frame = new CraftAdviceFrame(active, step, Crafter.ReadStep(synth), player.ClassJob.RowId,
            player.Level, stats[0], stats[1], (int)player.MaxCp);
        var advice = session.Observe(frame, now);
        if (advice.Reason != Ready) return advice;

        // A step can be readable before the game accepts its action, particularly while sitting down.
        var (type, id) = CraftActions.For(advice.RaphaelId, frame.Job);
        if (id == 0 || manager->GetActionStatus(type, id) != 0)
        {
            unavailableSince ??= now;
            return now - unavailableSince >= TimeSpan.FromSeconds(6) ? session.Stop(Unavailable) : new(Busy);
        }
        unavailableSince = null;
        return advice;
    }

    private CraftAdvice Reset(CraftAdviceReason reason)
    {
        session = null;
        openingChecked = false;
        unavailableSince = null;
        return new(reason);
    }
}
