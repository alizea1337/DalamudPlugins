using System.Collections.Generic;
using System.Linq;
using Provenance.Modules.Levequests.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>What the compact card shows of a levequest run: the leves likely to come next and how far along it is.</summary>
public sealed class LeveRunViewTests
{
    private const uint Crp = 8, Cul = 15;

    private static LeveInfo Leve(uint id, int level, uint exp = 1000, int cost = 1, uint job = Crp, int sets = 1)
        => new(id, job, level, [new LeveSlot(5000 + id, 1, false)], sets, cost, exp, 100);

    private static List<uint> Upcoming(IEnumerable<LeveInfo> leves, int spendable = 10, int level = 55, int band = 50, int target = 0,
        IEnumerable<JournalLeve>? journal = null, IEnumerable<uint>? skip = null, bool largeScale = false)
        => LeveRunView.Upcoming(Crp, band, level, target, leves.Select(l => new LeveListing(l, 1)).ToList(), _ => CounterAccess.Open,
                _ => RecipeState.Ready, journal ?? [], spendable, largeScale, (skip ?? []).ToHashSet())
            .Select(l => l.Id).ToList();

    [Fact]
    public void The_class_journal_leves_of_the_band_come_first_then_the_most_experience_per_allowance()
    {
        var leves = new[] { Leve(1, 50, exp: 500), Leve(2, 52, exp: 2000), Leve(3, 54, exp: 1000) };
        Assert.Equal([1, 2, 3], Upcoming(leves, journal: [new JournalLeve(1, Crp)]));
    }

    [Fact]
    public void Only_as_many_leves_as_the_allowances_pay_for_and_a_journal_leve_costs_none()
    {
        var leves = new[] { Leve(1, 50, exp: 100), Leve(2, 52, exp: 3000), Leve(3, 54, exp: 2000), Leve(4, 53, exp: 1000) };
        Assert.Equal([1, 2, 3], Upcoming(leves, spendable: 2, journal: [new JournalLeve(1, Crp)]));
        Assert.Empty(Upcoming(leves, spendable: 0));
    }

    [Fact]
    public void A_dearer_leve_past_the_budget_is_passed_over_for_a_cheaper_one_after_it()
    {
        var leves = new[] { Leve(1, 50, exp: 30000, cost: 10), Leve(2, 52, exp: 1000) };
        Assert.Equal([2], Upcoming(leves, spendable: 5, largeScale: true));
    }

    [Fact]
    public void The_current_leve_the_finished_ones_and_other_classes_or_bands_are_left_out()
    {
        var leves = new[] { Leve(1, 50), Leve(2, 52), Leve(3, 54), Leve(4, 41), Leve(5, 51, job: Cul) };
        Assert.Equal([3], Upcoming(leves, skip: [1, 2], journal: [new JournalLeve(1, Crp), new JournalLeve(5, Cul)]));
    }

    [Fact]
    public void Nothing_comes_next_once_the_class_reached_its_target_level()
        => Assert.Empty(Upcoming([Leve(1, 50)], level: 60, band: 50, target: 60));

    [Fact]
    public void A_single_leve_counts_the_sets_handed_in()
    {
        var progress = LeveRunView.Progress(new LeveRunState { Leve = 1, ChosenSets = 3, ConfirmedSets = 1 }, upcoming: 0);
        Assert.Equal((1, 3), (progress.Done, progress.Total));
        Assert.Equal(1 / 3f, progress.Fraction!.Value, 3);
    }

    [Fact]
    public void A_band_run_counts_finished_leves_of_the_finished_the_current_and_the_upcoming_ones()
    {
        var state = new LeveRunState { Band = 50, Leve = 3, ChosenSets = 2, ConfirmedSets = 1, Finished = 2, FinishedLeves = [1, 2] };
        var progress = LeveRunView.Progress(state, upcoming: 3);
        Assert.Equal((2, 6), (progress.Done, progress.Total));
        // The current leve's handed-in sets move the bar part of the way.
        Assert.Equal(2.5f / 6, progress.Fraction!.Value, 3);
    }

    [Fact]
    public void Between_two_leves_of_a_band_run_the_finished_one_isnt_counted_again()
    {
        var state = new LeveRunState { Band = 50, Leve = 2, ChosenSets = 1, ConfirmedSets = 1, Finished = 2, FinishedLeves = [1, 2] };
        var progress = LeveRunView.Progress(state, upcoming: 2);
        Assert.Equal((2, 4), (progress.Done, progress.Total));
        Assert.Equal(0.5f, progress.Fraction!.Value, 3);
    }

    [Fact]
    public void A_run_with_nothing_counted_yet_has_no_bar()
        => Assert.Null(LeveRunView.Progress(new LeveRunState { Band = 50 }, upcoming: 0).Fraction);

    [Theory]
    [InlineData(false, false, 7)]
    [InlineData(true, false, 8)]
    [InlineData(false, true, 8)]
    public void After_the_current_leve_the_run_may_spend_what_its_limit_and_reserve_leave_less_the_current_leves_cost(bool accepted, bool inJournal, int expected)
    {
        var state = new LeveRunState { Leve = 4, Cost = 1, Limit = 10, Spent = 2, Accepted = accepted };
        Assert.Equal(expected, LeveRunView.SpendableAfter(state, allowances: 30, reserve: 0, currentInJournal: inJournal));
        Assert.Equal(0, LeveRunView.SpendableAfter(state, allowances: 5, reserve: 5, currentInJournal: false));
    }
}
