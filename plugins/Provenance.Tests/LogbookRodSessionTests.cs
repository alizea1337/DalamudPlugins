using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public partial class LogbookSessionTests
{
    private static readonly RodMatch Hole = new(35, 2585, false);
    private static readonly LogEntry Shad = new(510, 1550, 18, 12, "Shad");
    private static readonly LogEntry Perch = new(511, 1551, 18, 14, "Perch");
    private static readonly LogEntry Carp = new(512, 1552, 18, 17, "Carp");
    private static readonly LogEntry Trout = new(513, 1553, 18, 18, "Trout");
    private static readonly LogEntry Eel = new(514, 1554, 18, 19, "Eel");
    private static readonly LogEntry Cod = new(515, 1555, 18, 20, "Cod");

    private sealed class RodWorker : Worker, IFishingLogWorker
    {
        public readonly HashSet<uint> Catches = [];
        public int CompanionSlots { get; set; } = 7;
        public LogEntry? LastInspected { get; private set; }
        public readonly Dictionary<uint, int> Checks = [], Inspections = [];
        bool? ILogWorker.Recorded(LogEntry entry)
        {
            Checks[entry.Id] = Checks.GetValueOrDefault(entry.Id) + 1;
            return Recorded(entry);
        }
        LogOpportunity ILogWorker.Inspect(LogEntry entry, DateTimeOffset now)
        {
            Inspections[entry.Id] = Inspections.GetValueOrDefault(entry.Id) + 1;
            LastInspected = entry;
            return Inspect(entry, now);
        }
        public LogEntry[] Companions = [];
        public bool Landed(LogEntry companion) => Catches.Contains(companion.ItemId);
        public void BeginVisit(LogEntry lead, int startingGil, RodMatch rod, IReadOnlyList<LogEntry> companions)
        {
            Assert.Equal(Hole, rod);
            Companions = companions.ToArray();
            Begin(lead, startingGil);
        }
    }

    // A cold survey can span frames. Make changes only after the last original route has been observed.
    private static void SurveyRod(LogSession run, RodWorker worker, LogEntry last)
    {
        worker.Inspections.Clear();
        for (var i = 0; i < 8 && !worker.Inspections.ContainsKey(last.Id); i++) run.Tick(Now, 134);
        Assert.Equal(1, worker.Inspections[last.Id]);
        Assert.Equal(last, worker.LastInspected);
        Assert.Empty(worker.Starts);
    }

    private static void SetRodPrices(RodWorker worker, int shad, int perch, int carp)
    {
        worker.Routes[Shad.Id] = worker.Routes[Shad.Id] with { TravelCost = shad };
        worker.Routes[Perch.Id] = worker.Routes[Perch.Id] with { TravelCost = perch };
        worker.Routes[Carp.Id] = worker.Routes[Carp.Id] with { TravelCost = carp };
    }

    private static RodWorker RodTrip() => new()
    {
        InSections = true,
        Routes = { [Shad.Id] = new(10, Rod: new(Hole)), [Perch.Id] = new(10, Rod: new(Hole)), [Carp.Id] = new(10, Rod: new(Hole)) },
    };

    [Fact]
    public void A_shared_hole_leads_a_singleton_at_the_same_cost_but_never_an_extra_trip()
    {
        foreach (var cost in new[] { 10, 9 })
        {
            var worker = RodTrip();
            worker.Routes[Shad.Id] = new(cost, Rod: new(Hole with { Spot = 51 }));
            var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp);
            Go(run, Now);
            Assert.Equal(cost == 10 ? Perch : Shad, run.Current);
            if (cost == 10) Assert.Equal([Carp], worker.Companions);
            else Assert.Empty(worker.Companions);
        }
    }

    [Theory]
    [InlineData(51u)]
    [InlineData(35u)]
    public void Companions_can_share_the_original_remote_hole_but_cannot_choose_a_different_arrival(uint first)
    {
        var worker = RodTrip();
        foreach (var entry in new[] { Shad, Perch, Carp })
        {
            var hole = entry == Shad ? first : Hole.Spot;
            var fish = FishCases.Straight with { ItemId = entry.ItemId, Spots = [hole], Bait = Hole.Bait };
            var spot = SpotChoice.ForOneCatch(new(entry.ItemId, hole, false, TimeSpan.Zero, TimeSpan.MaxValue, false, 0), fish, null);
            worker.Routes[entry.Id] = new(10_000, Rod: RodOptions.For(fish, spot, [spot]));
        }
        var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp);
        Go(run, Now);
        Assert.Equal(Shad, run.Current);
        if (first == Hole.Spot) Assert.Equal([Perch, Carp], worker.Companions);
        else Assert.Empty(worker.Companions);
    }

    [Theory]
    [InlineData("dearer")]
    [InlineData("cheaper singleton")]
    [InlineData("different bait")]
    [InlineData("companion recorded")]
    [InlineData("only the lead fits")]
    [InlineData("lost the last slot")]
    public void A_promoted_tie_must_still_beat_the_original_singleton_when_leaving(string change)
    {
        var worker = RodTrip();
        worker.Routes[Shad.Id] = new(10, Rod: new(Hole with { Spot = 51 }));
        if (change == "only the lead fits") worker.CompanionSlots = 0;
        var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp);
        SurveyRod(run, worker, Carp);
        if (change == "lost the last slot") worker.CompanionSlots = 0;
        if (change == "dearer") worker.Routes[Perch.Id] = new(50, Rod: new(Hole));
        if (change == "cheaper singleton") worker.Routes[Shad.Id] = new(9, Rod: new(Hole with { Spot = 51 }));
        if (change == "different bait") worker.Routes[Carp.Id] = new(10, Rod: new(Hole with { Bait = 777 }));
        if (change == "companion recorded") worker.Credit[Carp.Id] = true;
        Go(run, Now);
        Assert.Equal(Shad, run.Current);
        Assert.Empty(worker.Companions);
        Assert.Single(worker.Starts);
    }

    [Fact]
    public void One_spare_slot_keeps_the_earlier_pair_ahead_of_a_larger_group()
    {
        var worker = RodTrip();
        worker.CompanionSlots = 1;
        var other = Hole with { Spot = 51 };
        worker.Routes[Carp.Id] = worker.Routes[Trout.Id] = worker.Routes[Eel.Id] = new(10, Rod: new(other));
        var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp, Trout, Eel);
        Go(run, Now);
        Assert.Equal(Shad, run.Current);
        Assert.Equal([Perch], worker.Companions);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    public void The_visit_only_tracks_companions_that_can_fit(int spare, int expected)
    {
        var worker = RodTrip();
        worker.CompanionSlots = spare;
        var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp);
        Go(run, Now);
        Assert.Equal(Shad, run.Current);
        Assert.Equal(expected, worker.Companions.Length);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(1, false)]
    public void A_cheaper_group_beats_a_larger_or_full_group_after_a_three_way_tie(int spare, bool cheaperPair)
    {
        var worker = RodTrip();
        worker.CompanionSlots = spare;
        var other = Hole with { Spot = 51 };
        worker.Routes[Shad.Id] = new(10, Rod: new(Hole with { Spot = 65 }));
        worker.Routes[Perch.Id] = worker.Routes[Carp.Id] = new(10, Rod: new(cheaperPair ? Hole : other));
        worker.Routes[Trout.Id] = worker.Routes[Eel.Id] = worker.Routes[Cod.Id] = new(10, Rod: new(cheaperPair ? other : Hole));
        var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp, Trout, Eel, Cod);
        SurveyRod(run, worker, Cod);
        if (cheaperPair)
            worker.Routes[Perch.Id] = worker.Routes[Carp.Id] = new(9, Rod: new(Hole));
        else
            worker.Routes[Trout.Id] = worker.Routes[Eel.Id] = worker.Routes[Cod.Id] = new(9, Rod: new(Hole));
        Go(run, Now);
        Assert.Equal(cheaperPair ? Perch : Trout, run.Current);
        Assert.Equal(cheaperPair ? Carp : Eel, Assert.Single(worker.Companions));
        Assert.Single(worker.Starts);
    }

    [Theory]
    [InlineData(12, 11, false, true)]
    [InlineData(12, 11, true, true)]
    [InlineData(12, 12, true, true)]
    [InlineData(12, 12, false, false)]
    [InlineData(11, 12, true, false)]
    public void Higher_quotes_require_a_fresh_survey_only_before_changing_the_winner(
        int firstPrice, int laterPrice, bool pair, bool change)
    {
        var worker = RodTrip();
        var other = Hole with { Spot = 51 };
        worker.Routes[Shad.Id] = new(10, Rod: new(other));
        var run = InSections(worker, new SaleVisit(), pair ? new[] { Shad, Perch, Carp } : [Shad, Perch]);
        SurveyRod(run, worker, pair ? Carp : Perch);
        SetRodPrices(worker, firstPrice, laterPrice, laterPrice);
        run.Tick(Now, 134);
        if (change) Assert.Empty(worker.Starts);
        else Assert.Equal(Shad.Id, Assert.Single(worker.Starts).Id);
        Go(run, Now);
        Assert.Equal(change ? Perch : Shad, run.Current);
        Assert.Single(worker.Starts);
        if (change && pair) Assert.Equal([Carp], worker.Companions);
        else Assert.Empty(worker.Companions);
    }

    [Theory]
    [InlineData(12, 12, false)]
    [InlineData(13, 12, true)]
    public void Higher_quotes_require_only_one_new_survey_while_moving(
        int firstPrice, int laterPrice, bool laterWins)
    {
        var worker = RodTrip();
        var other = Hole with { Spot = 51 };
        worker.Routes[Shad.Id] = new(10, Rod: new(other));
        var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp);
        SurveyRod(run, worker, Carp);
        SetRodPrices(worker, 11, 11, 11);
        run.Tick(Now, 134);
        Assert.Empty(worker.Starts);
        SurveyRod(run, worker, Carp);
        SetRodPrices(worker, firstPrice, laterPrice, laterPrice);
        run.Tick(Now, 134);
        Assert.Equal(laterWins ? Perch.Id : Shad.Id, Assert.Single(worker.Starts).Id);
        Assert.Empty(worker.Companions);
    }

    [Theory]
    [InlineData(13, true)]
    [InlineData(18, false)]
    public void When_the_original_price_rises_check_for_a_cheaper_trip_outside_the_tie(int thirdPrice, bool switchTrip)
    {
        var worker = RodTrip();
        worker.Routes[Shad.Id] = new(10, Rod: new(Hole with { Spot = 51 }));
        worker.Routes[Carp.Id] = new(12, Rod: new(Hole with { Spot = 28 }));
        var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp);
        SurveyRod(run, worker, Carp);
        SetRodPrices(worker, 14, 15, thirdPrice);
        run.Tick(Now, 134);
        if (switchTrip) Assert.Empty(worker.Starts);
        else Assert.Equal(Shad.Id, Assert.Single(worker.Starts).Id);
        Go(run, Now);
        Assert.Equal(switchTrip ? Carp.Id : Shad.Id, Assert.Single(worker.Starts).Id);
        Assert.Empty(worker.Companions);
    }

    [Theory]
    [InlineData("cheaper", true)]
    [InlineData("same lead", true)]
    [InlineData("steady lead", true)]
    [InlineData("neither available", true)]
    [InlineData("tied", false)]
    [InlineData("recorded", false)]
    [InlineData("blocked", false)]
    [InlineData("later", false)]
    [InlineData("too late", false)]
    public void The_second_change_of_prices_reconsiders_the_whole_section_for_a_solo_trip(string change, bool shadWins)
    {
        var worker = RodTrip();
        worker.Routes[Shad.Id] = new(10, Rod: new(Hole with { Spot = 51 }));
        worker.Routes[Carp.Id] = new(10, Rod: new(Hole with { Spot = 28 }));
        var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp);
        SurveyRod(run, worker, Carp);
        SetRodPrices(worker, 12, 11, 11);
        run.Tick(Now, 134);
        Assert.Empty(worker.Starts);
        SurveyRod(run, worker, Carp);
        var (shad, perch, carp) = change switch
        {
            "same lead" => (13, 14, 15),
            "steady lead" => (9, 11, 11),
            "tied" => (14, 15, 14),
            _ => (13, 15, 14),
        };
        SetRodPrices(worker, shad, perch, carp);
        if (change == "neither available")
        {
            worker.Credit[Carp.Id] = true;
            worker.Routes[Perch.Id] = new(Blocked: "Missing tackle.");
        }
        if (change == "recorded") worker.Credit[Shad.Id] = true;
        var trip = worker.Routes[Shad.Id];
        worker.Routes[Shad.Id] = change switch
        {
            "blocked" => trip with { Blocked = "Missing tackle." },
            "later" => trip with { RetryAt = Now.AddMinutes(1) },
            "too late" => trip with { ArrivesAt = Now.AddMinutes(2) },
            _ => trip,
        };
        worker.Checks.Clear();
        worker.Inspections.Clear();
        run.Tick(Now, 134, Now.AddMinutes(2));
        Assert.Equal(shadWins ? Shad.Id : Carp.Id, Assert.Single(worker.Starts).Id);
        Assert.Empty(worker.Companions);
        Assert.Equal(3, worker.Checks.Count);
        Assert.All(worker.Checks.Values, count => Assert.Equal(1, count));
        Assert.All(worker.Inspections.Values, count => Assert.Equal(1, count));
    }

    [Fact]
    public void A_pair_that_becomes_a_solo_trip_uses_each_guide_observation_once_per_choice()
    {
        var worker = RodTrip();
        var run = InSections(worker, new SaleVisit(), Shad, Perch);
        SurveyRod(run, worker, Perch);
        worker.Checks.Clear();
        worker.Inspections.Clear();
        worker.Credit[Perch.Id] = true;
        run.Tick(Now, 134);
        Assert.Equal(Shad, run.Current);
        Assert.Empty(worker.Companions);
        Assert.Equal(1, worker.Checks[Shad.Id]);
        Assert.Equal(1, worker.Inspections[Shad.Id]);
        Assert.Equal(1, worker.Checks[Perch.Id]);
        Assert.DoesNotContain(Perch.Id, worker.Inspections.Keys);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_cheaper_singleton_keeps_priority_over_a_later_pair_even_after_losing_a_companion(bool losesCompanion)
    {
        var worker = RodTrip();
        worker.Routes[Shad.Id] = new(10, Rod: new(Hole with { Spot = 51 }));
        worker.Routes[Carp.Id] = new(10, Rod: new(losesCompanion ? Hole : Hole with { Spot = 28 }));
        worker.Routes[Trout.Id] = worker.Routes[Eel.Id] = new(10, Rod: new(Hole with { Spot = 65 }));
        var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp, Trout, Eel);
        SurveyRod(run, worker, Eel);
        worker.Routes[Perch.Id] = new(9, Rod: new(Hole));
        if (losesCompanion) worker.Credit[Carp.Id] = true;
        Go(run, Now);
        Assert.Equal(Perch, run.Current);
        Assert.Empty(worker.Companions);
        Assert.Single(worker.Starts);
    }

    [Fact]
    public void An_expired_price_does_not_discard_the_earlier_group_that_can_still_fish_together()
    {
        var worker = RodTrip();
        worker.CompanionSlots = 2;
        var other = Hole with { Spot = 51 };
        worker.Routes[Trout.Id] = worker.Routes[Eel.Id] = worker.Routes[Cod.Id] = new(10, Rod: new(other));
        var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp, Trout, Eel, Cod);
        SurveyRod(run, worker, Cod);
        worker.Credit[Carp.Id] = true;
        worker.Routes[Trout.Id] = worker.Routes[Eel.Id] = worker.Routes[Cod.Id] = new(11, Rod: new(other));
        Go(run, Now);
        Assert.Equal(Shad, run.Current);
        Assert.Equal([Perch], worker.Companions);
        Assert.Single(worker.Starts);
    }

    [Fact]
    public void A_late_guide_bit_removes_the_advantage_of_a_larger_group()
    {
        var worker = RodTrip();
        worker.CompanionSlots = 2;
        var other = Hole with { Spot = 51 };
        worker.Routes[Carp.Id] = worker.Routes[Trout.Id] = worker.Routes[Eel.Id] = new(10, Rod: new(other));
        var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp, Trout, Eel);
        SurveyRod(run, worker, Eel);
        worker.Credit[Eel.Id] = true;
        Go(run, Now);
        Assert.Equal(Shad, run.Current);
        Assert.Equal([Perch], worker.Companions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_single_slot_can_take_the_next_eligible_fish_after_a_late_change(bool credited)
    {
        var worker = RodTrip();
        worker.CompanionSlots = 1;
        var run = InSections(worker, new SaleVisit(), Shad, Perch, Carp);
        SurveyRod(run, worker, Carp);
        if (credited) worker.Credit[Perch.Id] = true;
        else worker.Routes[Perch.Id] = new(10, Rod: new(Hole with { Bait = 777 }));
        Go(run, Now);
        Assert.Equal(Shad, run.Current);
        Assert.Equal([Carp], worker.Companions);
    }

    [Fact]
    public void A_shared_alternative_can_join_two_fish_with_different_first_choices()
    {
        var worker = RodTrip();
        worker.Routes[Shad.Id] = new(10, Rod: new(Hole with { Spot = 14 }, (Hole, true)));
        worker.Routes[Perch.Id] = new(10, Rod: new(Hole with { Spot = 29 }, (Hole, false)));
        var run = InSections(worker, new SaleVisit(), Shad, Perch);
        Go(run, Now);
        Assert.Equal(Shad, run.Current);
        Assert.Equal([Perch], worker.Companions);
    }

    [Fact]
    public void A_shared_alternative_never_forces_a_longer_trip_or_a_stale_spot()
    {
        foreach (var withdraw in new[] { false, true })
        {
            var worker = RodTrip();
            worker.Routes[Shad.Id] = new(10, Rod: new(Hole with { Spot = 14 }, (Hole, withdraw)));
            worker.Routes[Perch.Id] = new(10, Rod: new(Hole with { Spot = 29 }, (Hole, false)));
            var run = InSections(worker, new SaleVisit(), Shad, Perch);
            SurveyRod(run, worker, Perch);
            if (withdraw) worker.Routes[Shad.Id] = new(10, Rod: new(Hole with { Spot = 14 }));
            Go(run, Now);
            Assert.Equal(Shad, run.Current);
            Assert.Empty(worker.Companions);
        }
    }

    [Fact]
    public void Companions_caught_first_keep_the_lead_on_the_rod_and_credit_each_bit_once()
    {
        var worker = RodTrip();
        var seller = new SaleVisit();
        var run = InSections(worker, seller, Carp, Shad, Perch);
        Go(run, Now);
        Assert.Equal(Shad, run.Current);
        Assert.Equal([Perch, Carp], worker.Companions);
        worker.Catches.Add(Perch.ItemId);
        Go(run, Now.AddSeconds(1));
        Assert.Empty(run.TakeRecorded());
        worker.Credit[Perch.Id] = true;
        Go(run, Now.AddSeconds(3));
        Assert.Equal([Perch], run.TakeRecorded());
        Assert.False(worker.Stopping);
        Assert.Equal(Shad, run.Current);
        worker.Catches.Add(Carp.ItemId);
        worker.Credit[Carp.Id] = worker.Credit[Shad.Id] = true;
        worker.Finished = true;
        Go(run, Now.AddSeconds(5));
        Assert.Equal([Shad, Carp], run.TakeRecorded().OrderBy(e => e.Id));
        Assert.Equal(3, run.Added);
        Assert.Equal(1, seller.Visits);
        Assert.Single(worker.Starts);
        EndVisit(seller);
        Go(run, Now.AddSeconds(8));
        Assert.Empty(run.TakeRecorded());
        Assert.False(run.Active);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_pending_companion_is_not_recast_when_the_lead_is_done(bool confirmed)
    {
        var worker = RodTrip();
        var run = InSections(worker, new SaleVisit { Available = false }, Shad, Perch);
        Go(run, Now);
        worker.Catches.Add(Perch.ItemId);
        Complete(worker);
        Go(run, Now.AddSeconds(2));
        Assert.Single(worker.Starts);
        Assert.True(run.Active);
        worker.Credit[Perch.Id] = confirmed;
        Go(run, Now.AddSeconds(4));
        if (!confirmed) Go(run, Now.AddSeconds(11));
        Assert.Single(worker.Starts);
        Assert.Equal(confirmed ? 2 : 1, run.Added);
        Assert.Equal(!confirmed, run.Paused);
        if (!confirmed) Assert.Contains(Perch.Name, run.Status);
    }

    [Theory]
    [InlineData("bait")]
    [InlineData("spot")]
    [InlineData("snag")]
    [InlineData("rest")]
    [InlineData("late")]
    [InlineData("section")]
    [InlineData("blocked")]
    [InlineData("unknown")]
    [InlineData("recorded")]
    [InlineData("manual")]
    [InlineData("same item")]
    public void Only_eligible_unrecorded_fish_join_the_rod(string kind)
    {
        var worker = RodTrip();
        var other = kind switch
        {
            "section" => Perch with { Level = 21 },
            "same item" => Perch with { ItemId = Shad.ItemId },
            _ => Perch,
        };
        worker.Routes[Perch.Id] = kind switch
        {
            "bait" => new(10, Rod: new(Hole with { Bait = 42 })),
            "spot" => new(10, Rod: new(Hole with { Spot = 36 })),
            "snag" => new(10, Rod: new(Hole with { Snag = true })),
            "rest" => new(10, RetryAt: Now.AddMinutes(1), Rod: new(Hole)),
            "late" => new(10, ArrivesAt: Now.AddMinutes(3), Rod: new(Hole)),
            "blocked" => new(Blocked: "Tome", Rod: new(Hole)),
            _ => new(10, Rod: new(Hole)),
        };
        if (kind == "unknown") worker.Credit[Perch.Id] = null;
        if (kind == "recorded") worker.Credit[Perch.Id] = true;
        worker.SingleTarget = kind == "manual";
        Go(InSections(worker, new SaleVisit(), Shad, other), Now, until: Now.AddMinutes(2));
        Assert.Empty(worker.Companions);
        Assert.Equal(Shad.Id, Assert.Single(worker.Starts).Id);
    }

    [Fact]
    public void A_due_fishing_window_still_leads_an_ordinary_group()
    {
        var worker = RodTrip();
        worker.Routes[Carp.Id] = new(29, Now.AddSeconds(20), DepartsAt: Now);
        var run = InSections(worker, new SaleVisit(), Perch, Carp, Shad);
        Go(run, Now);
        Assert.Equal(Carp, run.Current);
        Assert.Empty(worker.Companions);
    }

    [Fact]
    public void A_companion_landed_during_wind_down_keeps_its_pending_guide_confirmation_across_pause()
    {
        var worker = RodTrip();
        var run = InSections(worker, new SaleVisit { Available = false }, Shad, Perch);
        Go(run, Now);
        run.Pause(Now.AddSeconds(1));
        Go(run, Now.AddSeconds(1));
        Assert.True(worker.Stopping);
        Assert.False(run.Paused);
        worker.Catches.Add(Perch.ItemId);
        worker.Finished = true;
        Go(run, Now.AddSeconds(2));
        Assert.True(run.Paused);
        Assert.Empty(run.TakeRecorded());
        run.Resume(Now.AddSeconds(3));
        Go(run, Now.AddSeconds(3));
        Assert.Single(worker.Starts);
        worker.Credit[Perch.Id] = true;
        Go(run, Now.AddSeconds(4));
        Assert.Equal([Perch], run.TakeRecorded());
        Assert.Equal(Shad, run.Current);
        Assert.Equal(1, run.Added);
    }

    [Fact]
    public void A_pause_keeps_a_pending_bit_and_does_not_count_an_unobserved_catch()
    {
        var worker = RodTrip();
        var run = InSections(worker, new SaleVisit { Available = false }, Shad, Perch, Carp);
        Go(run, Now);
        worker.Catches.Add(Carp.ItemId);
        worker.Credit[Perch.Id] = true; // no landed event from our rod
        run.Pause(Now.AddSeconds(1));
        worker.Finished = true;
        Go(run, Now.AddSeconds(2));
        Assert.True(run.Paused);
        Assert.Empty(run.TakeRecorded());
        worker.Credit[Carp.Id] = true;
        run.Resume(Now.AddSeconds(4));
        Go(run, Now.AddSeconds(4));
        Assert.Equal([Carp], run.TakeRecorded());
        Assert.Equal(Shad, run.Current);
    }
}
