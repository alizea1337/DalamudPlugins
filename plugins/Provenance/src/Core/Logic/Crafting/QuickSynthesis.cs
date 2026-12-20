using System;

namespace Provenance.Core.Logic.Crafting;

/// <summary>What decides whether a queued craft may use the game's Quick Synthesis (read from the game and the run).</summary>
/// <param name="Enabled">The player's setting (Settings, Crafting).</param>
/// <param name="WantsNoQuality">The craft aims for no quality: not HQ, no collectability, no strict HQ.</param>
/// <param name="EquipmentIngredient">The recipe takes a piece of equipment as an ingredient (the run picks it by hand).</param>
/// <param name="NeededHqLater">A queued recipe that aims for HQ takes this item as an ingredient.</param>
/// <param name="CanQuickSynth">The Recipe sheet allows Quick Synthesis (expert and current endgame recipes don't).</param>
/// <param name="CraftedBefore">The recipe was crafted once before (the game's own rule; it also means the log already has it).</param>
/// <param name="QuickCraftsmanship">The Recipe sheet's Craftsmanship for Quick Synthesis.</param>
/// <param name="QuickControl">The Recipe sheet's Control for Quick Synthesis.</param>
/// <param name="SuggestedCraftsmanship">The recipe's recommended Craftsmanship: below it a quick synthesis can fail and lose the materials.</param>
/// <param name="NqBatches">Crafts the free NQ materials in the bags cover (HQ ones are never put in).</param>
/// <param name="GearCondition">The lowest condition of the equipped gear, in percent.</param>
/// <param name="RepairBelow">The repair setting, in percent (0: repairing is off).</param>
/// <param name="Refused">Quick Synthesis didn't start for this recipe earlier in the run.</param>
/// <param name="BuffBatches">
/// Crafts the food or medicine in effect lasts for (the stats were read with it); <see cref="int.MaxValue"/> with none.
/// </param>
public readonly record struct QuickSynthesisFacts(
    bool Enabled, bool WantsNoQuality, bool Cosmic, bool LiveRecipe, bool Expert, bool Collectable,
    bool EquipmentIngredient, bool NeededHqLater, bool CanQuickSynth, bool CraftedBefore,
    int JobLevel, int RecipeLevel, int Craftsmanship, int Control, int QuickCraftsmanship, int QuickControl,
    int SuggestedCraftsmanship, int CraftsLeft, int NqBatches, int GearCondition, int RepairBelow, bool Refused,
    int BuffBatches = int.MaxValue);

/// <summary>
/// Whether a queued craft uses Quick Synthesis instead of a rotation, and how many in one go. Only when it is clearly safe:
/// the craft wants no quality, the game allows it, the crafter is <see cref="LevelGap"/> levels or more above the recipe and
/// has at least the recommended Craftsmanship (so no quick synthesis fails), and at least <see cref="MinBatch"/> crafts are
/// left that NQ materials cover.
/// </summary>
public static class QuickSynthesis
{
    /// <summary>Levels the crafter must be above the recipe.</summary>
    public const int LevelGap = 10;
    /// <summary>The most one batch takes (the game's count dialog stops at 99).</summary>
    public const int MaxBatch = 99;
    /// <summary>Fewer crafts than this aren't worth the dialog: a normal craft is as quick.</summary>
    public const int MinBatch = 2;

    /// <summary>The crafts to quick synthesise now; 0 for a normal craft, with the reason (English, for the debug log).</summary>
    public static int Batch(in QuickSynthesisFacts f, out string why)
    {
        why = Refusal(f) ?? "";
        if (why.Length > 0) return 0;
        var gear = Math.Max(0, f.GearCondition - Math.Max(f.RepairBelow, LowestCondition));
        var batch = Math.Min(Math.Min(Math.Min(MaxBatch, gear), f.BuffBatches), Math.Min(f.CraftsLeft, f.NqBatches));
        if (batch < MinBatch) why = $"{f.CraftsLeft} craft(s) left, NQ materials for {f.NqBatches}, gear at {f.GearCondition}%, buffs for {f.BuffBatches}";
        return batch < MinBatch ? 0 : batch;
    }

    /// <summary>
    /// Gear wears twice as fast in Quick Synthesis; a batch counts one percent of condition a craft (more than it takes) and
    /// stops at the repair setting, or at this when repairing is off.
    /// </summary>
    private const int LowestCondition = 5;

    private static string? Refusal(in QuickSynthesisFacts f)
    {
        if (!f.Enabled) return "setting off";
        if (!f.WantsNoQuality) return "the craft aims for quality";
        if (f.Cosmic || f.LiveRecipe) return "a mission or quest recipe";
        if (f.Expert || f.Collectable) return "an expert recipe or a collectable";
        if (f.EquipmentIngredient) return "the recipe takes a piece of equipment";
        if (f.NeededHqLater) return "a queued HQ craft takes this item";
        if (!f.CanQuickSynth) return "the game doesn't allow Quick Synthesis for this recipe";
        if (!f.CraftedBefore) return "never crafted before";
        if (f.Refused) return "Quick Synthesis didn't start for this recipe earlier";
        if (f.JobLevel < f.RecipeLevel + LevelGap) return $"level {f.JobLevel}, recipe level {f.RecipeLevel}: fewer than {LevelGap} levels above";
        if (f.Craftsmanship < Math.Max(f.QuickCraftsmanship, f.SuggestedCraftsmanship) || f.Control < f.QuickControl)
            return $"stats {f.Craftsmanship}/{f.Control} below {Math.Max(f.QuickCraftsmanship, f.SuggestedCraftsmanship)}/{f.QuickControl}";
        return null;
    }
}
