using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Orders.Logic;
using Xunit;
using static Provenance.Tests.FakeCatalog;

namespace Provenance.Tests;

public class RestockOrderTests
{
    private static readonly FakeCatalog Catalog = new();

    private static Order Line(OrderMode mode, int quantity)
    {
        var order = new Order();
        order.Add(Bow, quantity, mode: mode);
        return order;
    }

    private static PlanLine Plan(OrderMode mode, int quantity, int stock, PlannerOptions? options = null)
        => Planner.Build(Line(mode, quantity), Catalog, new Dictionary<uint, int> { [Bow] = stock }, options ?? new PlannerOptions())[Bow]!;

    [Theory]
    [InlineData(0, 5)]
    [InlineData(3, 2)]
    [InlineData(5, 0)]
    [InlineData(9, 0)]
    public void Restock_asks_for_what_is_missing_to_hold_the_quantity(int stock, int remaining)
    {
        var line = Plan(OrderMode.RestockTo, 5, stock);
        Assert.Equal(remaining, line.Remaining);
        Assert.Equal(remaining, line.Crafts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(9)]
    public void Make_more_ignores_stock_as_before(int stock)
    {
        Assert.Equal(5, Plan(OrderMode.MakeMore, 5, stock).Remaining);
        Assert.Equal(5, Plan(OrderMode.MakeMore, 5, stock).Crafts);
    }

    [Fact]
    public void Make_more_still_follows_the_global_count_finished_items_setting()
    {
        Assert.Equal(2, Plan(OrderMode.MakeMore, 5, 3, new PlannerOptions { CountOwnedTargets = true }).Remaining);
    }

    [Fact]
    public void Restock_does_not_count_the_stock_twice_with_the_global_setting_on()
    {
        Assert.Equal(2, Plan(OrderMode.RestockTo, 5, 3, new PlannerOptions { CountOwnedTargets = true }).Remaining);
    }

    private static PlanLine Mixed(int makeMore, int restockTo, int stock, PlannerOptions? options = null)
    {
        var order = new Order();
        order.Add(Bow, makeMore, mode: OrderMode.MakeMore);
        order.Add(Bow, restockTo, mode: OrderMode.RestockTo);
        return Planner.Build(order, Catalog, new Dictionary<uint, int> { [Bow] = stock }, options ?? new PlannerOptions())[Bow]!;
    }

    [Theory]
    [InlineData(12, 10)]   // the restock share is covered by stock; make more still makes its 10
    [InlineData(3, 12)]    // 10 + (5 - 3)
    [InlineData(0, 15)]
    public void A_restock_line_takes_stock_only_off_its_own_share(int stock, int remaining)
    {
        var line = Mixed(10, 5, stock);
        Assert.Equal(remaining, line.Remaining);
        Assert.Equal(remaining, line.Crafts);
    }

    [Fact]
    public void Mixed_lines_count_the_stock_once_with_the_global_setting_on()
    {
        Assert.Equal(3, Mixed(10, 5, 12, new PlannerOptions { CountOwnedTargets = true }).Remaining);
    }

    [Fact]
    public void The_report_note_names_a_restock_line_and_leaves_make_more_as_before()
    {
        Assert.Equal(", restock to", new OrderLine(Bow, 4, mode: OrderMode.RestockTo).ModeNote());
        Assert.Equal("", new OrderLine(Bow, 4).ModeNote());
    }

    [Fact]
    public void Restock_counts_only_hq_stock_for_an_hq_line()
    {
        var options = new PlannerOptions { HqOwned = _ => 1 };
        Assert.Equal(4, Plan(OrderMode.RestockTo, 5, 9, options).Remaining);
    }

    [Fact]
    public void A_stocked_line_stays_on_the_plan_with_nothing_left_to_do()
    {
        var plan = Planner.Build(Line(OrderMode.RestockTo, 5), Catalog, new Dictionary<uint, int> { [Bow] = 7 }, new PlannerOptions());
        var line = plan[Bow]!;
        Assert.True(line.IsTarget);
        Assert.Equal(0, line.Remaining);
        Assert.Equal(5, line.FromStock);
        Assert.Empty(plan.CraftSteps);
    }

    [Fact]
    public void A_new_line_makes_more()
    {
        Assert.Equal(OrderMode.MakeMore, new OrderLine(Bow, 1).Mode);
    }

    [Fact]
    public void An_order_saved_before_the_mode_existed_loads_as_make_more()
    {
        var order = DalamudConfigJson.Read<Order>("""
            {"Name":"Old","Lines":[{"ItemId":1,"Quantity":7,"RecipeId":0,"Hq":true}]}
            """);
        Assert.Equal(OrderMode.MakeMore, Assert.Single(order.Lines).Mode);
        Assert.Equal(7, order.Lines[0].Quantity);
    }

    [Fact]
    public void The_mode_survives_a_save_and_load()
    {
        var order = new Order();
        order.Add(1, 4, mode: OrderMode.RestockTo);
        order.Add(2, 6);
        var loaded = DalamudConfigJson.Reload(order);
        Assert.Equal(OrderMode.RestockTo, loaded.Lines[0].Mode);
        Assert.Equal(OrderMode.MakeMore, loaded.Lines[1].Mode);
    }

    [Fact]
    public void Lines_of_different_modes_stay_apart_and_merging_keeps_the_mode()
    {
        var order = new Order();
        order.Add(1, 2);
        order.Add(1, 3, mode: OrderMode.RestockTo);
        Assert.Equal(2, order.Lines.Count);
        var merged = new Order();
        merged.Merge(order.Lines);
        Assert.Equal(new[] { OrderMode.MakeMore, OrderMode.RestockTo }, merged.Lines.Select(l => l.Mode));
    }

    [Fact]
    public void Favourites_keep_the_mode()
    {
        var order = new Order();
        order.Add(1, 4, mode: OrderMode.RestockTo);
        var copy = Favourites.CopyLines(order.Lines);
        Assert.Equal(OrderMode.RestockTo, copy[0].Mode);
        Assert.False(Favourites.SameLines(order.Lines, new[] { new OrderLine(1, 4) }));
    }

    [Fact]
    public void The_default_mode_is_not_written_so_older_readers_see_the_same_file()
    {
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(new OrderLine(1, 4));
        Assert.DoesNotContain("Mode", json);
        Assert.Contains("Mode", Newtonsoft.Json.JsonConvert.SerializeObject(new OrderLine(1, 4, mode: OrderMode.RestockTo)));
    }
}
