using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class QuickSynthesisTests
{
    /// <summary>A level 90 crafter, a level 50 recipe crafted before, stats far above, NQ wanted, ten crafts, materials for all.</summary>
    private static readonly QuickSynthesisFacts FarAbove = new()
    {
        Enabled = true, WantsNoQuality = true, Cosmic = false, LiveRecipe = false, Expert = false,
        EquipmentIngredient = false, NeededHqLater = false,
        Sheet = new() { CanQuickSynth = true, Craftsmanship = 800, Control = 700, Suggested = 900, Collectable = false, CraftedBefore = true },
        JobLevel = 90, RecipeLevel = 50, Craftsmanship = 4000, Control = 3800,
        CraftsLeft = 10, NqBatches = 40, GearCondition = 100, RepairBelow = 20, Refused = false,
        BuffBatches = int.MaxValue,
    };

    [Fact]
    public void A_crafter_far_above_a_normal_quality_recipe_quick_synthesises_every_craft_left()
    {
        Assert.Equal(10, QuickSynthesis.Batch(FarAbove, out _));
    }

    public static TheoryData<string, QuickSynthesisFacts> Refusals => new()
    {
        { "setting off", FarAbove with { Enabled = false } },
        { "wants quality", FarAbove with { WantsNoQuality = false } },
        { "Cosmic mission", FarAbove with { Cosmic = true } },
        { "game adjusts the recipe", FarAbove with { LiveRecipe = true } },
        { "expert", FarAbove with { Expert = true } },
        { "collectable", FarAbove with { Sheet = FarAbove.Sheet with { Collectable = true } } },
        { "equipment ingredient", FarAbove with { EquipmentIngredient = true } },
        { "HQ needed later", FarAbove with { NeededHqLater = true } },
        { "sheet forbids", FarAbove with { Sheet = FarAbove.Sheet with { CanQuickSynth = false } } },
        { "never crafted", FarAbove with { Sheet = FarAbove.Sheet with { CraftedBefore = false } } },
        { "nine levels above", FarAbove with { JobLevel = 59 } },
        { "Craftsmanship below the sheet", FarAbove with { Craftsmanship = 799 } },
        { "Control below the sheet", FarAbove with { Control = 699 } },
        { "Craftsmanship below recommended", FarAbove with { Craftsmanship = 899 } },
        { "one craft left", FarAbove with { CraftsLeft = 1 } },
        { "NQ materials for one", FarAbove with { NqBatches = 1 } },
        { "refused earlier", FarAbove with { Refused = true } },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void Anything_short_of_clearly_safe_crafts_normally(string _, QuickSynthesisFacts facts)
    {
        Assert.Equal(0, QuickSynthesis.Batch(facts, out var why));
        Assert.NotEmpty(why);
    }

    [Theory]
    [InlineData(200, 500, 100, 20, 80)] // full gear: eighty crafts down to the repair line
    [InlineData(200, 12, 100, 20, 12)] // NQ materials for twelve
    [InlineData(200, 500, 30, 20, 10)] // gear wears twice as fast: one percent a craft down to the repair line
    [InlineData(200, 500, 30, 0, 25)] // repairs off: never below five percent
    [InlineData(200, 500, 21, 20, 0)] // the repair comes first
    [InlineData(200, 500, 100, 0, 30, 30)] // food or medicine for thirty more crafts: no craft runs without it
    public void A_batch_stops_at_the_NQ_materials_and_the_repair_line(int left, int nq, int condition, int repairBelow, int expected, int buff = int.MaxValue)
    {
        var facts = FarAbove with { CraftsLeft = left, NqBatches = nq, GearCondition = condition, RepairBelow = repairBelow, BuffBatches = buff };
        Assert.Equal(expected, QuickSynthesis.Batch(facts, out _));
    }

    [Fact]
    public void Exactly_ten_levels_above_with_the_recommended_craftsmanship_is_enough()
    {
        Assert.Equal(10, QuickSynthesis.Batch(FarAbove with { JobLevel = 60, Craftsmanship = 900, Control = 700 }, out _));
    }
}
