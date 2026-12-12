using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public class CraftStartTests
{
    private static readonly RaphaelRequest Plan = new(1, 100, 5400, 5100, 620, true, false, null);

    [Theory]
    [InlineData(11u, "recipe 1239, GSM")]
    [InlineData(0u, "recipe 1239, GSM")]
    [InlineData(9u, "expected GSM, equipped BSM")]
    public void Unconfirmed_synthesis_names_the_recipe_and_only_reports_an_observed_job_mismatch(uint actual, string expected)
    {
        var reason = CraftStartCheck.Unconfirmed("Electrum Alembic", 1239, 11, actual);
        Assert.Contains("Electrum Alembic", reason);
        Assert.Contains(expected, reason);
        Assert.Contains("selected ingredients", reason);
    }

    [Theory]
    [InlineData(5400, 5100, 620, true, 2, CraftStart.Click)]
    [InlineData(5399, 5100, 620, true, 0, CraftStart.CheckConsumables)]
    [InlineData(5400, 5099, 620, false, 0, CraftStart.Solve)]
    [InlineData(5400, 5100, 619, false, 1, CraftStart.Solve)]
    [InlineData(5400, 5100, 630, true, 2, CraftStart.Stop)]
    [InlineData(0, 0, 0, true, 0, CraftStart.Stop)]
    public void Check_the_solved_stats_at_each_click(int craftsmanship, int control, int cp, bool mayRenew, int replans, CraftStart expected)
        => Assert.Equal(expected, CraftStartCheck.Decide(Plan, [craftsmanship, control, cp], mayRenew, replans));

    [Fact]
    public void Repeating_a_recipe_replaces_the_quality_used_up_by_the_previous_craft()
    {
        Assert.Equal(IngredientPick.SwapToHq, CraftStartCheck.Pick(1, (1, 0), (0, 2), hqFirst: false));
        Assert.Equal(IngredientPick.SwapToNq, CraftStartCheck.Pick(1, (0, 1), (2, 0), hqFirst: true));
        Assert.Equal(IngredientPick.Ready, CraftStartCheck.Pick(1, (1, 0), (2, 0), hqFirst: true));
    }

    [Fact]
    public void Fill_a_mixed_slot_with_the_preferred_quality_then_the_remaining_stock()
    {
        Assert.Equal(IngredientPick.Nq, CraftStartCheck.Pick(3, (0, 0), (1, 2), hqFirst: false));
        Assert.Equal(IngredientPick.Hq, CraftStartCheck.Pick(3, (1, 0), (1, 2), hqFirst: false));
        Assert.Equal(IngredientPick.Hq, CraftStartCheck.Pick(3, (0, 0), (1, 2), hqFirst: true));
        Assert.Equal(IngredientPick.Nq, CraftStartCheck.Pick(3, (0, 2), (1, 2), hqFirst: true));
        Assert.Equal(IngredientPick.Ready, CraftStartCheck.Pick(3, (1, 2), (1, 2), hqFirst: true));
    }

    [Fact]
    public void An_optional_upgrade_can_be_skipped_but_a_reserved_copy_must_be_replaced()
    {
        Assert.Equal(IngredientPick.Ready, CraftStartCheck.Pick(2, (2, 0), (2, 1), hqFirst: false));
        Assert.Equal(IngredientPick.UpgradeHq, CraftStartCheck.Pick(2, (2, 0), (2, 1), hqFirst: true));
        Assert.Equal(IngredientPick.SwapToHq, CraftStartCheck.Pick(2, (2, 0), (1, 1), hqFirst: true));
        Assert.Equal(IngredientPick.SwapToNq, CraftStartCheck.Pick(2, (0, 2), (1, 1), hqFirst: true));
        Assert.Equal(IngredientPick.Ready, CraftStartCheck.Pick(2, (1, 1), (1, 1), hqFirst: true));
    }

    [Fact]
    public void Failed_optional_upgrades_cannot_spend_the_attempts_to_fix_an_unavailable_selection()
    {
        var swaps = new IngredientSwaps();
        var optional = CraftStartCheck.Pick(1, (1, 0), (1, 1), hqFirst: true);
        for (var i = 0; i < 20; i++) Assert.True(swaps.TrySpend(optional));
        Assert.False(swaps.TrySpend(optional));
        var required = CraftStartCheck.Pick(1, (1, 0), (0, 1), hqFirst: false);
        for (var i = 0; i < 20; i++) Assert.True(swaps.TrySpend(required));
        Assert.False(swaps.TrySpend(required));
        Assert.True(swaps.TrySpend(CraftStartCheck.Pick(1, (0, 0), (1, 0), hqFirst: false)));
    }

    [Fact]
    public void Recheck_the_selected_quality_after_a_delayed_synthesis_click()
    {
        Assert.True(CraftStartCheck.IngredientsFit(1, (0, 1), (0, 1)));
        Assert.False(CraftStartCheck.IngredientsFit(1, (1, 0), (0, 1))); // The protected normal-quality copy was selected instead.
        Assert.False(CraftStartCheck.IngredientsFit(1, (0, 1), (0, 0))); // The last safe HQ copy left the bag.
        Assert.False(CraftStartCheck.IngredientsFit(2, (0, 1), (1, 1)));
    }

    [Fact]
    public void Basic_synthesis_without_a_solved_rotation_does_not_need_a_buff()
        => Assert.Equal(CraftStart.Click, CraftStartCheck.Decide(null, [5300, 5000, 600], true, 2));

    [Fact]
    public void A_selected_effect_that_will_expire_during_the_craft_is_checked_even_if_stats_still_match()
    {
        Assert.Equal(CraftStart.CheckConsumables, CraftStartCheck.Decide(Plan, [5400, 5100, 620], true, 0, servingDue: true));
        Assert.Equal(CraftStart.Stop, CraftStartCheck.Decide(Plan, [5400, 5100, 620], true, 2, servingDue: true));
    }
}
