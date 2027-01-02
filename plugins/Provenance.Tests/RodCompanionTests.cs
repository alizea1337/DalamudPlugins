using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using Xunit;
using static Provenance.Tests.FishCases;

namespace Provenance.Tests;

public class RodCompanionTests
{
    private static readonly FishInfo Late = Fish(501, Tug.Strong, HookSet.Powerful, (16, 22));
    private static readonly FishInfo Other = Fish(502, Tug.Strong, HookSet.Powerful, (4, 7));
    private static readonly RodMatch Match = new(1, Lugworm, false);
    private static CatchRequest Request(params FishInfo[] residents)
        => new(Straight, Lugworm, residents, id => residents.FirstOrDefault(f => f.ItemId == id), AllLearned, 900, [], false, false);

    [Theory]
    [InlineData(9, false, 0, true, true)]
    [InlineData(10, false, 0, true, true)]
    [InlineData(11, false, 0, true, false)]
    [InlineData(10, false, 75, true, false)]
    [InlineData(10, true, 0, false, false)]
    public void Alternative_stands_must_be_open_and_no_costlier_to_lead(int seconds, bool resting, int cost, bool offered, bool allowed)
    {
        var fish = Straight with { Spots = [1, 2] };
        var hole = Match with { Spot = 2 };
        var best = new SpotCandidate(fish.ItemId, 1, false, TimeSpan.Zero, TimeSpan.MaxValue, true, 0,
            TravelTime: TimeSpan.FromSeconds(10));
        var other = best with { SpotId = 2, TravelTime = TimeSpan.FromSeconds(seconds), Resting = resting, Here = cost == 0, TeleportCost = cost };
        var options = RodOptions.For(fish, best, [best, other])!;
        Assert.True(options.CanLead(Match));
        Assert.Equal(offered, options.Offers(hole));
        Assert.Equal(allowed, options.CanLead(hole));
        Assert.False(options.Offers(hole with { Bait = Shrimp }));
        var visit = new RodCompanions(hole, [Late.ItemId]);
        Assert.Equal(allowed ? other : best, visit.Prefer(fish, best, [best, other]));
        Assert.Equal(best, visit.Prefer(fish, best, [best, other with { Resting = true }]));
        Assert.Equal(best, visit.Prefer(fish, best, [best, other with { Wait = null }]));
        Assert.Equal(best, visit.Prefer(fish, best, [best, other with { Wait = TimeSpan.FromMinutes(1) }]));
        Assert.Equal(best, visit.Prefer(fish, best, [best, other with { Restricted = true }]));
        Assert.Equal(best, visit.Prefer(fish, best, [best, other with { ItemId = 404 }]));
        Assert.Equal(best, visit.Prefer(fish with { Bait = Shrimp }, best, [best, other]));
        var veto = new RodCompanions(hole, [Late.ItemId]) { MayHook = _ => false };
        Assert.Equal(best, veto.Prefer(fish, best, [best, other]));
    }

    [Fact]
    public void A_regional_fare_is_not_a_quote_for_another_fishing_hole()
    {
        var fish = Straight with { Spots = [59, 60] };
        var primary = SpotChoice.ForOneCatch(new(fish.ItemId, 59, false, TimeSpan.Zero, TimeSpan.MaxValue, false, 0), fish, null);
        var other = primary with { SpotId = 60 };
        var match = Match with { Spot = 60 };
        var choices = RodOptions.For(fish, primary, [primary, other])!;
        Assert.True(choices.Offers(match));
        Assert.False(choices.CanLead(match));
        var visit = new RodCompanions(match, [Late.ItemId]);
        Assert.Equal(primary, visit.Prefer(fish, primary, [primary, other]));
        Assert.Equal(other, visit.Prefer(fish, other, [primary, other]));
    }

    [Fact]
    public void A_retry_reconsiders_the_actual_stand_and_the_last_spare_slot()
    {
        var fish = Straight with { Spots = [1, 2] };
        var space = true;
        var visit = new RodCompanions(Match with { Spot = 2 }, [Late.ItemId]) { MayHook = _ => space };
        SpotCandidate At(uint spot, int distance) => SpotChoice.ForOneCatch(
            new(fish.ItemId, spot, false, TimeSpan.Zero, TimeSpan.MaxValue, true, 0), fish, distance);
        var primary = At(1, 40);
        var close = At(2, 30);
        Assert.Equal(close, visit.Prefer(fish, primary, [primary, close]));
        var moved = At(1, 10);
        Assert.Equal(moved, visit.Prefer(fish, moved, [moved, close]));
        Assert.Equal(primary, visit.Prefer(fish, primary, [primary, At(2, 80)]));
        Assert.Equal(primary, visit.Prefer(fish, primary, [primary]));
        space = false;
        Assert.Equal(primary, visit.Prefer(fish, primary, [primary, close]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_second_tug_counts_until_that_species_lands_and_the_lead_remains_wanted(bool intuition)
    {
        var visit = new RodCompanions(Match, [Late.ItemId]);
        var strategy = visit.At(Straight, 1, Lugworm);
        Assert.NotNull(strategy);
        var plan = strategy.Plan(Request(Straight, Late, Other, Goby));
        var tackle = CastContext.Tackle(intuition);
        var bite = Biting(Tug.Strong, 17, tackle);
        Assert.Equal(RodMove.Idle(), strategy.Next(plan, LineOut(15, tackle)));
        Assert.Equal(RodMoveKind.Rest, strategy.Next(plan, Biting(Tug.Strong, 6, tackle)).Kind);
        Assert.Equal(new RodMove(RodMoveKind.Hook, FishingIds.Hook, Late.ItemId), strategy.Next(plan, bite));
        Assert.Equal(RodMoveKind.Rest, strategy.Next(plan, Biting(Tug.Legendary, 17, tackle)).Kind);
        visit.Landed(Other.ItemId, owned: true);
        Assert.False(visit.Caught(Other.ItemId));
        visit.Landed(Late.ItemId, owned: true);
        Assert.True(visit.Caught(Late.ItemId));
        Assert.Equal(RodMoveKind.Rest, strategy.Next(plan, bite).Kind);
        Assert.Equal(RodMoveKind.Rest, strategy.Next(plan, LineOut(15, tackle)).Kind);
        Assert.Equal(new RodMove(RodMoveKind.Hook, FishingIds.Hook, Straight.ItemId), strategy.Next(plan, Biting(Tug.Weak, 8, tackle)));
        Assert.Null(visit.At(Straight, 1, Lugworm));
    }

    [Fact]
    public void A_late_catch_is_only_accepted_for_the_runs_own_rod()
    {
        var visit = new RodCompanions(Match, [Late.ItemId]);
        var plan = visit.At(Straight, 1, Lugworm)!.Plan(Request(Straight, Late));
        visit.Landed(Late.ItemId, owned: false);
        Assert.False(visit.Caught(Late.ItemId));
        Assert.True(visit.CanHook(plan, Late.ItemId));
        visit.Landed(Late.ItemId, owned: true);
        Assert.True(visit.Caught(Late.ItemId));
        Assert.False(visit.CanHook(plan, Late.ItemId));
    }

    [Fact]
    public void A_full_bag_or_a_changed_record_at_the_spot_cannot_spend_the_leads_last_slot()
    {
        var space = false;
        var visit = new RodCompanions(Match, [Late.ItemId]) { MayHook = id => space && id == Late.ItemId };
        var strategy = visit.At(Straight, 1, Lugworm)!;
        var request = Request(Straight, Late);
        var tackle = CastContext.Tackle(false);
        // A bait purchase used the spare slot on the way here.
        Assert.Single(strategy.Plan(request).RulesFor(tackle));
        space = true;
        var plan = strategy.Plan(request);
        Assert.Equal(2, plan.RulesFor(tackle).Count);
        // A bycatch used that slot after the cast. Only the original target may still be hooked.
        space = false;
        Assert.Equal(RodMoveKind.Rest, strategy.Next(plan, Biting(Tug.Strong, 17, tackle)).Kind);
        Assert.Equal(Straight.ItemId, strategy.Next(plan, Biting(Tug.Weak, 8, tackle)).Fish);
        Assert.Equal(RodMoveKind.Rest, strategy.Next(plan, LineOut(15, tackle)).Kind);
        Assert.False(visit.Caught(Late.ItemId));
    }

    [Fact]
    public void Delayed_hook_and_retries_recheck_the_slot_and_never_let_an_optional_fish_displace_the_lead()
    {
        var space = true;
        var visit = new RodCompanions(Match, [Late.ItemId]) { MayHook = _ => space };
        var strategy = visit.At(Straight, 1, Lugworm)!;
        var plan = strategy.Plan(Request(Straight, Late));
        var bite = Biting(Tug.Strong, 17, CastContext.Tackle(false));
        var move = strategy.Next(plan, bite);
        Assert.Equal(RodMoveKind.Hook, move.Kind);
        Assert.Equal(Late.ItemId, move.Fish);
        Assert.True(strategy.CanHook(plan, move.Fish));
        space = false;
        Assert.False(strategy.CanHook(plan, move.Fish));
        Assert.True(strategy.CanHook(plan, Straight.ItemId));
        space = true;
        Assert.False(strategy.CanHook(plan, move.Fish));
        Assert.Equal(RodMoveKind.Rest, strategy.Next(plan, bite).Kind);
    }

    [Fact]
    public void The_lead_wins_a_shared_tug_and_another_direct_bite_extends_the_cast()
    {
        var visit = new RodCompanions(Match, [Goby.ItemId, Straight.ItemId, 900, Goby.ItemId]);
        var strategy = visit.At(Straight, 1, Lugworm)!;
        var plan = strategy.Plan(Request(Straight, Goby));
        var tackle = CastContext.Tackle(false);
        Assert.Equal([Straight.ItemId, Goby.ItemId], plan.RulesFor(tackle).Select(r => r.FishId));
        Assert.Equal(Straight.ItemId, strategy.Next(plan, Biting(Tug.Weak, 8, tackle)).Fish);
        Assert.Equal(Goby.ItemId, strategy.Next(plan, Biting(Tug.Weak, 17, tackle)).Fish);
        visit.Landed(900, owned: true);
        Assert.False(visit.Caught(900));
    }

    [Fact]
    public void A_changed_hole_or_tackle_cannot_reuse_old_hook_rules()
    {
        var visit = new RodCompanions(Match, [Late.ItemId]);
        Assert.Null(visit.At(Straight, 2, Lugworm));
        Assert.Null(visit.At(Straight, 1, Shrimp));
        Assert.Null(visit.At(Straight with { Snag = true }, 1, Lugworm));
        var strategy = visit.At(Straight, 1, Lugworm)!;
        var plan = strategy.Plan(Request(Straight, Late with { Bait = Shrimp }));
        Assert.Single(plan.RulesFor(CastContext.Tackle(false)));
        visit.Landed(Late.ItemId, owned: true);
        Assert.False(visit.Caught(Late.ItemId));
    }

    [Fact]
    public void Special_fish_and_unknown_tackle_never_join_an_ordinary_cast()
    {
        Assert.Equal(Match, RodMatch.For(Straight, 1));
        Assert.NotEqual(Match, RodMatch.For(Straight with { Snag = true }, 1));
        Assert.Null(RodMatch.For(Straight, 2));
        Assert.Null(RodMatch.For(null, 1));
        foreach (var special in new List<FishInfo>
        {
            OneLink, LureFish, Big, Straight with { Spear = true }, Straight with { Ocean = true },
            Straight with { Bait = 0 }, Straight with { Tug = Tug.Unknown }, Straight with { HookSet = HookSet.Unknown },
            Straight with { Big = true }, Straight with { SurfaceSlap = 22 }, Straight with { Predators = [(22, 1)] },
            Straight with { Weather = [3] }, Straight with { PreviousWeather = [4] }, Straight with { Window = new(50, 90, 0) },
        }) Assert.Null(RodMatch.For(special, 1));
    }
}
