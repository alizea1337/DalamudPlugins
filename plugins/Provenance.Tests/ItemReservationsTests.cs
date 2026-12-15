using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Inventory;
using Xunit;

namespace Provenance.Tests;

public class ItemReservationsTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
    private const uint MapleLumber = 5361;

    [Fact]
    public void Reserved_items_are_held_from_everyone_but_their_owner()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", MapleLumber, hq: false, 3, Now);
        book.Reserve("levequests", MapleLumber, hq: true, 1, Now);

        Assert.Equal(3, book.Held(MapleLumber, hq: false));
        Assert.Equal(1, book.Held(MapleLumber, hq: true));
        Assert.Equal(3, book.Held(MapleLumber, hq: false, except: "orders"));
        Assert.Equal(0, book.Held(MapleLumber, hq: false, except: "levequests"));
        Assert.Equal(4, book.HeldAnyQuality(MapleLumber));
        Assert.Equal(0, book.Held(1, hq: false));
        Assert.Equal(new Dictionary<uint, int> { [MapleLumber] = 4 }, book.HeldCounts());
        Assert.Empty(book.HeldCounts(except: "levequests"));
    }

    [Fact]
    public void Reserving_again_adds_to_the_owners_entry_and_keeps_its_first_time()
    {
        var entries = new List<ItemReservation>();
        var book = new ItemReservations(entries);
        book.Reserve("relics", 44000, hq: false, 2, Now);
        book.Reserve("relics", 44000, hq: false, 3, Now.AddHours(1));
        book.Reserve("levequests", 44000, hq: false, 1, Now);

        Assert.Equal(2, entries.Count);
        Assert.Equal(5, entries[0].Count);
        Assert.Equal(Now, entries[0].Created);
        Assert.Equal(6, book.Held(44000, hq: false));
    }

    [Fact]
    public void Nothing_or_a_negative_count_reserves_nothing()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", MapleLumber, hq: false, 0, Now);
        book.Reserve("levequests", MapleLumber, hq: false, -2, Now);
        book.Reserve("", MapleLumber, hq: false, 2, Now);
        Assert.Empty(book.Entries);
    }

    [Fact]
    public void Release_by_owner_by_item_and_by_count()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", MapleLumber, hq: false, 3, Now);
        book.Reserve("levequests", MapleLumber, hq: true, 2, Now);
        book.Reserve("levequests", 36114, hq: false, 3, Now);
        book.Reserve("relics", MapleLumber, hq: false, 1, Now);

        book.Release("levequests", MapleLumber, hq: true, 1);
        Assert.Equal(1, book.Held(MapleLumber, hq: true));
        book.Release("levequests", MapleLumber, hq: true, 5);
        Assert.Equal(0, book.Held(MapleLumber, hq: true));

        book.Release("levequests", MapleLumber);
        Assert.Equal(1, book.Held(MapleLumber, hq: false));
        Assert.Equal(3, book.Held(36114, hq: false));

        book.Release("levequests");
        Assert.Equal(0, book.Held(36114, hq: false));
        Assert.Single(book.Entries);
        Assert.Equal("relics", book.Entries[0].Owner);
    }

    [Theory]
    [InlineData(5, 3, 2)]
    [InlineData(3, 3, 0)]
    [InlineData(1, 3, 0)]
    [InlineData(4, 0, 4)]
    public void Free_is_what_the_bags_hold_past_the_reservation(int have, int held, int free)
        => Assert.Equal(free, ItemReservations.Free(have, held));

    [Fact]
    public void Spending_may_never_cut_into_the_reservation()
    {
        Assert.True(ItemReservations.CanSpend(have: 5, held: 3, spend: 2));
        Assert.False(ItemReservations.CanSpend(have: 5, held: 3, spend: 3));
        Assert.True(ItemReservations.CanSpend(have: 1, held: 0, spend: 1));
    }

    [Fact]
    public void Counted_stock_loses_the_reserved_copies_of_each_quality()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", MapleLumber, hq: false, 3, Now);
        book.Reserve("levequests", MapleLumber, hq: true, 1, Now);
        var all = new Dictionary<uint, int> { [MapleLumber] = 6, [2] = 4 };
        var hq = new Dictionary<uint, int> { [MapleLumber] = 2 };

        book.Subtract(all, hq);

        // 4 NQ - 3 reserved, 2 HQ - 1 reserved.
        Assert.Equal(2, all[MapleLumber]);
        Assert.Equal(1, hq[MapleLumber]);
        Assert.Equal(4, all[2]);
    }

    [Fact]
    public void A_reservation_bigger_than_the_stock_takes_only_what_is_there()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", MapleLumber, hq: false, 10, Now);
        var all = new Dictionary<uint, int> { [MapleLumber] = 5 };
        var hq = new Dictionary<uint, int> { [MapleLumber] = 2 };

        book.Subtract(all, hq);

        // The HQ ones aren't reserved: they stay usable.
        Assert.Equal(2, all[MapleLumber]);
        Assert.Equal(2, hq[MapleLumber]);
    }

    [Fact]
    public void No_reservations_leave_the_counts_as_they_were()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        var all = new Dictionary<uint, int> { [MapleLumber] = 5 };
        var hq = new Dictionary<uint, int> { [MapleLumber] = 2 };
        book.Subtract(all, hq);
        Assert.Equal(5, all[MapleLumber]);
        Assert.Equal(2, hq[MapleLumber]);
        Assert.True(book.Empty);
    }
}
