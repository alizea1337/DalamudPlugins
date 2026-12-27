using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Rotations that add no quality, for a part that goes into a later recipe's equipment slot and the parts made for it: the
/// game's picker never takes an HQ piece for the player (GearIngredient). 2026-12-20 report: a level 100 Armorer's one-step
/// fastest rotation for Mythril Elmo was Delicate Synthesis (quality 1855 of 1400), the Elmo turned out HQ and Reinforced
/// Mythril Elmo waited for the player to choose it.
/// </summary>
public class CraftWithoutQualityTests
{
    // Level 100, a low recipe: Delicate Synthesis (150 %) finishes it in one step.
    private static readonly SimSettings LowRecipe = new(660, 70, 400, 1400, 300, 280, 100);
    private static readonly uint Delicate = RaphaelSim.Id(SimAction.DelicateSynthesis);
    private static readonly uint Careful = RaphaelSim.Id(SimAction.CarefulSynthesis);
    private static readonly uint MuscleMemory = RaphaelSim.Id(SimAction.MuscleMemory);
    private static readonly uint WasteNot = RaphaelSim.Id(SimAction.WasteNot);
    private static readonly uint Veneration = RaphaelSim.Id(SimAction.Veneration);

    [Fact]
    public void A_one_step_Delicate_Synthesis_becomes_a_progress_only_step_that_still_finishes()
    {
        var fastest = new RaphaelSolution([Delicate], 1855, 1400, 0, LowRecipe);

        var plain = CraftWithoutQuality.WithoutQuality(fastest);

        Assert.NotNull(plain);
        Assert.Equal([Careful], plain.Actions);
        Assert.Equal(0, plain.FinalQuality);
    }

    [Fact]
    public void A_stand_in_that_finishes_early_ends_the_rotation_there()
    {
        // Two Delicate Synthesis (450 each) for 500 progress; one Careful Synthesis (540) is enough.
        var longer = new RaphaelSolution([Delicate, Delicate], 3000, 1400, 0, LowRecipe with { MaxProgress = 500 });

        var plain = CraftWithoutQuality.WithoutQuality(longer);

        Assert.NotNull(plain);
        Assert.Equal([Careful], plain.Actions);
    }

    [Fact]
    public void A_swap_that_finishes_at_a_later_step_drops_the_steps_after_it()
    {
        // Level 90: Delicate 300, Careful 540. Delicate, Careful, Careful finishes at the third step (1380 of 870);
        // with the swap, two Careful Synthesis already reach 1080.
        var level90 = new SimSettings(660, 70, 870, 1400, 300, 280, 90);
        var rotation = new RaphaelSolution([Delicate, Careful, Careful], 1000, 1400, 0, level90);

        var plain = CraftWithoutQuality.WithoutQuality(rotation);

        Assert.NotNull(plain);
        Assert.Equal([Careful, Careful], plain.Actions);
    }

    [Fact]
    public void Buffs_before_Delicate_Synthesis_stay_and_carry_the_stand_in_at_a_level_between_82_and_93()
    {
        // Level 85, base progress 100: Muscle Memory 300, then Delicate with Muscle Memory and Veneration 250 (550 of 500);
        // Careful with the same buffs is 450.
        var level85 = new SimSettings(400, 70, 500, 1400, 100, 280, 85);
        var rotation = new RaphaelSolution([MuscleMemory, WasteNot, Veneration, Delicate], 400, 1400, 0, level85);

        var plain = CraftWithoutQuality.WithoutQuality(rotation);

        Assert.NotNull(plain);
        Assert.Equal([MuscleMemory, WasteNot, Veneration, Careful], plain.Actions);
        Assert.Equal(0, plain.FinalQuality);
    }

    [Fact]
    public void A_re_plan_mid_craft_swaps_Delicate_Synthesis_from_the_state_it_starts_at()
    {
        // 540 progress after a Careful Synthesis; the re-plan's Delicate Synthesis (450) would finish 900, so does Careful.
        var recipe = LowRecipe with { MaxProgress = 900 };
        var from = RaphaelSim.Play(recipe, SimState.Start(recipe), [SimAction.CarefulSynthesis])!.Value;

        Assert.Equal([Careful], CraftWithoutQuality.TailWithoutQuality(recipe, from, [Delicate]));
    }

    [Fact]
    public void A_re_plan_that_adds_quality_another_way_or_has_no_Delicate_Synthesis_is_left_alone()
    {
        var recipe = LowRecipe with { MaxProgress = 900 };
        var from = RaphaelSim.Play(recipe, SimState.Start(recipe), [SimAction.CarefulSynthesis])!.Value;

        Assert.Null(CraftWithoutQuality.TailWithoutQuality(recipe, from, [RaphaelSim.Id(SimAction.BasicTouch), Delicate]));
        Assert.Null(CraftWithoutQuality.TailWithoutQuality(recipe, from, [Careful]));
    }

    [Fact]
    public void A_rotation_without_quality_steps_or_one_the_simulator_cannot_follow_is_left_alone()
    {
        var careful = new RaphaelSolution([Careful], 0, 1400, 0, LowRecipe);
        var touched = new RaphaelSolution([RaphaelSim.Id(SimAction.BasicTouch), Delicate], 2000, 1400, 0, LowRecipe);
        var unknown = new RaphaelSolution([Delicate], 1855, 1400, 0, Sim: null);

        Assert.Null(CraftWithoutQuality.WithoutQuality(careful));
        Assert.Null(CraftWithoutQuality.WithoutQuality(touched));
        Assert.Null(CraftWithoutQuality.WithoutQuality(unknown));
    }

    private const uint Ore = 1, Ingot = 2, Rivets = 3, Elmo = 4, Leather = 5, Reinforced = 6, Vambraces = 7;

    private static RecipeInfo Recipe(uint item, params uint[] ingredients)
        => new(100 + item, item, Job.Armorer, 30, 0, 1, false, ingredients.Length == 0 ? [] : [.. System.Array.ConvertAll(ingredients, i => new Ingredient(i, 1))]);

    [Fact]
    public void The_part_for_an_equipment_slot_and_every_queued_part_below_it_get_no_quality()
    {
        // Reinforced Mythril Elmo takes the Elmo in its equipment slot; the Elmo takes ingots and rivets, the rivets ingots.
        // Vambraces use ingots too but take no equipment; leather goes into the Reinforced Elmo beside the slot.
        List<RecipeInfo> queued = [Recipe(Ingot, Ore), Recipe(Rivets, Ingot), Recipe(Leather), Recipe(Elmo, Ingot, Rivets),
            Recipe(Vambraces, Ingot), Recipe(Reinforced, Elmo, Leather)];

        var parts = CraftWithoutQuality.PartsWithoutQuality(queued, r => r.ItemId == Reinforced ? Elmo : 0);

        Assert.Equal(new HashSet<uint> { Elmo, Rivets, Ingot }, parts);
    }

    [Fact]
    public void An_equipment_part_that_is_not_crafted_in_the_queue_marks_nothing()
    {
        List<RecipeInfo> queued = [Recipe(Leather), Recipe(Reinforced, Elmo, Leather)];

        Assert.Empty(CraftWithoutQuality.PartsWithoutQuality(queued, r => r.ItemId == Reinforced ? Elmo : 0));
    }

    [Fact]
    public void An_item_another_recipe_of_the_log_takes_as_equipment_gets_no_quality_although_that_recipe_is_not_queued_yet()
    {
        // 0.59.0 report: Goathorn Staff was a Crafting Log entry of its own, made HQ; Toothed Goathorn Staff, three batches later,
        // then waited for the player to choose it and was left out.
        List<RecipeInfo> queued = [Recipe(Ingot, Ore), Recipe(Leather), Recipe(Elmo, Ingot)];

        var parts = CraftWithoutQuality.PartsWithoutQuality(queued, _ => 0, laterEquipment: new HashSet<uint> { Elmo, Vambraces });

        Assert.Equal(new HashSet<uint> { Elmo, Ingot }, parts);
    }
}
