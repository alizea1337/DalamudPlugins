using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Orders;
using Provenance.Modules.Orders.Logic;
using Xunit;

namespace Provenance.Tests;

public class FavouritesTests
{
    private static readonly Dictionary<uint, string> Names = new() { [1] = "Caramel Popcorn", [2] = "Sungilt Aethersand", [3] = "Flint Corn" };

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    public void Only_a_successful_running_player_order_continues(bool running, bool hosted, bool failed, bool expected)
    {
        var queue = new OrderQueue();
        queue.Add(Favourites.OfItem(9, 3, 42, true, "Tools", DateTime.UnixEpoch));
        Assert.Equal(expected, queue.ShouldContinue(running, hosted, failed));
    }

    [Fact]
    public void Outside_income_cannot_refill_the_queue_or_double_charge_the_same_purchase()
    {
        var limits = new OrderRunLimits();
        var now = DateTime.UnixEpoch;
        limits.Start(false, now, 10_000, vendorLimit: 1000);
        limits.Vendors.Order(12, 0, 4, 200, now);
        Assert.Equal(200L, limits.GilLeft(1000, 10_000));
        limits.Vendors.Read(4, now.AddSeconds(1));
        Assert.Equal(200L, limits.GilLeft(1000, 9200));
        limits.Start(true, now.AddMinutes(1), 9700, vendorLimit: 2000);
        Assert.Equal(200L, limits.GilLeft(2000, 9700));
        Assert.Equal(100L, limits.GilLeft(1000, 9100));
        limits.Start(false, now.AddMinutes(2), 9700, vendorLimit: 2000);
        Assert.Equal(2000L, limits.GilLeft(2000, 9700));
    }

    [Fact]
    public void Queued_orders_share_the_first_orders_clock_spending_and_knockouts()
    {
        var limits = new OrderRunLimits();
        var now = DateTime.UnixEpoch;
        limits.Start(false, now, 1000);
        limits.KnockOut();
        limits.Start(true, now.AddMinutes(4), 960);
        Assert.Equal(60, limits.GilLeft(100, 960));
        Assert.Equal(1, limits.KnockOuts);
        Assert.False(limits.Expired(5, now.AddMinutes(4)));
        Assert.True(limits.Expired(5, now.AddMinutes(5)));
        limits.Start(false, now.AddMinutes(6), 960);
        Assert.Equal(100, limits.GilLeft(100, 960));
        Assert.Equal(0, limits.KnockOuts);
        Assert.False(limits.Expired(5, now.AddMinutes(6)));
    }

    [Fact]
    public void An_expired_queue_keeps_its_next_order_and_an_unready_order_stays_loaded_for_repair()
    {
        var queue = new OrderQueue();
        queue.Add(Favourites.OfItem(9, 3, 42, true, "Tools", DateTime.UnixEpoch));
        var refreshed = false;
        void Prepare(Order order) => refreshed = order.Name == "Tools";
        string? Start() => refreshed ? "missing book" : null;
        Assert.NotNull(queue.Advance("time limit", Prepare, Start));
        Assert.False(refreshed);
        Assert.Single(queue.Pending);
        Assert.Equal("missing book", queue.Advance(null, Prepare, Start));
        Assert.True(refreshed);
        Assert.Empty(queue.Pending);
    }

    [Fact]
    public void Queued_orders_keep_independent_copies_in_order_through_a_reload()
    {
        var queue = new OrderQueue();
        var favourite = Favourites.OfItem(9, 3, 42, true, "Tools", DateTime.UnixEpoch);
        queue.Add(favourite);
        favourite.Lines[0].Quantity = 7;
        queue.Add(favourite);
        favourite.Lines.Clear();
        queue = System.Text.Json.JsonSerializer.Deserialize<OrderQueue>(System.Text.Json.JsonSerializer.Serialize(queue))!;

        var first = queue.TakeNext();
        Assert.Equal("Tools", first!.Name);
        var line = Assert.Single(first.Lines);
        Assert.Equal((9u, 3, 42u, true), (line.ItemId, line.Quantity, line.RecipeId, line.Hq));
        Assert.Equal(7, Assert.Single(queue.TakeNext()!.Lines).Quantity);
        Assert.Null(queue.TakeNext());
    }

    [Fact]
    public void An_order_brought_in_while_something_runs_waits_behind_the_queue_instead_of_replacing_the_one_on_Plan()
    {
        var queue = new OrderQueue();
        queue.Add(Favourites.OfItem(9, 3, 42, true, "Tools", DateTime.UnixEpoch));
        var imported = Favourites.OfItem(1, 10, 0, false, "Teamcraft list", DateTime.UnixEpoch).ToOrder();
        Assert.False(queue.HoldBack(imported, running: false));
        Assert.Single(queue.Pending);
        Assert.True(queue.HoldBack(imported, running: true));
        Assert.Equal(["Tools", "Teamcraft list"], queue.Pending.Select(o => o.Name));
        Assert.True(queue.HoldBack(new Order(), running: true)); // nothing to queue, and still nothing to replace
        Assert.Equal(2, queue.Pending.Count);
    }

    [Fact]
    public void A_starred_item_is_a_favourite_of_its_own()
    {
        var f = Favourites.OfItem(1, 0, 37825, true, "Caramel Popcorn", new System.DateTime(2026, 11, 20));
        var line = Assert.Single(f.Lines);
        Assert.Equal((1u, 1, 37825u, true), (line.ItemId, line.Quantity, line.RecipeId, line.Hq));
        Assert.True(Favourites.IsJust(f, 1));
        Assert.False(Favourites.IsJust(f, 2));

        // Several lines of the same item still count as just that item; another item on it doesn't.
        f.Lines.Add(new OrderLine(1, 5, 0, false));
        Assert.True(Favourites.IsJust(f, 1));
        f.Lines.Add(new OrderLine(3, 2));
        Assert.False(Favourites.IsJust(f, 1));
        Assert.False(Favourites.IsJust(new FavouriteOrder(), 1));
    }

    [Fact]
    public void Exported_text_is_teamcrafts_and_comes_back_in()
    {
        var lines = new List<OrderLine> { new(1, 30, 0, true), new(2, 10), new(1, 5, 0, false), new(3, 0) };
        var text = Favourites.ToTeamcraftText(lines, id => Names[id]);
        Assert.Equal("35x Caramel Popcorn\n10x Sungilt Aethersand", text);
        // Provenance's import (and Teamcraft's) reads it back line by line.
        Assert.Equal(InputKind.Text, TeamcraftFormats.Detect(text).Kind);
        Assert.Equal(new[] { (35, "Caramel Popcorn"), (10, "Sungilt Aethersand") }, TeamcraftFormats.ParseText(text));
    }

    [Fact]
    public void Names_stay_apart()
    {
        Assert.Equal("Popcorn", Favourites.UniqueName("Popcorn", new[] { "Other" }));
        Assert.Equal("Popcorn (2)", Favourites.UniqueName(" Popcorn ", new[] { "popcorn" }));
        Assert.Equal("Popcorn (3)", Favourites.UniqueName("Popcorn", new[] { "Popcorn", "Popcorn (2)" }));
        Assert.Equal("Favourite order", Favourites.UniqueName("  ", Array.Empty<string>()));
    }

    [Fact]
    public void A_saved_whole_order_reloads_with_both_items_after_the_active_order_changes()
    {
        var order = new Order { Name = "Supplies" };
        order.Add(1, 7, recipeId: 37825, hq: true);
        order.Add(2, 13, hq: false);
        var favourites = new List<FavouriteOrder>();
        Favourites.SaveOrder(favourites, order, DateTime.UnixEpoch);
        order.Lines.Clear();
        order.Add(3, 1);

        var restored = DalamudConfigJson.Reload(favourites);
        var loaded = Assert.Single(restored).ToOrder();
        Assert.Equal("Supplies", loaded.Name);
        Assert.Equal(new[] { (1u, 7, 37825u, true), (2u, 13, 0u, false) },
            loaded.Lines.Select(l => (l.ItemId, l.Quantity, l.RecipeId, l.Hq)));
    }

    [Fact]
    public void Reads_a_favourite_written_by_the_plugin_assembly()
    {
        var favourite = DalamudConfigJson.Read<FavouriteOrder>("""
            {"$type":"Provenance.Modules.Orders.Logic.FavouriteOrder, Provenance","Name":"Workshop","Lines":[
              {"$type":"Provenance.Core.Logic.Orders.OrderLine, Provenance","ItemId":1,"Quantity":7,"RecipeId":37825,"Hq":true}]}
            """);
        var order = favourite.ToOrder();
        Assert.Equal("Workshop", order.Name);
        var line = Assert.Single(order.Lines);
        Assert.Equal((1u, 7, 37825u, true), (line.ItemId, line.Quantity, line.RecipeId, line.Hq));
    }

    [Fact]
    public void A_favourite_is_a_copy_both_ways()
    {
        var order = new Order { Name = "Popcorn run" };
        order.Add(1, 30);
        order.Add(2, 10, hq: false);
        var fav = FavouriteOrder.From(order, "Popcorn", DateTime.UnixEpoch);
        order.Lines[0].Quantity = 99;
        Assert.Equal(30, fav.Lines[0].Quantity);

        var loaded = fav.ToOrder();
        Assert.Equal("Popcorn", loaded.Name);
        loaded.Add(3, 10);
        Assert.Equal(2, fav.Lines.Count);
        Assert.True(Favourites.SameLines(fav.Lines, new[] { new OrderLine(2, 10, 0, false), new OrderLine(1, 30) }));
        Assert.False(Favourites.SameLines(fav.Lines, new[] { new OrderLine(1, 30), new OrderLine(2, 10) })); // quality differs
    }

    [Fact]
    public void The_drop_row_star_and_the_normal_row_star_are_separate_favourites()
    {
        var hunted = Favourites.OfItem(403, 5, 0, false, "Wolf Fang", DateTime.UnixEpoch, SourcePreference.Hunt);
        var crafted = Favourites.OfItem(403, 5, 42, true, "Wolf Fang", DateTime.UnixEpoch);
        Assert.True(Favourites.IsJust(hunted, 403, SourcePreference.Hunt));
        Assert.False(Favourites.IsJust(hunted, 403));
        Assert.True(Favourites.IsJust(crafted, 403));
        Assert.False(Favourites.IsJust(crafted, 403, SourcePreference.Hunt));
    }

    [Fact]
    public void A_starred_or_queued_monster_drop_keeps_its_hunt_preference()
    {
        var favourite = Favourites.OfItem(403, 5, 0, false, "Wolf Fang", DateTime.UnixEpoch, SourcePreference.Hunt);
        var line = Assert.Single(favourite.ToOrder().Lines);
        Assert.Equal(SourcePreference.Hunt, line.Source);
        Assert.Equal(SourcePreference.Auto, Assert.Single(Favourites.OfItem(9, 3, 42, true, "Tools", DateTime.UnixEpoch).Lines).Source);
    }
}
