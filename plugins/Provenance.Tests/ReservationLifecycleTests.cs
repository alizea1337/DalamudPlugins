using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;
using Xunit;

namespace Provenance.Tests;

/// <summary>Reservations never hold more than the bags do, collectables are held apart, and owners that are gone release theirs.</summary>
public class ReservationLifecycleTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
    private const uint Lumber = 5361, Relic = 44000;

    [Fact]
    public void A_reservation_shrinks_to_what_the_bags_still_hold_newest_first()
    {
        var entries = new List<ItemReservation>();
        var book = new ItemReservations(entries);
        book.Reserve("relics", Lumber, hq: false, 2, Now);
        book.Reserve("levequests", Lumber, hq: false, 3, Now.AddMinutes(1));
        book.Reserve("levequests", Lumber, hq: true, 1, Now);

        // The player sold some: 3 NQ and the 1 HQ are left.
        var changed = book.Reconcile((id, hq) => hq ? 1 : 3, _ => 0);

        Assert.True(changed);
        Assert.Equal(2, book.Held(Lumber, false, except: "levequests"));
        Assert.Equal(1, book.Held(Lumber, false, except: "relics"));
        Assert.Equal(1, book.Held(Lumber, true));
        Assert.False(book.Reconcile((id, hq) => hq ? 1 : 3, _ => 0));
    }

    [Fact]
    public void An_entry_with_nothing_left_in_the_bags_goes()
    {
        var entries = new List<ItemReservation>();
        var book = new ItemReservations(entries);
        book.Reserve("levequests", Lumber, hq: false, 3, Now);
        Assert.True(book.Reconcile((_, _) => 0, _ => 0));
        Assert.Empty(entries);
    }

    [Fact]
    public void Collectables_are_reconciled_against_the_collectables_in_the_bags()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("relics", Relic, hq: false, 3, Now, collectable: true);
        // Ordinary copies don't count for a collectable reservation.
        book.Reconcile((_, _) => 10, id => id == Relic ? 2 : 0);
        Assert.Equal(2, book.HeldCollectables(Relic));
    }

    [Fact]
    public void Collectable_reservations_dont_hold_back_ordinary_copies_and_the_other_way_round()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("relics", Relic, hq: false, 2, Now, collectable: true);
        book.Reserve("levequests", Lumber, hq: false, 1, Now);

        Assert.Equal(0, book.Held(Relic, false));
        Assert.Equal(0, book.HeldAnyQuality(Relic));
        Assert.Equal(2, book.HeldCollectables(Relic));
        Assert.Equal(0, book.HeldCollectables(Lumber));
        Assert.Equal(new HashSet<uint> { Relic }, book.HeldCollectableItems());
        Assert.Equal(new HashSet<uint> { Lumber }, book.HeldItems());
        Assert.DoesNotContain(Relic, book.HeldCounts().Keys);
    }

    [Fact]
    public void Owners_that_are_gone_or_done_release_everything_they_hold()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", Lumber, hq: false, 3, Now);
        book.Reserve("levequests", 36114, hq: false, 3, Now);
        book.Reserve("old-module", Lumber, hq: true, 1, Now);
        book.Reserve("relics", Relic, hq: false, 2, Now, collectable: true);

        // Levequests still needs only its lumber; nobody knows "old-module".
        var released = book.ReleaseWhere(e => e.Owner == "old-module" || e.Owner == "levequests" && e.ItemId == 36114);

        Assert.Equal(2, released);
        Assert.Equal(new[] { "levequests", "relics" }, book.Owners());
        Assert.Equal(3, book.Held(Lumber, false));
    }

    [Fact]
    public void Held_counts_for_planning_take_each_quality_only_from_what_is_there()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", Lumber, hq: true, 3, Now);
        // 5 NQ, no HQ: nothing reserved is in the bags.
        var held = book.HeldCounts(bags: new Dictionary<uint, int> { [Lumber] = 5 }, hq: new Dictionary<uint, int>());
        Assert.Equal(0, held.GetValueOrDefault(Lumber));

        var stock = new RecipeStock(new Dictionary<uint, int> { [Lumber] = 5 }, countInventory: true, retainers: null, held);
        Assert.Equal(5, stock.OnHand(Lumber));

        // With 2 HQ there, both are held.
        held = book.HeldCounts(bags: new Dictionary<uint, int> { [Lumber] = 7 }, hq: new Dictionary<uint, int> { [Lumber] = 2 });
        Assert.Equal(2, held[Lumber]);
    }

    [Theory]
    [InlineData(5, 5, 2, 3)]   // 2 of 5 held: 3 may go
    [InlineData(4, 5, 2, 3)]   // one is below the minimum anyway
    [InlineData(1, 5, 2, 1)]
    [InlineData(5, 5, 5, 0)]
    [InlineData(3, 3, 0, 3)]
    public void The_appraiser_turns_in_only_collectables_past_the_reserved_ones(int eligible, int have, int held, int turnable)
        => Assert.Equal(turnable, ItemReservations.Spendable(eligible, have, held));
}
