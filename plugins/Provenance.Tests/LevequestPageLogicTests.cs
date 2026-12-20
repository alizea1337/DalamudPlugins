using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Character;
using Provenance.Modules.Levequests.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The levequest page's logic: the sheet rows as leves (values from the game's Leve and CraftLeve sheets, patch 7.x),
/// the counters' unlocks, the band list and the Character page's offer.
/// </summary>
public sealed class LevequestPageLogicTests
{
    private const uint Crp = 8, Cul = 15, Fsh = 18;

    // ---- sheet rows

    [Fact]
    public void Coffee_biscuits_are_three_per_set_three_sets_for_a_culinarian()
    {
        // Leve 1477: ClassJobCategory 16, level 78, CraftLeve Repeats 2, 3 × item 27878.
        var leve = LeveRows.Info(1477, category: 16, level: 78, [(27878, 3), (0, 0), (0, 0), (0, 0)], repeats: 2, cost: 1, exp: 258410, gil: 1310);

        Assert.NotNull(leve);
        Assert.Equal(Cul, leve!.Job);
        Assert.Equal(3, leve.Sets);
        Assert.Equal([new LeveSlot(27878, 3, false)], leve.Slots);
        Assert.False(leve.LargeScale);
    }

    [Fact]
    public void A_large_scale_carpenter_leve_keeps_its_three_identical_slots()
    {
        // Leve 918: category 9, level 52, ten allowances, 1 × item 11911 in each of three slots.
        var leve = LeveRows.Info(918, category: 9, level: 52, [(11911, 1), (11911, 1), (11911, 1), (0, 0)], repeats: 0, cost: 10, exp: 1921700, gil: 3744)!;

        Assert.Equal(Crp, leve.Job);
        Assert.Equal(3, leve.Slots.Count);
        Assert.All(leve.Slots, s => Assert.Equal(new LeveSlot(11911, 1, false), s));
        Assert.Equal(1, leve.Sets);
        Assert.True(leve.LargeScale);
    }

    [Fact]
    public void Fisher_leves_come_from_category_19()
    {
        // Leve 1213: six sets of six; leve 1807: nine in one set.
        var temple = LeveRows.Info(1213, category: 19, level: 50, [(12720, 6), (0, 0)], repeats: 5, cost: 10, exp: 963302, gil: 1050)!;
        var tuliyollal = LeveRows.Info(1807, category: 19, level: 98, [(43843, 9)], repeats: 0, cost: 1, exp: 7606049, gil: 2660)!;

        Assert.Equal(Fsh, temple.Job);
        Assert.Equal(6, temple.Sets);
        Assert.Equal([new LeveSlot(12720, 6, false)], temple.Slots);
        Assert.Equal(Fsh, tuliyollal.Job);
        Assert.Equal(1, tuliyollal.Sets);
    }

    [Fact]
    public void Nine_units_in_one_set_for_a_culinarian_in_Tuliyollal()
    {
        // Leve 1758: category 16, level 90, 9 × item 43972, no further sets.
        var leve = LeveRows.Info(1758, category: 16, level: 90, [(43972, 9), (0, 0), (0, 0), (0, 0)], repeats: 0, cost: 1, exp: 1440660, gil: 2530)!;

        Assert.Equal(Cul, leve.Job);
        Assert.Equal([new LeveSlot(43972, 9, false)], leve.Slots);
        Assert.Equal(1, leve.Sets);
    }

    [Theory]
    [InlineData(2u)]    // Miner field leve
    [InlineData(3u)]    // Botanist field leve
    [InlineData(1u)]    // all classes
    [InlineData(17u)]   // the gatherers' category
    public void Leves_of_other_categories_are_not_delivery_leves(uint category)
        => Assert.Null(LeveRows.Info(5, category, 10, [(5361, 1)], 0, 1, 100, 10));

    [Fact]
    public void A_row_without_items_is_not_a_delivery_leve()
        => Assert.Null(LeveRows.Info(5, 9, 10, [(0, 0)], 0, 1, 100, 10));

    // ---- unlocks

    private const uint Bentbranch = 65756, Swiftperch = 66229, Horizon = 66223, Hawthorne = 65757, Ishgard = 67642, Kugane = 68457;
    private const uint SpiritholdBroken = 65665, JustDeserts = 66005, WayDownInTheHole = 65856, BetterHalf = 67118, FarEdgeOfFate = 67895;

    private static readonly QuestGate[] Starters =
    [
        new(Bentbranch, 10, UnlockClasses.WarOrMagic, [SpiritholdBroken], false),
        new(Swiftperch, 10, UnlockClasses.WarOrMagic, [JustDeserts], false),
        new(Horizon, 10, UnlockClasses.WarOrMagic, [WayDownInTheHole], false),
    ];

    private static readonly CounterUnlock Gridania = new(39, Starters, BattleTrial: true);
    private static readonly CounterUnlock HawthorneHut = new(107, [new(Hawthorne, 15, UnlockClasses.WarOrMagic, [Swiftperch, Bentbranch, Horizon], true)], BattleTrial: true);
    private static readonly CounterUnlock Foundation = new(2300, [new(Ishgard, 50, UnlockClasses.Any, [BetterHalf], false)], BattleTrial: false);
    private static readonly CounterUnlock KuganeCounter = new(2404, [new(Kugane, 60, UnlockClasses.HandOrLand, [FarEdgeOfFate], false)], BattleTrial: false);

    private static CounterStatus Status(CounterUnlock counter, uint[] complete, uint[]? accepted = null, int warOrMagic = 0, int any = 0, int handOrLand = 0)
        => LeveUnlocks.Status(counter, complete.Contains, (accepted ?? []).Contains, classes => classes switch
        {
            UnlockClasses.WarOrMagic => warOrMagic,
            UnlockClasses.HandOrLand => handOrLand,
            _ => any,
        });

    [Fact]
    public void A_counters_own_starter_route_opens_it()
        => Assert.Equal(UnlockState.Open, Status(Gridania, [Bentbranch]).State);

    [Fact]
    public void Another_citys_starter_route_probably_opens_a_starter_counter_unconfirmed()
    {
        // Unconfirmed: the sheets tie Gridania's counters to Leves of Bentbranch alone; the research says any one starter
        // route does. Shown as "probably open" until a report confirms it.
        var status = Status(Gridania, [Swiftperch]);

        Assert.Equal(UnlockState.ProbablyOpen, status.State);
        Assert.Equal(CounterAccess.ProbablyOpen, LeveUnlocks.Access(status.State));
    }

    [Fact]
    public void A_counter_without_a_known_unlock_quest_is_unknown_not_open()
    {
        var status = Status(new CounterUnlock(39, [], BattleTrial: false), [Bentbranch]);

        Assert.Equal(UnlockState.Unknown, status.State);
        Assert.Equal(CounterAccess.Unknown, LeveUnlocks.Access(status.State));
    }

    [Fact]
    public void Without_a_starter_the_route_of_the_city_whose_story_is_done_is_next_and_its_battle_trial_is_the_players()
    {
        var status = Status(Gridania, [JustDeserts], warOrMagic: 12);

        Assert.Equal(UnlockState.NeedsBattleTrial, status.State);
        Assert.Equal(Swiftperch, status.Quest);
    }

    [Fact]
    public void A_battle_class_below_the_quest_level_is_the_blocker()
    {
        var status = Status(Gridania, [JustDeserts], warOrMagic: 8);

        Assert.Equal(UnlockState.NeedsLevel, status.State);
        Assert.Equal(10, status.Level);
    }

    [Fact]
    public void Without_any_city_story_the_missing_quest_is_named()
    {
        var status = Status(Gridania, [], warOrMagic: 30);

        Assert.Equal(UnlockState.NeedsQuest, status.State);
        Assert.Equal(Bentbranch, status.Quest);
        Assert.Equal(SpiritholdBroken, status.Missing);
    }

    [Fact]
    public void A_camp_quest_needs_any_one_starter_route_before_it()
    {
        Assert.Equal(UnlockState.NeedsQuest, Status(HawthorneHut, [], warOrMagic: 20).State);
        Assert.Equal(UnlockState.NeedsBattleTrial, Status(HawthorneHut, [Horizon], warOrMagic: 20).State);
    }

    [Fact]
    public void An_accepted_unlock_quest_is_under_way()
    {
        var status = Status(Foundation, [BetterHalf], accepted: [Ishgard], any: 60);

        Assert.Equal(UnlockState.Accepted, status.State);
        Assert.Equal(Ishgard, status.Quest);
    }

    [Fact]
    public void An_expansion_counter_is_a_talk_once_the_story_and_level_are_there()
    {
        Assert.Equal(UnlockState.Available, Status(KuganeCounter, [FarEdgeOfFate], handOrLand: 60).State);
        Assert.Equal(UnlockState.NeedsLevel, Status(KuganeCounter, [FarEdgeOfFate], handOrLand: 59, any: 90).State);
        var story = Status(KuganeCounter, [], handOrLand: 70);
        Assert.Equal(UnlockState.NeedsQuest, story.State);
        Assert.Equal(FarEdgeOfFate, story.Missing);
    }

    [Fact]
    public void The_next_unlock_is_the_lowest_counter_not_yet_open()
    {
        var statuses = new[]
        {
            Status(KuganeCounter, [FarEdgeOfFate], handOrLand: 60),
            Status(Gridania, [Bentbranch]),
            Status(Foundation, [BetterHalf], any: 55),
        };

        Assert.Equal(2300u, LeveUnlocks.Next(statuses)?.Counter.Counter);
        Assert.Null(LeveUnlocks.Next([Status(Gridania, [Bentbranch])]));
    }

    // ---- bands

    private static LeveInfo Leve(uint id, uint job, int level, uint item = 5000)
        => new(id, job, level, [new LeveSlot(item, 1, false)], 1, 1, Exp: 1000, Gil: 100);

    [Fact]
    public void Each_band_counts_what_the_class_can_do_and_what_is_missing()
    {
        var leves = new[]
        {
            new LeveListing(Leve(1, Crp, 1), Counter: 39),
            new LeveListing(Leve(2, Crp, 5), Counter: 39),
            new LeveListing(Leve(3, Crp, 10), Counter: 94),
            new LeveListing(Leve(4, Crp, 50), Counter: 2300),
            new LeveListing(Leve(5, Crp, 58, item: 7000), Counter: 2300),
            new LeveListing(Leve(6, Crp, 52, item: 8000), Counter: 2300),
            new LeveListing(Leve(7, Crp, 54, item: 9000), Counter: 2300),
            new LeveListing(Leve(8, Cul, 50), Counter: 2300),
        };
        var rows = LeveBandSummary.For(Crp, level: 55, leves, counter: c => c == 94 ? CounterAccess.Locked : CounterAccess.Open,
            recipe: l => l.Slots[0].ItemId switch { 8000 => RecipeState.NeedsBook, 9000 => RecipeState.NoRecipe, _ => RecipeState.Ready },
            stocked: l => l.Id == 1);

        Assert.Equal([1, 10, 50], rows.Select(r => r.Band));
        var first = rows[0];
        Assert.Equal((2, 2, 1), (first.Total, first.Doable, first.Ready));
        Assert.Equal([39u], first.Counters);
        Assert.Equal(1, rows[1].Locked);
        Assert.Equal(0, rows[1].Doable);
        var fifty = rows[2];
        Assert.Equal((4, 1, 1, 1, 1), (fifty.Total, fifty.Doable, fifty.TooHigh, fifty.NeedBook, fifty.NoRecipe));
    }

    [Fact]
    public void Leves_at_a_counter_that_cant_be_told_are_never_doable_and_probable_ones_are_counted_apart()
    {
        var leves = new[]
        {
            new LeveListing(Leve(1, Crp, 1), Counter: 39),
            new LeveListing(Leve(2, Crp, 5), Counter: 90),
            new LeveListing(Leve(3, Crp, 5), Counter: 777),
        };
        var rows = LeveBandSummary.For(Crp, 10, leves, c => c switch { 39 => CounterAccess.Open, 90 => CounterAccess.ProbablyOpen, _ => CounterAccess.Unknown },
            _ => RecipeState.Ready, _ => false);

        var band = Assert.Single(rows);
        Assert.Equal((3, 2, 1, 1, 0), (band.Total, band.Doable, band.Probable, band.Unknown, band.Locked));
    }

    [Fact]
    public void Leves_at_an_open_counter_the_character_cant_travel_to_are_not_doable_and_are_counted_apart()
    {
        var leves = new[]
        {
            new LeveListing(Leve(1, Crp, 1), Counter: 39),
            new LeveListing(Leve(2, Crp, 5), Counter: 271),
        };
        var rows = LeveBandSummary.For(Crp, 10, leves, c => c == 271 ? CounterAccess.Unreachable : CounterAccess.Open, _ => RecipeState.Ready, _ => false);

        var band = Assert.Single(rows);
        Assert.Equal((2, 1, 1, 0), (band.Total, band.Doable, band.Unreachable, band.Locked));
        Assert.False(LeveOffer.Available(Crp, 5, [leves[1]], _ => CounterAccess.Unreachable, _ => RecipeState.Ready, 10, 0, []));
    }

    [Theory]
    [InlineData(CounterAccess.Open, false, CounterAccess.Unreachable)]
    [InlineData(CounterAccess.ProbablyOpen, false, CounterAccess.Unreachable)]
    [InlineData(CounterAccess.Open, true, CounterAccess.Open)]
    [InlineData(CounterAccess.ProbablyOpen, true, CounterAccess.ProbablyOpen)]
    [InlineData(CounterAccess.Locked, false, CounterAccess.Locked)]
    [InlineData(CounterAccess.Unknown, false, CounterAccess.Unknown)]
    public void Only_an_open_counter_the_trip_cant_reach_becomes_unreachable(CounterAccess access, bool reachable, CounterAccess expected)
        => Assert.Equal(expected, LeveUnlocks.WithTrip(access, reachable));

    [Theory]
    [InlineData(1, 1)]
    [InlineData(10, 10)]
    [InlineData(50, 50)]
    [InlineData(60, 60)]
    [InlineData(90, 90)]
    [InlineData(98, 90)]
    public void A_leve_on_a_boundary_lands_in_one_band_only(int level, int band)
    {
        var rows = LeveBandSummary.For(Crp, 100, [new LeveListing(Leve(1, Crp, level), 1)], _ => CounterAccess.Open, _ => RecipeState.Ready, _ => false);

        Assert.Equal([band], rows.Select(r => r.Band));
        Assert.Equal(1, rows.Sum(r => r.Total));
    }

    // ---- the Character page's offer

    private static readonly LeveListing[] Offerable =
    [
        new(Leve(1, Cul, 80), Counter: 3706),
        new(Leve(2, Cul, 84), Counter: 3706),
        new(Leve(3, Cul, 90), Counter: 4504),
    ];

    private static bool Offer(uint job, int level, Func<uint, CounterAccess>? counter = null, Func<LeveInfo, RecipeState>? recipe = null,
        int allowances = 10, int reserve = 0, JournalLeve[]? journal = null)
        => LeveOffer.Available(job, level, Offerable, counter ?? (_ => CounterAccess.Open), recipe ?? (_ => RecipeState.Ready), allowances, reserve, journal ?? []);

    [Fact]
    public void Leves_are_offered_when_the_bands_counter_is_open_and_a_leve_is_at_or_below_the_level()
    {
        Assert.True(Offer(Cul, 82));
        Assert.True(Offer(Cul, 82, counter: _ => CounterAccess.ProbablyOpen));
        Assert.False(Offer(Cul, 82, counter: c => c == 3706 ? CounterAccess.Locked : CounterAccess.Open));
        Assert.False(Offer(Cul, 82, counter: _ => CounterAccess.Unknown));
        Assert.False(Offer(Crp, 82));
        Assert.False(Offer(16, 82));
    }

    [Fact]
    public void No_offer_when_no_leve_of_the_band_can_be_crafted()
    {
        Assert.False(Offer(Cul, 82, recipe: _ => RecipeState.NeedsBook));
        Assert.False(Offer(Cul, 82, recipe: _ => RecipeState.NoRecipe));
        Assert.True(Offer(Cul, 82, recipe: l => l.Id == 1 ? RecipeState.Ready : RecipeState.NeedsBook));
    }

    [Fact]
    public void Without_allowances_above_the_reserve_only_a_leve_of_the_class_already_in_the_journal_is_offered()
    {
        Assert.False(Offer(Cul, 82, allowances: 0, journal: [new JournalLeve(918, Crp)]));
        Assert.False(Offer(Cul, 82, allowances: 5, reserve: 5));
        Assert.True(Offer(Cul, 82, allowances: 6, reserve: 5));
        Assert.True(Offer(Cul, 82, allowances: 0, journal: [new JournalLeve(2, Cul)]));
    }

    [Fact]
    public void The_offer_lists_every_source_with_the_daily_ones_first_in_their_order()
    {
        var sources = new[] { ("cosmic", false), ("company", true), ("leves", false), ("tribe", true) };

        var ordered = ExperienceOrder.DailyFirst(sources, s => s.Item2).Select(s => s.Item1);

        Assert.Equal(["company", "tribe", "cosmic", "leves"], ordered);
    }

    // ---- adoption

    [Fact]
    public void A_journal_leve_that_is_not_a_delivery_leve_is_left_alone_as_such()
    {
        var journal = new[] { new JournalLeve(1477, Cul), new JournalLeve(1, 0), new JournalLeve(918, Crp) };

        var sorted = LeveAdoption.Sort(journal, runJob: Cul, isDelivery: id => id != 1);

        Assert.Equal([1477u], sorted.Adopted.Select(l => l.Id));
        Assert.Equal([(1u, LeftReason.NotDelivery), (918u, LeftReason.OtherClass)], sorted.Left.Select(l => (l.Leve.Id, l.Reason)));
    }
}
