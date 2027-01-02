using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Provenance.Modules.Workbench.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class ForecastIngredientsTests
{
    private static readonly RecipeInfo Recipe = new(250, 199, Job.Alchemist, 86, 0, 1, false,
        [new(101, 2), new(102, 3), new(2, 5), new(103, 1), new(104, 3), new(15, 2)]);

    private static readonly ForecastMaterial A = new(101, 2, 1, 1, true);
    private static readonly ForecastMaterial B = new(102, 3, 3, 0, false);
    private static readonly ForecastMaterial C = new(103, 1, 1, 0, true);
    private static readonly ForecastMaterial D = new(104, 3, 0, 3, true);

    [Fact]
    public void Raphael_gets_the_selected_HQ_amounts_in_sheet_order_including_zeroes()
    {
        var selected = ForecastHqSelection.Read(Recipe, 250, 199, 6, [D, B, C, A]);
        Assert.Equal(new[] { 1, 0, 3 }, selected);
        var request = new RaphaelRequest(250, 100, 5500, 5100, 700, true, false, null, selected);
        Assert.Contains("--hq-ingredients 1 0 3", RaphaelCli.Options(request));
    }

    [Fact]
    public void Confirmed_NQ_keeps_zeroes_and_no_HQ_capable_materials_is_empty()
    {
        Assert.Equal(new[] { 0, 0, 0 }, ForecastHqSelection.Read(Recipe, 250, 199, 6,
            [A with { Nq = 2, Hq = 0 }, B, C, D with { Nq = 3, Hq = 0 }]));

        var noHq = Recipe with { Ingredients = [new(102, 3), new(2, 1)] };
        Assert.Equal(System.Array.Empty<int>(), ForecastHqSelection.Read(noHq, 250, 199, 6, [B]));
    }

    [Fact]
    public void A_different_log_recipe_result_or_job_cannot_supply_HQ()
    {
        Assert.Null(ForecastHqSelection.Read(Recipe, 251, 199, 6, [A, B, C, D]));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 200, 6, [A, B, C, D]));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 7, [A, B, C, D]));
    }

    [Fact]
    public void Partial_overfilled_or_impossible_counts_are_unknown_even_for_an_NQ_only_ingredient()
    {
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, [A with { Nq = 0 }, B, C, D]));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, [A with { Hq = 2 }, B, C, D]));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, [A, B with { Nq = 0 }, C, D]));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, [A, B with { Nq = 2, Hq = 1 }, C, D]));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, [A, B, C with { Nq = 2, Hq = -1 }, D]));
    }

    [Fact]
    public void Missing_extra_duplicate_or_changed_materials_are_unknown()
    {
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, []));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, [A, B, C]));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, [A, B, C, D, A with { ItemId = 105 }]));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, [A, B, C, D, A]));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, [A, B, C, C]));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, [A with { Amount = 3, Nq = 2 }, B, C, D]));

        var duplicate = Recipe with { Ingredients = [new(101, 2), new(101, 2)] };
        Assert.Null(ForecastHqSelection.Read(duplicate, 250, 199, 6, [A]));
        Assert.Null(ForecastHqSelection.Read(duplicate, 250, 199, 6, [A, A]));
    }

    [Fact]
    public void Empty_notebook_rows_must_have_no_leftover_counts()
    {
        Assert.Equal(new[] { 1, 0, 3 }, ForecastHqSelection.Read(Recipe, 250, 199, 6, [A, default, B, D, C, default]));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, [A, B, C, D, new(0, 1, 0, 0, false), default]));
        Assert.Null(ForecastHqSelection.Read(Recipe, 250, 199, 6, [A, B, C, D, default, new(0, 0, 0, 1, false)]));
    }

    [Fact]
    public void All_six_materials_and_both_crystals_fit_without_truncating_the_HQ_list()
    {
        var full = Recipe with
        {
            Ingredients = [new(101, 2), new(102, 3), new(103, 1), new(104, 3), new(105, 4), new(106, 5), new(2, 1), new(3, 5)]
        };
        var e = new ForecastMaterial(105, 4, 2, 2, true);
        var f = new ForecastMaterial(106, 5, 0, 5, true);
        var b = B with { CanBeHq = true };
        Assert.Equal(new[] { 1, 0, 0, 3, 2, 5 }, ForecastHqSelection.Read(full, 250, 199, 6, [f, A, b, C, e, D]));
        Assert.Null(ForecastHqSelection.Read(full, 250, 199, 6, [A, b, C, D, e, f, default]));
    }
}
