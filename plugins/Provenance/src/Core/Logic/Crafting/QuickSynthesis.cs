using System;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// What decides whether a queued craft may use the game's Quick Synthesis (read from the game and the run). Every value is
/// set by name, so two of its many flags or numbers can't be swapped unseen.
/// </summary>
public readonly record struct QuickSynthesisFacts
{
    /// <summary>The player's setting (Settings, Crafting).</summary>
    public required bool Enabled { get; init; }
    /// <summary>The craft aims for no quality: not HQ, no collectability, no strict HQ.</summary>
    public required bool WantsNoQuality { get; init; }
    public required bool Cosmic { get; init; }
    public required bool LiveRecipe { get; init; }
    public required bool Expert { get; init; }
    /// <summary>The recipe takes a piece of equipment as an ingredient (the run picks it by hand).</summary>
    public required bool EquipmentIngredient { get; init; }
    /// <summary>A queued recipe that aims for HQ takes this item as an ingredient.</summary>
    public required bool NeededHqLater { get; init; }
    /// <summary>The game's side: the Recipe sheet's Quick Synthesis columns, collectable or not, crafted before or not.</summary>
    public required QuickSynthesisSheet Sheet { get; init; }
    public required int JobLevel { get; init; }
    public required int RecipeLevel { get; init; }
    public required int Craftsmanship { get; init; }
    public required int Control { get; init; }
    public required int CraftsLeft { get; init; }
    /// <summary>Crafts the free NQ materials in the bags cover (HQ ones are never put in).</summary>
    public required int NqBatches { get; init; }
    /// <summary>The lowest condition of the equipped gear, in percent.</summary>
    public required int GearCondition { get; init; }
    /// <summary>The repair setting, in percent (0: repairing is off).</summary>
    public required int RepairBelow { get; init; }
    /// <summary>Quick Synthesis didn't start for this recipe earlier in the run.</summary>
    public required bool Refused { get; init; }
    /// <summary>
    /// Crafts the food or medicine in effect lasts for (the stats were read with it); <see cref="int.MaxValue"/> with none.
    /// </summary>
    public required int BuffBatches { get; init; }
}

/// <summary>The Recipe sheet's side of <see cref="QuickSynthesisFacts"/>, as the game has it for one recipe (default: no such recipe).</summary>
public readonly record struct QuickSynthesisSheet
{
    /// <summary>The Recipe sheet allows Quick Synthesis (expert and current endgame recipes don't).</summary>
    public required bool CanQuickSynth { get; init; }
    /// <summary>The Recipe sheet's Craftsmanship for Quick Synthesis.</summary>
    public required int Craftsmanship { get; init; }
    /// <summary>The Recipe sheet's Control for Quick Synthesis.</summary>
    public required int Control { get; init; }
    /// <summary>The recipe's recommended Craftsmanship: below it a quick synthesis can fail and lose the materials.</summary>
    public required int Suggested { get; init; }
    public required bool Collectable { get; init; }
    /// <summary>The recipe was crafted once before (the game's own rule; it also means the log already has it).</summary>
    public required bool CraftedBefore { get; init; }
}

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
        if (f.Expert || f.Sheet.Collectable) return "an expert recipe or a collectable";
        if (f.EquipmentIngredient) return "the recipe takes a piece of equipment";
        if (f.NeededHqLater) return "a queued HQ craft takes this item";
        if (!f.Sheet.CanQuickSynth) return "the game doesn't allow Quick Synthesis for this recipe";
        if (!f.Sheet.CraftedBefore) return "never crafted before";
        if (f.Refused) return "Quick Synthesis didn't start for this recipe earlier";
        if (f.JobLevel < f.RecipeLevel + LevelGap) return $"level {f.JobLevel}, recipe level {f.RecipeLevel}: fewer than {LevelGap} levels above";
        if (f.Craftsmanship < Math.Max(f.Sheet.Craftsmanship, f.Sheet.Suggested) || f.Control < f.Sheet.Control)
            return $"stats {f.Craftsmanship}/{f.Control} below {Math.Max(f.Sheet.Craftsmanship, f.Sheet.Suggested)}/{f.Sheet.Control}";
        return null;
    }
}
