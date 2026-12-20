using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Orders;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Scrips;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// A round that earns with several gathered collectables, across rebuilds, a resume after a settings change, and a
/// round the bags cut short (collectables don't stack: a tester's run stopped at "Only 2 inventory slots left").
/// </summary>
public class ScripRoundTests
{
    private const uint Purple = 33913;

    private static CollectableOption Gathered(uint item, int low)
        => new(item, 16, 90, Purple, low, low + 4, low + 8, 500, 650, 800, 0, false);

    private static readonly CollectableOption Ore = Gathered(1, 16);
    private static readonly CollectableOption Sand = Gathered(2, 16);
    private static readonly CollectableOption Rock = Gathered(3, 16);
    private static readonly CollectableOption Fish = Gathered(4, 16) with { ClassJobId = 18 };

    private static ScripPool Round(int missing, params (CollectableOption Option, int Count)[] kinds)
        => new(Purple, missing, kinds.Select(k => new ScripTask(k.Option, k.Count, k.Count * k.Option.LowReward)).ToList());

    private static Func<uint, IReadOnlyList<int>> Bags(params (uint Item, int Count)[] held)
        => id => held.Where(h => h.Item == id).SelectMany(h => Enumerable.Repeat(500, h.Count)).ToList();

    private static readonly Dictionary<uint, int> Short1000 = new() { [Purple] = 1000 };

    [Fact]
    public void A_settings_replan_only_credits_progress_when_resuming_an_exchange()
    {
        var refreshes = 0;
        var purchasesLeft = 4;
        void Recount() { ++refreshes; purchasesLeft = 3; }
        var unchanged = ScripRoundEnd.AfterPurchases(2, null, Recount, () => throw new InvalidOperationException("No book stop"));
        Assert.Equal(2, unchanged);
        Assert.Equal(1, refreshes);
        var progressed = ScripRoundEnd.AfterPurchases(2, 4, Recount, () => purchasesLeft);
        Assert.Equal(2, refreshes);
        Assert.Equal((ScripRoundStep.AnotherRound, 1),
            ScripRoundEnd.After(true, false, stillShort: true, progressed, buysNow: false));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 3)] // First sight of an old retainer stack while paused after the purchase.
    [InlineData(3, 3)]
    public void An_exchange_target_counts_only_the_new_purchase_when_existing_items_are_excluded(int known, int seen)
    {
        const uint materia = 41760;
        var catalog = new FakeCatalog();
        catalog.SetSources(materia, new ItemSources(Obtain.Exchange, 0, Places: Place.OpenWorld));
        var order = new Order();
        order.Add(materia, 4, hq: false, mode: OrderMode.MakeMore);
        var start = new Dictionary<uint, int> { [materia] = 5 };
        var bags = new Dictionary<uint, int>(start);
        var options = new PlannerOptions { CountOwnedTargets = false, BuyExchange = (_, _) => new BookPurchase(true, "scrips") };
        var plan = Planner.Build(order, catalog, start, options);
        Assert.Equal(4, plan[materia]!.Remaining);
        bags[materia]++;
        // Stock alone still asks for all four. PlanService supplies the gains only with a starting snapshot.
        Assert.Equal(4, Planner.Build(order, catalog, bags, options)[materia]!.Remaining);
        void Refresh()
        {
            var gains = new StockGains(new Dictionary<uint, int> { [materia] = start[materia] + known }, new Dictionary<uint, int>(),
                new Dictionary<uint, int> { [materia] = bags[materia] + seen }, new Dictionary<uint, int>(),
                new Dictionary<uint, int> { [materia] = known }, new Dictionary<uint, int> { [materia] = seen });
            plan = Planner.Build(order, catalog, bags, options with { TargetGained = gains.Of });
        }
        var rounds = ScripRoundEnd.AfterPurchases(2, 4, Refresh, () => plan[materia]!.Remaining);
        Assert.Equal(3, plan[materia]!.Remaining);
        Assert.Equal(0, rounds);
    }

    [Fact]
    public void Buying_a_book_resets_the_round_limit_before_a_leftover_visit_even_if_nothing_is_taken()
    {
        // A material-only purchase can finish while the cached plan still shows four outstanding.
        var cached = 4;
        var rounds = ScripRoundEnd.AfterPurchases(rounds: 2, before: 4, () => cached = 3, () => cached);
        foreach (var accepted in new[] { false, true })
        {
            var next = ScripRoundEnd.After(accepted, leftover: true, stillShort: true, rounds, buysNow: false);
            Assert.Equal((ScripRoundStep.AnotherRound, 0), next);
            Assert.Equal((ScripRoundStep.AnotherRound, 1),
                ScripRoundEnd.After(true, leftover: false, stillShort: true, next.Rounds, buysNow: false));
        }
        Assert.Equal(2, ScripRoundEnd.AfterPurchases(rounds: 2, before: 4, () => cached = 4, () => cached));
        Assert.Equal(2, ScripRoundEnd.AfterPurchases(rounds: 2, before: 4, () => cached = 5, () => cached));
    }

    [Fact]
    public void A_loaded_bag_needs_storage_and_all_of_its_slots_before_capturing_stock()
    {
        Assert.False(ScripStock.CompleteBag(false, 35, _ => true));
        Assert.False(ScripStock.CompleteBag(true, 0, _ => true));
        Assert.False(ScripStock.CompleteBag(true, 34, _ => true));
        Assert.False(ScripStock.CompleteBag(true, 36, _ => true));
        Assert.False(ScripStock.CompleteBag(true, 35, slot => slot != 34));
        Assert.True(ScripStock.CompleteBag(true, 35, _ => true));
    }

    [Fact]
    public void A_running_round_keeps_its_kinds_and_shortfall_on_a_rebuild()
    {
        // The bags and the scrips change as the round gathers; an ordinary rebuild never picks again or counts again.
        var held = new[] { Round(3712, (Ore, 232), (Sand, 232)) };
        var pools = ScripHold.Pools(held, recount: false, earnScrips: true, Short1000, (_, _) => Round(1000, (Rock, 63)));
        var round = Assert.Single(pools);
        Assert.Equal(3712, round.Missing);
        Assert.Equal(new uint[] { 1, 2 }, round.Kinds.Select(k => k.Option.ItemId));
    }

    [Fact]
    public void Resumed_after_a_settings_change_the_kinds_already_in_the_bags_stay_in_the_round()
    {
        // Resumed: the shortfall comes from the budget again and the kinds are chosen again; the ore gathered so far is
        // no longer chosen but still goes to the appraiser with this round. The sand, with none gathered, just drops out.
        var held = new[] { Round(3712, (Ore, 232), (Sand, 232)) };
        var bags = Bags((1, 12));
        var pools = ScripHold.Pools(held, recount: true, earnScrips: true, Short1000, (_, _) => Round(1000, (Rock, 63)), bags);
        var round = Assert.Single(pools);
        Assert.Equal(1000, round.Missing);
        Assert.Equal(new uint[] { 3, 1 }, round.Kinds.Select(k => k.Option.ItemId));
        var ore = round.Kinds[1];
        Assert.Equal(0, ore.Count);    // turned in, not gathered any more
        Assert.Equal(12, ore.Held);
        Assert.Empty(ScripHold.TurnInFirst(held, pools, id => bags(id).Count));
    }

    [Fact]
    public void A_stage_taking_the_new_settings_still_checks_the_previous_round_before_sending_the_fisher()
    {
        var old = new[] { Round(1000, (Fish, 63), (Ore, 63)) };
        var off = new PlanningSettings { EarnScrips = true, FishForScrips = false };
        // A rebuild during the vendor visit records the new settings but keeps the round in progress.
        var held = ScripHold.Pools(old, recount: false, off.EarnScrips, Short1000, (_, _) => null);
        var stage = new PlannedSettings();
        stage.Take(off);
        Assert.False(stage.OutOfDate(off));
        var tasks = Assert.Single(held).Kinds;
        var recount = ScripHold.FishingDisabled(tasks, off);
        Assert.True(recount);
        Assert.False(ScripHold.FishingDisabled(tasks, off with { FishForScrips = true }));
        Assert.True(ScripHold.FishingDisabled(tasks, off with { EarnScrips = false, FishForScrips = true }));

        var next = ScripHold.Pools(held, recount, off.EarnScrips, Short1000, (_, _) => Round(1000, (Ore, 63)), Bags((Fish.ItemId, 1)));
        var refreshed = Assert.Single(next);
        Assert.Equal(0, refreshed.Kinds.Single(k => k.Option == Fish).Count);
        Assert.False(ScripHold.FishingDisabled(refreshed.Kinds, off));
        Assert.False(ScripHold.FishingDisabled(Round(1000, (Ore, 63)).Kinds, off));
    }

    [Fact]
    public void Resuming_with_no_eligible_fish_left_only_turns_in_the_catches_already_made()
    {
        var held = new[] { Round(1000, (Fish, 63)) };
        var bags = Bags((Fish.ItemId, 2));
        // Fishing was switched off. The refreshed picker offers no replacement for this currency.
        var pools = ScripHold.Pools(held, recount: true, earnScrips: true, Short1000, (_, _) => null, bags);

        Assert.Empty(pools);
        Assert.Equal([Fish.ItemId], ScripHold.TurnInFirst(held, pools, id => bags(id).Count));
        Assert.Empty(ScripHold.TurnInFirst(held, pools, _ => 0));
    }

    [Fact]
    public void Replanning_and_restocking_bait_preserve_what_a_round_really_caught()
    {
        var stock = new ScripStock();
        var old = new[] { Round(1000, (Fish, 63), (Ore, 63)) };
        var bags = Bags((Fish.ItemId, 2));
        IReadOnlyList<uint> Dropped() => ScripHold.TurnInFirst(old, [], id => stock.Available(id, false, bags).Count);
        Assert.Empty(Dropped()); // A vendor visit before the first cast.
        stock.Begin(old[0].Kinds, false, bags);
        Assert.Equal(2, bags(Fish.ItemId).Count - stock.Available(Fish.ItemId, false, bags).Count);
        Assert.Empty(Dropped());
        bags = Bags((Fish.ItemId, 3));
        Assert.Single(stock.Available(Fish.ItemId, false, bags));
        Assert.Equal([Fish.ItemId], Dropped()); // Replan during the next errand.
        stock.Begin(old[0].Kinds, false, bags);
        Assert.Equal(2, bags(Fish.ItemId).Count - stock.Available(Fish.ItemId, false, bags).Count);
        Assert.Equal([Fish.ItemId], Dropped());
        Assert.Single(stock.Available(Fish.ItemId, true, bags)); // Switching inventory on cannot give away the first two.
        stock.Clear();
        Assert.False(stock.Started(Fish.ItemId));
        Assert.False(stock.Started(Ore.ItemId));
        Assert.Empty(Dropped());
        Assert.Equal(3, stock.Available(Fish.ItemId, true, bags).Count);
    }

    [Fact]
    public void Switching_inventory_off_after_a_pause_keeps_originals_and_counts_only_the_new_catch()
    {
        var stock = new ScripStock();
        var round = Round(24, (Fish, 1));
        var bags = Bags((Fish.ItemId, 2));
        stock.Begin(round.Kinds, true, bags);
        Assert.Equal(2, stock.Available(Fish.ItemId, true, bags).Count);
        bags = Bags((Fish.ItemId, 3));
        // A replan can drop the kind before the next gathering dispatch.
        Assert.Single(stock.Available(Fish.ItemId, false, bags));
        stock.Begin(round.Kinds, false, bags);
        Assert.Single(stock.Available(Fish.ItemId, false, bags));
        Assert.Single(stock.Available(Fish.ItemId, true, bags));
    }

    [Fact]
    public void An_item_left_in_the_bags_for_a_saved_copy_stays_out_of_the_run_until_the_next_one()
    {
        var stock = new ScripStock();
        stock.Begin(Round(24, (Fish, 1)).Kinds, false, _ => [800]);
        stock.KeepOut(Fish.ItemId);
        stock.EndRound(_ => [800, 600]);
        Assert.True(stock.KeptOut(Fish.ItemId));
        Assert.False(stock.KeptOut(Fish.ItemId + 1));
        stock.Clear();
        Assert.False(stock.KeptOut(Fish.ItemId));
    }

    [Fact]
    public void A_low_starting_copy_cannot_replace_the_paying_catch_in_the_round()
    {
        var stock = new ScripStock();
        var round = Round(24, (Fish, 1));
        int[] original = [420];
        stock.Begin(round.Kinds, false, _ => original);
        Assert.Equal([800], stock.Available(Fish.ItemId, false, _ => [800, 420]));
        Assert.Equal(24, ScripPool.Earned(round, id => stock.Available(id, false, _ => [420, 800])));
    }

    [Fact]
    public void A_dropped_round_fixes_the_visits_protection_before_a_second_settings_change()
    {
        var stock = new ScripStock();
        stock.Begin(Round(24, (Fish, 1)).Kinds, true, _ => [810]);
        var visit = stock.Snapshot(countInventory: false);
        Assert.Equal([600], visit.Available(Fish.ItemId, true, _ => [810, 600]));
        Assert.Equal([810, 600], stock.Available(Fish.ItemId, true, _ => [810, 600]));
    }

    [Fact]
    public void The_visit_retains_its_own_snapshot_with_duplicates_after_a_rebuild_and_bag_sort()
    {
        var stock = new ScripStock();
        int[] bags = [810, 410, 410];
        stock.Begin(Round(24, (Fish, 1)).Kinds, false, _ => bags);
        var visit = stock.Snapshot(countInventory: false);
        bags[0] = 900;
        stock.Clear();
        Assert.Equal([410, 900], visit.Available(Fish.ItemId, false, _ => [410, 410, 810, 410, 900]));
        Assert.Empty(visit.Available(Fish.ItemId, false, _ => [410, 810]));
        // A missing original still reserves one slot, on top of any remaining matches.
        Assert.Equal([600], visit.Available(Fish.ItemId, false, _ => [810, 410, 900, 600]));
    }

    [Fact]
    public void A_recount_keeps_the_best_pre_existing_copies_even_if_bag_slots_moved()
    {
        var stock = new ScripStock();
        var round = Round(32, (Fish, 2));
        stock.Begin(round.Kinds, false, _ => [800]);
        Assert.Equal([450], stock.Available(Fish.ItemId, false, _ => [450, 800]));
        Assert.Equal([450], stock.Available(Fish.ItemId, false, _ => [800, 450]));
        Assert.Equal(0, ScripPool.Earned(round, id => stock.Available(id, false, _ => [450, 800])));
    }

    [Fact]
    public void Paying_ore_cannot_spend_an_existing_fish_when_counting_inventory_is_off()
    {
        var stock = new ScripStock();
        var round = Round(32, (Fish, 2), (Ore, 2));
        stock.Begin(round.Kinds, false, Bags((Fish.ItemId, 1)));
        var bags = Bags((Fish.ItemId, 1), (Ore.ItemId, 2));
        Assert.Equal(32, ScripPool.Earned(round, id => stock.Available(id, false, bags)));
        int Spendable(uint id)
        {
            var spare = stock.Available(id, false, bags);
            return Core.Logic.Inventory.ItemReservations.Spendable(spare.Count(c => c >= 500), spare.Count, 0);
        }
        Assert.Equal(0, Spendable(Fish.ItemId));
        Assert.Equal(2, Spendable(Ore.ItemId));
    }

    [Fact]
    public void Held_targets_stop_at_a_worker_handover_if_reserved_or_fishing_is_switched_off()
    {
        var old = Round(1000, (Fish, 63), (Ore, 63));
        var order = new Order();
        var settings = new PlanningSettings { EarnScrips = true, FishForScrips = true };
        int Left(uint item) => ScripPool.Left(old, item, Bags(), 90, 2,
            allowed: o => ScripHold.CanGather(o, settings, order.Wants(o.ItemId)));

        Assert.Equal(63, Left(Fish.ItemId));
        settings = settings with { FishForScrips = false };
        Assert.Equal(0, Left(Fish.ItemId));
        Assert.Equal(63, Left(Ore.ItemId));
        order.Add(Ore.ItemId, 1);
        Assert.Equal(0, Left(Ore.ItemId));
        Assert.Empty(ScripHold.Pools([old], true, true, Short1000, (_, _) => null, Bags(), protectedItem: order.Wants));
    }

    [Fact]
    public void An_appraisal_only_task_never_becomes_a_gather_target_when_a_copy_leaves_the_bags()
    {
        var pool = Round(1000, (Fish, 0), (Ore, 63)).Planned(Bags((Fish.ItemId, 1)));
        Assert.Equal(0, ScripPool.Left(pool, Fish.ItemId, Bags(), 90, 2));
    }

    [Fact]
    public void A_catch_added_to_the_order_while_paused_is_never_leftover_stock()
    {
        var held = new[] { Round(1000, (Fish, 63), (Ore, 63)) };
        var order = new Order();
        var bags = Bags((Fish.ItemId, 2), (Ore.ItemId, 1));
        IReadOnlyList<uint> Leftovers() => ScripHold.TurnInFirst(held, [], id => bags(id).Count, order.Wants);

        Assert.Equal([Fish.ItemId, Ore.ItemId], Leftovers());
        order.Add(Fish.ItemId, 1, mode: OrderMode.RestockTo);
        Assert.Equal([Ore.ItemId], Leftovers());
        order.Lines[0].Quantity = 0;
        Assert.Equal([Fish.ItemId, Ore.ItemId], Leftovers());
        order.Add(Fish.ItemId, 1, hq: false);
        Assert.Equal([Ore.ItemId], Leftovers());
    }

    [Fact]
    public void On_a_mixed_round_the_other_job_can_continue_and_held_fish_pay_without_more_casts()
    {
        var held = new[] { Round(1000, (Fish, 63), (Ore, 63)) };
        var bags = Bags((Fish.ItemId, 2));
        var pools = ScripHold.Pools(held, recount: true, earnScrips: true, Short1000, (_, _) => null, bags);

        var pool = Assert.Single(pools);
        Assert.Equal(0, pool.Kinds.Single(k => k.Option == Fish).Count);
        Assert.Equal(32, ScripPool.Earned(pool, bags));
        Assert.Equal(61, ScripPool.Left(pool, Ore.ItemId, bags, 90, 2));
        Assert.Empty(ScripHold.TurnInFirst(held, pools, id => bags(id).Count));
    }

    [Fact]
    public void A_kind_no_longer_offered_with_some_in_the_bags_is_turned_in_once()
    {
        // Resumed with nothing short any more: the round ends, and the ore already gathered goes to the appraiser once.
        var held = new[] { Round(3712, (Ore, 232), (Sand, 232)) };
        var bags = Bags((1, 12));
        var pools = ScripHold.Pools(held, recount: true, earnScrips: true, new Dictionary<uint, int>(), (_, _) => null, bags);
        Assert.Empty(pools);
        Assert.Equal(new uint[] { 1 }, ScripHold.TurnInFirst(held, pools, id => bags(id).Count));
    }

    [Fact]
    public void A_round_cut_short_by_full_bags_counts_as_progress()
    {
        // Two rounds without buying anything; the third ended because the bags were full of collectables. A big batch
        // with little bag room takes many such rounds, each one earning scrips, so the run goes on.
        Assert.Equal((ScripRoundStep.AnotherRound, 0),
            ScripRoundEnd.After(turnedInAny: true, leftover: false, stillShort: true, rounds: 2, buysNow: false, cutShort: true));
        Assert.Equal((ScripRoundStep.BookStop, 0),
            ScripRoundEnd.After(turnedInAny: true, leftover: false, stillShort: true, rounds: 2, buysNow: true, cutShort: true));
        // Cut short but the appraiser took none: another round would end the same way.
        Assert.Equal((ScripRoundStep.StopNoneTaken, 2),
            ScripRoundEnd.After(turnedInAny: false, leftover: false, stillShort: true, rounds: 2, buysNow: false, cutShort: true));
    }
    [Fact]
    public void Copies_a_round_left_behind_stay_spare_in_the_next_round_while_saved_copies_stay_protected()
    {
        var round = Round(24, (Fish, 1));
        var stock = new ScripStock();
        stock.Begin(round.Kinds, false, _ => []);
        stock.EndRound(_ => [560]); // The cap refused the 560.
        Assert.False(stock.Started(Fish.ItemId));
        stock.Begin(round.Kinds, false, _ => [560]);
        int[] bags = [560, 510];
        Assert.Equal([560, 510], stock.Available(Fish.ItemId, false, bags));
        Assert.False(AppraisalCopies.SavedCopyAtRisk(bags, stock.Available(Fish.ItemId, false, bags), 500));

        var saved = new ScripStock();
        saved.Begin(round.Kinds, false, _ => [800]);
        saved.EndRound(_ => [800, 560]);
        saved.Begin(round.Kinds, false, _ => [800, 560]);
        int[] withSaved = [800, 560, 510];
        Assert.Equal([560, 510], saved.Available(Fish.ItemId, false, withSaved));
        Assert.True(AppraisalCopies.SavedCopyAtRisk(withSaved, saved.Available(Fish.ItemId, false, withSaved), 500));
    }

    [Fact]
    public void A_saved_copy_moved_out_between_rounds_holds_nothing_back_and_is_protected_again_when_it_returns()
    {
        var round = Round(24, (Fish, 1));
        var stock = new ScripStock();
        stock.Begin(round.Kinds, false, _ => [800]);
        stock.EndRound(_ => [800, 560]);
        stock.Begin(round.Kinds, false, _ => [560]); // The player moved the 800 out during a pause.
        Assert.Equal([560, 510], stock.Available(Fish.ItemId, false, _ => [560, 510]));
        stock.EndRound(_ => [560, 510]);
        stock.Begin(round.Kinds, false, _ => [800, 560, 510]); // And back in before the next round.
        int[] bags = [800, 560, 510, 530];
        Assert.Equal([560, 510, 530], stock.Available(Fish.ItemId, false, bags));
        Assert.True(AppraisalCopies.SavedCopyAtRisk(bags, stock.Available(Fish.ItemId, false, bags), 500));
        stock.Clear(); // A new run captures the bags afresh.
        stock.Begin(round.Kinds, false, _ => [560]);
        Assert.Equal([510], stock.Available(Fish.ItemId, false, _ => [560, 510]));
    }

    [Fact]
    public void A_copy_the_run_made_with_counting_on_is_not_protected_when_counting_is_switched_off()
    {
        var round = Round(24, (Fish, 1));
        var stock = new ScripStock();
        stock.Begin(round.Kinds, true, _ => [800]);
        stock.EndRound(_ => [560]); // The 800 was traded with counting on; the cap refused the 560.
        stock.Begin(round.Kinds, false, _ => [560]);
        Assert.Equal([560, 510], stock.Available(Fish.ItemId, false, _ => [560, 510]));
    }
}
