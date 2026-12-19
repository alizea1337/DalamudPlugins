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
    public void An_hq_reservation_is_met_only_by_hq_copies()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", Lumber, hq: true, 2, Now);
        book.Reconcile((_, hq) => hq ? 1 : 5, _ => 0);
        Assert.Equal(1, book.Held(Lumber, true));
    }

    [Fact]
    public void Cosmopouch_copies_count_as_held_too()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", Lumber, hq: false, 3, Now);
        // 2 NQ in the bags and 1 in the Cosmopouch; HQ copies don't count for it.
        Assert.False(book.Reconcile((_, hq) => hq ? 0 : 2, _ => 0, pouch: _ => 1));
        Assert.Equal(3, book.Held(Lumber, false));
    }

    [Fact]
    public void Two_owners_holding_nq_and_hq_of_one_item_never_hold_more_than_there_is()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("relics", Lumber, hq: false, 3, Now);
        book.Reserve("levequests", Lumber, hq: true, 3, Now);
        book.Reserve("levequests", Lumber, hq: false, 2, Now.AddMinutes(1));
        // 2 NQ and 1 HQ in the bags.
        book.Reconcile((_, hq) => hq ? 1 : 2, _ => 0);
        Assert.Equal(2, book.Held(Lumber, false));
        Assert.Equal(1, book.Held(Lumber, true));
        Assert.Equal(3, book.HeldCounts(new Dictionary<uint, int> { [Lumber] = 3 }, new Dictionary<uint, int> { [Lumber] = 1 })[Lumber]);
    }

    [Fact]
    public void An_nq_reservation_with_only_hq_copies_in_the_bags_protects_nothing()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", Lumber, hq: false, 5, Now);
        var bags = new Dictionary<uint, int> { [Lumber] = 5 };
        var hq = new Dictionary<uint, int> { [Lumber] = 5 };

        // On paper already: nothing of it is held from planning.
        Assert.Empty(book.HeldCounts(bags, hq));
        book.Subtract(bags, hq);
        Assert.Equal((5, 5), (bags[Lumber], hq[Lumber]));

        // And it shrinks to nothing.
        Assert.True(book.Reconcile((_, high) => high ? 5 : 0, _ => 0));
        Assert.Empty(book.Entries);
    }

    [Fact]
    public void Two_collectable_entries_for_one_item_never_hold_more_collectables_than_there_are()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("relics", Relic, hq: false, 3, Now, collectable: true);
        book.Reserve("levequests", Relic, hq: false, 3, Now.AddMinutes(1), collectable: true);
        book.Reconcile((_, _) => 9, _ => 4);
        Assert.Equal(4, book.HeldCollectables(Relic));
        Assert.Equal(3, book.HeldCollectables(Relic, except: "levequests"));
    }

    [Fact]
    public void Collectable_reservations_are_counted_per_item_whatever_their_quality_flag()
    {
        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("relics", Relic, hq: false, 2, Now, collectable: true);
        book.Reserve("relics", Relic, hq: true, 2, Now.AddMinutes(1), collectable: true);
        Assert.True(book.Reconcile((_, _) => 0, _ => 3));
        Assert.Equal(3, book.HeldCollectables(Relic));
    }

    [Fact]
    public void A_registered_owner_keeps_what_it_still_needs_through_login_and_run_start_checks()
    {
        var registered = new HashSet<string> { "levequests" };
        static ReservationTick T(ReservationCheck check = ReservationCheck.None, bool reconcile = false, bool started = false) => new(check, reconcile, started);
        Assert.True(ReservationKeeper.CanReserve("levequests", registered));
        Assert.False(ReservationKeeper.CanReserve("forgotten", registered));
        Assert.False(ReservationKeeper.CanReserve("", registered));

        var book = new ItemReservations(new List<ItemReservation>());
        book.Reserve("levequests", Lumber, hq: false, 3, Now);
        book.Reserve("levequests", 36114, hq: false, 3, Now);
        book.Reserve("old-module", Lumber, hq: true, 1, Now);
        Func<ItemReservation, bool>? StillNeeds(string key) => key == "levequests" ? e => e.ItemId == Lumber : null;

        var watch = new ReservationWatch();
        // Nobody logged in, then logged in with the bags still loading: nothing yet.
        Assert.Equal(default, watch.Tick(0, active: false, bagsReady: true, Now));
        Assert.Equal(default, watch.Tick(1, active: false, bagsReady: false, Now));
        // The bags are there: the login check and a shrink to the bags.
        Assert.Equal(T(ReservationCheck.Login, true), watch.Tick(1, active: false, bagsReady: true, Now));
        Assert.Equal(2, ReservationKeeper.ReleaseUnneeded(book, StillNeeds));
        Assert.Equal(new[] { "levequests" }, book.Owners());
        book.Reconcile((_, hq) => hq ? 0 : 2, _ => 0);
        Assert.Equal(2, book.Held(Lumber, false));
        // Within two seconds nothing again.
        Assert.Equal(default, watch.Tick(1, active: false, bagsReady: true, Now.AddSeconds(1)));

        // A run starts: checked one frame later, and nothing shrinks while it runs.
        Assert.Equal(T(started: true), watch.Tick(1, active: true, bagsReady: true, Now.AddSeconds(5)));
        Assert.Equal(T(ReservationCheck.RunStart), watch.Tick(1, active: true, bagsReady: true, Now.AddSeconds(5)));
        Assert.Equal(default, watch.Tick(1, active: true, bagsReady: true, Now.AddSeconds(9)));
        Assert.Equal(0, ReservationKeeper.ReleaseUnneeded(book, StillNeeds));
        Assert.Equal(2, book.Held(Lumber, false));

        // Another character logs in: checked again once its bags are there.
        Assert.Equal(default, watch.Tick(2, active: false, bagsReady: false, Now.AddSeconds(10)));
        Assert.Equal(T(ReservationCheck.Login, true), watch.Tick(2, active: false, bagsReady: true, Now.AddSeconds(10)));
    }

    [Fact]
    public void A_run_start_check_waits_for_the_bags()
    {
        var watch = new ReservationWatch();
        watch.Tick(1, active: false, bagsReady: true, Now);
        Assert.Equal(new ReservationTick(ReservationCheck.None, false, true), watch.Tick(1, active: true, bagsReady: true, Now.AddSeconds(5)));
        Assert.Equal(default, watch.Tick(1, active: true, bagsReady: false, Now.AddSeconds(5)));
        Assert.Equal(new ReservationTick(ReservationCheck.RunStart, false, false), watch.Tick(1, active: true, bagsReady: true, Now.AddSeconds(5)));
    }

    [Fact]
    public void A_run_that_ends_before_the_bags_load_leaves_no_check_behind()
    {
        var watch = new ReservationWatch();
        watch.Tick(1, active: false, bagsReady: true, Now);
        watch.Tick(1, active: true, bagsReady: false, Now.AddSeconds(5));
        watch.Tick(1, active: true, bagsReady: false, Now.AddSeconds(5));
        // Over before the bags were read: no run-start check afterwards, only the shrink.
        Assert.Equal(new ReservationTick(ReservationCheck.None, true, false), watch.Tick(1, active: false, bagsReady: true, Now.AddSeconds(9)));
    }

    [Fact]
    public void A_character_switch_mid_run_is_a_login_not_a_run_start()
    {
        var watch = new ReservationWatch();
        watch.Tick(1, active: false, bagsReady: true, Now);
        watch.Tick(1, active: true, bagsReady: true, Now.AddSeconds(5));
        // The next frame is another character, its run still going.
        Assert.Equal(new ReservationTick(ReservationCheck.Login, false, false), watch.Tick(2, active: true, bagsReady: true, Now.AddSeconds(6)));
        Assert.Equal(default, watch.Tick(2, active: true, bagsReady: true, Now.AddSeconds(7)));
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

    [Theory]
    [InlineData(5, 8, 0, 5, 0)] // The player's 5 good copies may be the ones the window offers: none go.
    [InlineData(8, 8, 0, 5, 3)] // Three good copies beyond the player's own.
    [InlineData(2, 8, 0, 5, 0)]
    [InlineData(8, 8, 2, 5, 1)] // Reserved ones stay as well.
    [InlineData(4, 4, 0, 0, 4)]
    public void Copies_kept_for_the_player_are_taken_as_good_enough_to_trade(int eligible, int have, int held, int kept, int turnable)
        => Assert.Equal(turnable, ItemReservations.Spendable(eligible, have, held, kept));
}
