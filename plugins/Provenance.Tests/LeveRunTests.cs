using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Levequests.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class LeveStartTests
{
    private const uint Cul = 15, Crp = 8;
    private static readonly Dictionary<(uint, bool), int> NoneReserved = new();

    private static LeveInfo Leve(uint id, uint job, int sets, int cost, params LeveSlot[] slots) => new(id, job, 50, slots, sets, cost, 1000, 100);
    private static BagStack Stack(int key, uint item, int count, bool hq = false, bool locked = false) => new(key, item, hq, count, locked);

    [Fact]
    public void Coffee_biscuits_for_two_of_three_sets_refuse_to_start_and_name_what_is_missing()
    {
        // CUL 1477: three per set, three sets; the bags hold six.
        var leve = Leve(1477, Cul, 3, 1, new LeveSlot(4000, 3, false));
        var start = LeveStart.Check(leve, sets: 3, [Stack(1, 4000, 6)], NoneReserved);

        Assert.False(start.CanStart);
        Assert.Equal(3, start.Missing[4000]);
    }

    [Fact]
    public void Coffee_biscuits_for_all_three_sets_start_and_reserve_nine()
    {
        var leve = Leve(1477, Cul, 3, 1, new LeveSlot(4000, 3, false));
        var start = LeveStart.Check(leve, sets: 3, [Stack(1, 4000, 6), Stack(2, 4000, 3)], NoneReserved);

        Assert.True(start.CanStart);
        Assert.Empty(start.Missing);
        Assert.Equal(9, start.Reserve[(4000, false)]);
    }

    [Fact]
    public void Nine_biscuits_split_five_and_four_refuse_since_a_slot_takes_one_stack()
    {
        // Each set's slot of three takes one stack: 5 + 4 gives two sets (3 from each), the third would need 2 + 1.
        var leve = Leve(1477, Cul, 3, 1, new LeveSlot(4000, 3, false));
        var start = LeveStart.Check(leve, sets: 3, [Stack(1, 4000, 5), Stack(2, 4000, 4)], NoneReserved);

        Assert.False(start.CanStart);
        Assert.Empty(start.Missing);
        Assert.Equal([4000u], start.Merge);
    }

    [Fact]
    public void Three_identical_rods_with_one_protected_copy_are_one_short()
    {
        // CRP 918: three identical slots; three copies in the bags, one of them protected (a gearset's).
        var leve = Leve(918, Crp, 1, 10, new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false));
        var bags = new[] { Stack(1, 5000, 1, locked: true), Stack(2, 5000, 1), Stack(3, 5000, 1) };

        var start = LeveStart.Check(leve, sets: 1, bags, NoneReserved);

        Assert.False(start.CanStart);
        Assert.Equal(1, start.Missing[5000]);
    }

    [Fact]
    public void Three_identical_rods_with_a_fourth_copy_start_without_the_protected_one()
    {
        var leve = Leve(918, Crp, 1, 10, new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false));
        var bags = new[] { Stack(1, 5000, 1, locked: true), Stack(2, 5000, 1), Stack(3, 5000, 1), Stack(4, 5000, 1) };

        var start = LeveStart.Check(leve, sets: 1, bags, NoneReserved);

        Assert.True(start.CanStart);
        Assert.Equal(3, start.Reserve[(5000, false)]);
    }

    [Fact]
    public void What_another_activity_holds_counts_as_missing()
    {
        var leve = Leve(1477, Cul, 1, 1, new LeveSlot(4000, 3, false));
        var start = LeveStart.Check(leve, sets: 1, [Stack(1, 4000, 3)], new Dictionary<(uint, bool), int> { [(4000, false)] = 1 });

        Assert.False(start.CanStart);
        Assert.Equal(1, start.Missing[4000]);
    }

    [Fact]
    public void With_high_quality_allowed_normal_copies_go_first_and_high_quality_fills_the_rest()
    {
        var leve = Leve(1477, Cul, 3, 1, new LeveSlot(4000, 1, false));
        var start = LeveStart.Check(leve, sets: 3, [Stack(1, 4000, 2, hq: true), Stack(2, 4000, 2)], NoneReserved, hqForNormal: true);

        Assert.True(start.CanStart);
        Assert.Equal(2, start.Reserve[(4000, false)]);
        Assert.Equal(1, start.Reserve[(4000, true)]);
    }
}

public sealed class LeveReconcileTests
{
    private static readonly Dictionary<uint, int> Set = new() { [4000] = 3 };
    private static Dictionary<uint, int> Bags(int n) => new() { [4000] = n };

    private static LeveRunState Run(int sets = 3, int cost = 1) => new() { Leve = 1477, Job = 15, Cost = cost, Limit = 20, ChosenSets = sets };

    [Fact]
    public void A_fresh_run_whose_leve_is_not_in_the_journal_accepts_it()
        => Assert.Equal(LeveStep.Accept, LeveReconcile.Run(Run(), inJournal: false, Bags(9), Set).Step);

    [Fact]
    public void A_leve_of_the_runs_class_already_in_the_journal_is_adopted_without_a_spend()
    {
        var run = Run();
        var next = LeveReconcile.Run(run, inJournal: true, Bags(9), Set);

        Assert.Equal(LeveStep.HandIn, next.Step);
        Assert.True(run.Accepted);
        Assert.True(run.Adopted);
        Assert.Equal(0, run.Spent);
    }

    [Fact]
    public void A_refresh_at_acceptance_still_counts_the_spend_from_the_cost()
    {
        // 98 allowances, the accept pressed, the 12-hour refresh adds 3 in the same moment: the balance reads 100.
        var run = Run();
        run.BeginAccept(allowancesBefore: 98);

        LeveReconcile.Run(run, inJournal: true, Bags(9), Set);

        Assert.Equal(1, run.Spent);
        Assert.Equal(LevePending.None, run.Pending);
    }

    [Fact]
    public void A_restart_after_the_acceptance_never_spends_twice()
    {
        var run = Run();
        run.BeginAccept(allowancesBefore: 50);
        LeveReconcile.Run(run, inJournal: true, Bags(9), Set);

        var again = LeveReconcile.Run(run, inJournal: true, Bags(9), Set);

        Assert.Equal(1, run.Spent);
        Assert.Equal(LeveStep.HandIn, again.Step);
        Assert.False(run.Adopted);
    }

    [Fact]
    public void An_acceptance_the_journal_does_not_show_pauses_for_the_player_and_stays_pending()
    {
        var run = Run();
        run.BeginAccept(allowancesBefore: 50);

        var next = LeveReconcile.Run(run, inJournal: false, Bags(9), Set);

        Assert.Equal(LeveStep.Pause, next.Step);
        Assert.Equal(LevePause.UnresolvedAccept, next.Why);
        Assert.Equal(LevePending.Accept, run.Pending);
        Assert.Equal(0, run.Spent);
    }

    [Fact]
    public void A_restart_after_a_set_went_counts_it_once()
    {
        var run = Run();
        run.Accepted = true;
        run.BeginHandIn(Bags(9));

        Assert.Equal(LeveStep.HandIn, LeveReconcile.Run(run, inJournal: true, Bags(6), Set).Step);
        Assert.Equal(LeveStep.HandIn, LeveReconcile.Run(run, inJournal: true, Bags(6), Set).Step);
        Assert.Equal(1, run.ConfirmedSets);
    }

    [Fact]
    public void A_hand_in_that_took_nothing_is_resolved_as_not_handed_in()
    {
        var run = Run();
        run.Accepted = true;
        run.BeginHandIn(Bags(9));

        Assert.Equal(LeveStep.HandIn, LeveReconcile.Run(run, inJournal: true, Bags(9), Set).Step);
        Assert.Equal(0, run.ConfirmedSets);
        Assert.Equal(LevePending.None, run.Pending);
    }

    [Fact]
    public void A_hand_in_that_took_the_wrong_count_pauses()
    {
        var run = Run();
        run.Accepted = true;
        run.BeginHandIn(Bags(9));

        var next = LeveReconcile.Run(run, inJournal: true, Bags(7), Set);

        Assert.Equal(LevePause.UnexpectedHandIn, next.Why);
        Assert.Equal(LevePending.HandIn, run.Pending);
    }

    [Fact]
    public void The_last_set_gone_with_the_journal_entry_finishes_the_leve()
    {
        var run = Run(sets: 1);
        run.Accepted = true;
        run.BeginHandIn(Bags(3));

        Assert.Equal(LeveStep.Finished, LeveReconcile.Run(run, inJournal: false, Bags(0), Set).Step);
        Assert.Equal(1, run.ConfirmedSets);
    }

    [Fact]
    public void A_leve_that_left_the_journal_before_any_set_pauses()
    {
        var run = Run();
        run.Accepted = true;

        Assert.Equal(LevePause.LeftJournal, LeveReconcile.Run(run, inJournal: false, Bags(9), Set).Why);
    }

    [Fact]
    public void A_leve_still_in_the_journal_after_every_chosen_set_pauses()
    {
        var run = Run(sets: 1);
        run.Accepted = true;
        run.ConfirmedSets = 1;

        Assert.Equal(LevePause.SetsDone, LeveReconcile.Run(run, inJournal: true, Bags(9), Set).Why);
    }

    [Fact]
    public void An_answered_continuation_with_the_leve_still_there_goes_on_to_the_next_set()
    {
        var run = Run();
        run.Accepted = true;
        run.ConfirmedSets = 1;
        run.BeginContinue();

        Assert.Equal(LeveStep.HandIn, LeveReconcile.Run(run, inJournal: true, Bags(6), Set).Step);
        Assert.Equal(LevePending.None, run.Pending);
    }
}

public sealed class LeveAcceptCheckTests
{
    private const string Urchins = "Lurchin' from Urchins", UrchinsLarge = "Lurchin' from Urchins (L)";
    private static readonly LeveInfo Ordinary = new(1212, 18, 55, [new LeveSlot(5000, 6, false)], 1, 1, 1000, 100);
    private static readonly LeveInfo Large = new(1213, 18, 55, [new LeveSlot(5000, 6, false)], 6, 10, 1000, 100);
    private static readonly Dictionary<string, List<uint>> Names = new() { [Urchins] = [1212], [UrchinsLarge] = [1213], ["Twin Name"] = [1, 2] };

    private static AcceptRefusal Window(LeveInfo leve, string name, IReadOnlyList<string>? offered, int spendable = 20, bool large = false)
        => LeveAcceptCheck.Window(leve, name, offered, n => Names.GetValueOrDefault(n, []), spendable, large);

    private static AcceptRefusal Prompt(LeveInfo leve, string name, string? prompt, bool fits = true)
        => LeveAcceptCheck.Prompt(leve, name, prompt, fits, Names.Keys);

    [Fact]
    public void The_expected_leve_offered_once_within_the_budget_may_be_accepted()
        => Assert.Equal(AcceptRefusal.None, Window(Ordinary, Urchins, ["Other Leve", Urchins]));

    [Fact]
    public void An_ordinary_offer_replaced_by_a_large_scale_one_is_refused()
        => Assert.Equal(AcceptRefusal.NotOffered, Window(Ordinary, Urchins, [UrchinsLarge]));

    [Fact]
    public void A_window_that_cannot_be_read_refuses()
        => Assert.Equal(AcceptRefusal.Unreadable, Window(Ordinary, Urchins, null));

    [Fact]
    public void A_name_two_leves_share_refuses()
        => Assert.Equal(AcceptRefusal.Ambiguous, Window(Ordinary with { Id = 1 }, "Twin Name", ["Twin Name"]));

    [Fact]
    public void Budget_and_large_scale_settings_refuse_before_the_press()
    {
        Assert.Equal(AcceptRefusal.LargeScaleOff, Window(Large, UrchinsLarge, [UrchinsLarge]));
        Assert.Equal(AcceptRefusal.OverBudget, Window(Large, UrchinsLarge, [UrchinsLarge], spendable: 9, large: true));
        Assert.Equal(AcceptRefusal.OverBudget, Window(Ordinary, Urchins, [Urchins], spendable: 0));
    }

    [Fact]
    public void The_confirmation_naming_the_expected_leve_and_cost_may_be_answered()
        => Assert.Equal(AcceptRefusal.None, Prompt(Ordinary, Urchins, $"Use 1 guildleve allowance to accept “{Urchins}”?"));

    [Fact]
    public void A_confirmation_for_the_large_scale_leve_instead_is_refused()
        => Assert.Equal(AcceptRefusal.OtherLeve, Prompt(Ordinary, Urchins, $"Use 10 guildleve allowances to accept “{UrchinsLarge}”?"));

    [Fact]
    public void A_confirmation_with_another_cost_is_refused()
        => Assert.Equal(AcceptRefusal.CostChanged, Prompt(Ordinary, Urchins, $"Use 10 guildleve allowances to accept “{Urchins}”?"));

    [Fact]
    public void A_confirmation_without_a_cost_cannot_be_read()
        => Assert.Equal(AcceptRefusal.Unreadable, Prompt(Ordinary, Urchins, $"Accept “{Urchins}”?"));

    [Fact]
    public void A_question_that_is_not_the_games_acceptance_text_is_not_ours()
    {
        Assert.Equal(AcceptRefusal.NotOurs, Prompt(Ordinary, Urchins, $"Use 1 allowance for “{Urchins}”?", fits: false));
        Assert.Equal(AcceptRefusal.Unreadable, Prompt(Ordinary, Urchins, null));
    }
}

public sealed class LeveContinueTests
{
    [Fact]
    public void Another_set_is_submitted_while_chosen_sets_remain_and_the_bags_hold_it()
        => Assert.Equal(ContinueAnswer.Another, LeveContinue.Decide(chosen: 3, confirmed: 1, nextSetInBags: true));

    [Fact]
    public void Short_of_the_next_set_the_run_pauses_and_never_declines()
        => Assert.Equal(ContinueAnswer.PauseNoStock, LeveContinue.Decide(chosen: 3, confirmed: 1, nextSetInBags: false));

    [Fact]
    public void An_adopted_leve_short_of_a_next_set_it_can_make_puts_the_question_off_and_makes_it()
    {
        Assert.Equal(ContinueAnswer.Later, LeveContinue.Decide(chosen: 3, confirmed: 1, nextSetInBags: false, adopted: true, nextSetProducible: true));
        // One that can't be made, or a leve the run took itself (it stocks every set), still pauses for the player.
        Assert.Equal(ContinueAnswer.PauseNoStock, LeveContinue.Decide(chosen: 3, confirmed: 1, nextSetInBags: false, adopted: true, nextSetProducible: false));
        Assert.Equal(ContinueAnswer.PauseNoStock, LeveContinue.Decide(chosen: 3, confirmed: 1, nextSetInBags: false, adopted: false, nextSetProducible: true));
        // In the bags: the set goes in; every chosen set handed in: never put off, never declined.
        Assert.Equal(ContinueAnswer.Another, LeveContinue.Decide(chosen: 3, confirmed: 1, nextSetInBags: true, adopted: true, nextSetProducible: true));
        Assert.Equal(ContinueAnswer.PauseChosenDone, LeveContinue.Decide(chosen: 3, confirmed: 3, nextSetInBags: false, adopted: true, nextSetProducible: true));
    }

    [Fact]
    public void Asked_again_after_every_chosen_set_the_run_pauses_since_declining_is_off()
        => Assert.Equal(ContinueAnswer.PauseChosenDone, LeveContinue.Decide(chosen: 3, confirmed: 3, nextSetInBags: true));

    [Theory]
    [InlineData("Tradecraft Leves.", 1)]
    [InlineData("Fer­ti­gungs­er­lasse", 1)]
    [InlineData("Leves", -1)]
    [InlineData("Nothing.", -1)]
    public void A_menu_entry_is_chosen_only_by_its_exact_game_text_once(string label, int expected)
    {
        var entries = new[] { "Fieldcraft Leves.", "Tradecraft Leves.", "Large-scale Tradecraft Leves. (Allowances required: 10)", "Fertigungserlasse" };
        var german = new[] { "Sammelerlasse", "Fertigungserlasse" };
        var menu = label.StartsWith("Fer") ? german : entries;

        Assert.Equal(expected, LeveMenu.Find(menu, label));
    }

    [Fact]
    public void Two_entries_with_the_same_text_choose_none()
        => Assert.Equal(-1, LeveMenu.Find(["Yes.", "Yes."], "Yes."));
}

public sealed class LeveWholeStackTests
{
    private static BagStack Stack(int key, uint item, int count, bool hq = false, bool locked = false) => new(key, item, hq, count, locked);
    private static readonly Dictionary<(uint, bool), int> NoneReserved = new();

    [Fact]
    public void Each_slot_takes_one_stack_that_holds_its_whole_count()
    {
        var picks = SlotPicks.ForSetWhole([new LeveSlot(4000, 3, false)], [Stack(1, 4000, 2), Stack(2, 4000, 4)], NoneReserved);

        Assert.Equal([(0, 2, 3)], picks!.Select(p => (p.Slot, p.StackKey, p.Count)));
    }

    [Fact]
    public void No_single_stack_large_enough_gives_no_picks()
        => Assert.Null(SlotPicks.ForSetWhole([new LeveSlot(4000, 3, false)], [Stack(1, 4000, 2), Stack(2, 4000, 2)], NoneReserved));

    [Fact]
    public void Three_identical_rods_take_three_distinct_unprotected_copies()
    {
        var slots = new[] { new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false), new LeveSlot(5000, 1, false) };
        var bags = new[] { Stack(1, 5000, 1, locked: true), Stack(2, 5000, 1), Stack(3, 5000, 1), Stack(4, 5000, 1) };

        Assert.Equal([2, 3, 4], SlotPicks.ForSetWhole(slots, bags, NoneReserved)!.OrderBy(p => p.Slot).Select(p => p.StackKey));
    }

    [Fact]
    public void A_staged_copy_counts_only_from_its_picked_stack_or_when_every_copy_was_eligible()
    {
        var pick = new StagedPick(5000, 1, false, Bag: 1, BagSlot: 3);

        Assert.True(StagedItem.Matches(new StagedItem(5000, 4, false, true, 1, 3), pick, safeCopies: false));
        Assert.False(StagedItem.Matches(new StagedItem(5000, 4, false, true, 1, 4), pick, safeCopies: true));
        // CRP 918: a protected rod among the picker's entries makes an unlinked copy ambiguous.
        Assert.False(StagedItem.Matches(new StagedItem(5000, 1, false, false, 0, -1), pick, safeCopies: false));
        Assert.True(StagedItem.Matches(new StagedItem(5000, 1, false, false, 0, -1), pick, safeCopies: true));
        Assert.False(StagedItem.Matches(new StagedItem(5000, 1, true, true, 1, 3), pick, safeCopies: true));
        Assert.False(StagedItem.Matches(new StagedItem(5000, 0, false, true, 1, 3), pick, safeCopies: true));
    }
}

public sealed class LeveReviewTests
{
    private static readonly DateTime T0 = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
    private static BagStack Stack(int key, uint item, int count, bool hq = false) => new(key, item, hq, count, false);
    private static readonly Dictionary<(uint, bool), int> NoneReserved = new();

    [Fact]
    public void A_phase_runs_out_at_its_hard_deadline_however_often_it_presses()
    {
        var guard = new PhaseGuard();
        guard.Enter(T0, TimeSpan.FromSeconds(20));

        Assert.True(guard.TryPress("open 0"));
        Assert.False(guard.Expired(T0.AddSeconds(19)));
        Assert.True(guard.Expired(T0.AddSeconds(20)));
    }

    [Fact]
    public void Each_action_gets_at_most_two_presses_until_the_next_phase()
    {
        var guard = new PhaseGuard();
        guard.Enter(T0, TimeSpan.FromSeconds(20));

        Assert.True(guard.TryPress("open 0"));
        Assert.True(guard.TryPress("open 0"));
        Assert.False(guard.TryPress("open 0"));
        Assert.True(guard.TryPress("open 1"));
        Assert.Equal("open 0", guard.Exhausted);

        guard.Enter(T0.AddSeconds(5), TimeSpan.FromSeconds(20));
        Assert.True(guard.TryPress("open 0"));
        Assert.Null(guard.Exhausted);
    }

    [Fact]
    public void An_action_can_be_given_a_larger_budget()
    {
        var guard = new PhaseGuard();
        guard.Enter(T0, TimeSpan.FromSeconds(20));
        for (var i = 0; i < 8; i++) Assert.True(guard.TryPress("talk", max: 8));
        Assert.False(guard.TryPress("talk", max: 8));
    }

    [Fact]
    public void A_journal_not_read_yet_waits_and_never_finishes_the_leve()
    {
        var run = new LeveRunState { Leve = 1477, Cost = 1, ChosenSets = 3, Accepted = true, ConfirmedSets = 1 };
        var next = LeveReconcile.Run(run, journalReady: false, inJournal: false, new Dictionary<uint, int> { [4000] = 6 }, new Dictionary<uint, int> { [4000] = 3 });

        Assert.Equal(LeveStep.Wait, next.Step);
        Assert.Equal(1, run.ConfirmedSets);
    }

    [Fact]
    public void Bags_not_loaded_wait_and_never_count_as_gone()
    {
        var run = new LeveRunState { Leve = 1477, Cost = 1, ChosenSets = 3, Accepted = true };
        run.BeginHandIn(new Dictionary<uint, int> { [4000] = 9 });

        Assert.Equal(LeveStep.Wait, LeveReconcile.Run(run, journalReady: true, inJournal: true, bags: null, new Dictionary<uint, int> { [4000] = 3 }).Step);
        Assert.Equal(LevePending.HandIn, run.Pending);
    }

    [Fact]
    public void A_normal_slot_takes_only_normal_quality_unless_high_quality_is_allowed()
    {
        var bags = new[] { Stack(1, 7000, 3, hq: true), Stack(2, 7000, 1) };
        var slots = new[] { new LeveSlot(7000, 1, false), new LeveSlot(7000, 1, false) };

        Assert.Null(SlotPicks.ForSetWhole(slots, bags, NoneReserved));
        Assert.Equal([2, 1], SlotPicks.ForSetWhole(slots, bags, NoneReserved, hqForNormal: true)!.Select(p => p.StackKey));
    }

    [Fact]
    public void Without_high_quality_for_normal_slots_the_start_check_lists_the_normal_shortfall()
    {
        var leve = new LeveInfo(1477, 15, 40, [new LeveSlot(4000, 1, false)], 3, 1, 1000, 100);
        var bags = new[] { Stack(1, 4000, 2, hq: true), Stack(2, 4000, 2) };

        var off = LeveStart.Check(leve, 3, bags, NoneReserved);
        var on = LeveStart.Check(leve, 3, bags, NoneReserved, hqForNormal: true);

        Assert.Equal(1, off.Missing[4000]);
        Assert.True(on.CanStart);
        Assert.Equal(1, on.HighQualityUsed);
    }

    [Fact]
    public void A_two_item_set_whose_removals_arrive_a_frame_apart_waits_until_both_went()
    {
        var before = new Dictionary<uint, int> { [1] = 5, [2] = 5 };
        var set = new Dictionary<uint, int> { [1] = 2, [2] = 1 };
        var half = new Dictionary<uint, int> { [1] = 3, [2] = 5 };
        var both = new Dictionary<uint, int> { [1] = 3, [2] = 4 };

        Assert.Equal(SetReceipt.NotYet, SetReceipts.Check(before, half, set, atDeadline: false));
        Assert.Equal(SetReceipt.Unexpected, SetReceipts.Check(before, half, set, atDeadline: true));
        Assert.Equal(SetReceipt.HandedIn, SetReceipts.Check(before, both, set, atDeadline: false));
        Assert.Equal(SetReceipt.NotYet, SetReceipts.Check(before, before, set, atDeadline: true));
    }
}

public sealed class LeveSecondReviewTests
{
    private static readonly DateTime T0 = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_press_counts_only_once_it_was_fired()
    {
        var guard = new PhaseGuard();
        guard.Enter(T0, TimeSpan.FromSeconds(20));

        // The window wasn't ready on these frames: asked, nothing fired, nothing counted.
        for (var i = 0; i < 5; i++) Assert.True(guard.CanPress("pick 0", T0.AddSeconds(i * 0.1)));
        guard.Pressed("pick 0", T0.AddSeconds(1));
        guard.Pressed("pick 0", T0.AddSeconds(5));

        Assert.False(guard.CanPress("pick 0", T0.AddSeconds(10)));
        Assert.Equal("pick 0", guard.Exhausted);
    }

    [Fact]
    public void After_a_fired_press_the_next_waits_for_its_gap()
    {
        var guard = new PhaseGuard();
        guard.Enter(T0, TimeSpan.FromSeconds(20));
        guard.Pressed("open 0", T0);

        Assert.False(guard.CanPress("open 0", T0.AddSeconds(2.9), gap: TimeSpan.FromSeconds(3)));
        Assert.Null(guard.Exhausted);
        Assert.True(guard.CanPress("open 0", T0.AddSeconds(3), gap: TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public void The_last_press_gets_its_time_before_the_budget_counts_as_spent()
    {
        var guard = new PhaseGuard();
        guard.Enter(T0, TimeSpan.FromSeconds(20));
        guard.Pressed("menu", T0);

        Assert.False(guard.CanPress("menu", T0.AddSeconds(1), max: 1, gap: TimeSpan.FromSeconds(3)));
        Assert.Null(guard.Exhausted);
        Assert.False(guard.CanPress("menu", T0.AddSeconds(3), max: 1, gap: TimeSpan.FromSeconds(3)));
        Assert.Equal("menu", guard.Exhausted);
    }

    [Theory]
    [InlineData(true, true, 2.9, false)]
    [InlineData(true, true, 3.0, true)]
    [InlineData(false, true, 10, false)]
    [InlineData(true, false, 10, false)]
    public void The_journal_counts_as_read_once_logged_in_with_the_quest_manager_after_a_settle(bool loggedIn, bool manager, double seconds, bool ready)
        => Assert.Equal(ready, LeveRules.JournalReady(loggedIn, manager, TimeSpan.FromSeconds(seconds)));

    [Theory]
    [InlineData(new[] { false }, new[] { false }, false, false)] // nothing high quality picked: the question is about an item the run didn't choose
    [InlineData(new[] { false }, new[] { false }, true, false)]
    [InlineData(new[] { true }, new[] { true }, false, true)]    // the window asked for HQ in that slot
    [InlineData(new[] { true }, new[] { false }, false, false)]  // HQ in a normal slot needs the setting
    [InlineData(new[] { true }, new[] { false }, true, true)]
    [InlineData(new[] { true, true }, new[] { true, false }, false, false)]
    public void The_high_quality_question_is_answered_yes_only_for_high_quality_the_set_may_hand_in(bool[] pickedHq, bool[] askedHq, bool hqForNormal, bool yes)
        => Assert.Equal(yes, LeveRules.QualityYes(pickedHq, askedHq, hqForNormal));

    [Theory]
    [InlineData(15, false, false)]
    [InlineData(16, false, true)]
    [InlineData(16, true, false)] // A band run's finished leve the journal hasn't dropped yet leaves room.
    [InlineData(17, true, true)]
    public void The_journal_is_full_at_the_games_cap_not_counting_a_finished_leve_still_listed(int listed, bool finishedStillListed, bool full)
        => Assert.Equal(full, LeveRules.JournalFull(listed, finishedStillListed));
}
