using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Modules.Workbench.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The Crafter page and the Cosmic crafting log: the page follows whichever log the player picked a recipe in last, and a
/// Cosmic recipe is crafted from the bags and the Cosmopouch while its mission is under way, always for full quality.
/// </summary>
public sealed class CosmicLogCraftsTests
{
    private const uint Container = 48233, Thread = 48234, Suit = 49001;

    /// <summary>Captain's Survey Suit as the owner's screenshot had it: one Cosmic Container a craft, an expert collectable.</summary>
    private static RecipeInfo SuitRecipe() => new(36001, Suit, Job.Weaver, 100, 0, 1, true, new[] { new Ingredient(Container, 1) }, CanHq: false);

    private static RecipeInfo TwoMaterials() => new(36002, Suit, Job.Weaver, 100, 0, 1, true,
        new[] { new Ingredient(Container, 2), new Ingredient(Thread, 3) }, CanHq: false);

    // ------------------------------------------------------------------ which log the page follows

    [Fact]
    public void The_selected_recipe_counts_while_either_log_is_open()
    {
        Assert.Equal(12u, CraftingLogs.Open(normalOpen: true, cosmicOpen: false, selected: 12));
        Assert.Equal(36001u, CraftingLogs.Open(normalOpen: false, cosmicOpen: true, selected: 36001));
        Assert.Equal(0u, CraftingLogs.Open(normalOpen: false, cosmicOpen: false, selected: 36001));
    }

    [Fact]
    public void The_page_follows_the_log_the_player_picked_in_last()
    {
        var follower = new CraftingLogFollower();
        // Acacia Lumber in the crafting log, then the Cosmic crafting log opens on the suit.
        Assert.Equal(5u, follower.Look(CraftingLogs.Open(true, false, 5), busy: false));
        Assert.Null(follower.Look(CraftingLogs.Open(false, false, 5), busy: false));
        Assert.Equal(36001u, follower.Look(CraftingLogs.Open(false, true, 36001), busy: false));
        // Back in the normal log on the lumber: that is the last pick now.
        Assert.Null(follower.Look(CraftingLogs.Open(false, false, 36001), busy: false));
        Assert.Equal(5u, follower.Look(CraftingLogs.Open(true, false, 5), busy: false));
    }

    // ------------------------------------------------------------------ what the bags allow

    [Fact]
    public void The_bags_and_the_pouch_allow_as_many_crafts_as_the_scarcest_material_covers()
    {
        var held = new Dictionary<uint, int> { [Container] = 9, [Thread] = 10 };

        Assert.Equal(999, CosmicLogCrafts.Most(SuitRecipe(), id => id == Container ? 999 : 0));
        Assert.Equal(3, CosmicLogCrafts.Most(TwoMaterials(), held.GetValueOrDefault));
        Assert.Equal(0, CosmicLogCrafts.Most(TwoMaterials(), _ => 1));
    }

    [Fact]
    public void Most_never_passes_the_limit()
        => Assert.Equal(BagCrafts.Limit, CosmicLogCrafts.Most(SuitRecipe(), _ => int.MaxValue));

    [Fact]
    public void What_the_bags_lack_for_the_crafts_asked_for_is_named()
    {
        var held = new Dictionary<uint, int> { [Container] = 9, [Thread] = 10 };

        var lacks = CosmicLogCrafts.Short(TwoMaterials(), 4, held.GetValueOrDefault);

        var shortfall = Assert.Single(lacks);
        Assert.Equal(Thread, shortfall.ItemId);
        Assert.Equal(2, shortfall.Missing);
        Assert.Empty(CosmicLogCrafts.Short(TwoMaterials(), 3, held.GetValueOrDefault));
    }

    [Fact]
    public void The_materials_show_per_craft_and_held_with_nothing_crafted_first()
    {
        var materials = CosmicLogCrafts.Materials(TwoMaterials(), id => id == Container ? 9 : 10);

        Assert.Equal(new[] { new BagMaterial(Container, 2, 9, 0), new BagMaterial(Thread, 3, 10, 0) }, materials.ToArray());
    }

    // ------------------------------------------------------------------ the mission

    [Fact]
    public void A_cosmic_recipe_crafts_only_while_its_own_mission_is_under_way()
    {
        Assert.NotNull(CosmicLogCrafts.MissionBlocker(0, [], 36001));
        Assert.NotNull(CosmicLogCrafts.MissionBlocker(1559, [36002, 36003], 36001));
        Assert.Null(CosmicLogCrafts.MissionBlocker(1559, [36000, 36001], 36001));
    }

    [Fact]
    public void A_mission_ending_says_something_different_from_one_never_taken()
        => Assert.NotEqual(CosmicLogCrafts.MissionBlocker(0, [], 1), CosmicLogCrafts.MissionBlocker(7, [2], 1));

    // ------------------------------------------------------------------ quality

    [Theory]
    [InlineData(22100, 2210)]
    [InlineData(6999, 699)]
    [InlineData(0, 0)]
    [InlineData(-1, 0)]
    public void A_crafted_collectable_has_a_tenth_of_its_quality_as_collectability(int quality, int collectability)
        => Assert.Equal(collectability, CosmicLogCrafts.Collectability(quality));
}
