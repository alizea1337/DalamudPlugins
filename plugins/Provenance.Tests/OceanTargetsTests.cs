using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

public class OceanTargetsTests
{
    private static readonly OceanStop Galadion = new(1, 237, 238, "Galadion Bay", VoyageTime.Day);
    private static readonly OceanRoute Rhotano = new(5, 733, 0, "Rhotano Sea", [Galadion]);

    [Fact]
    public void Normal_water_targets_the_spectral_trigger_and_current_targets_points_per_hook()
    {
        var trigger = Entry(29784, 237, 100, 1, Tug.Legendary);
        var other = Entry(28939, 237, 34, 3, Tug.Weak);
        var scored = Entry(29756, 238, 444, 4, Tug.Strong);
        var fewer = Entry(29782, 238, 500, 2, Tug.Legendary);
        var catalog = Catalog(trigger, other, scored, fewer);
        var normal = OceanTargets.ForStop(catalog, Rhotano.Id, 0, false, false, _ => false);
        var current = OceanTargets.ForStop(catalog, Rhotano.Id, 0, true, false, _ => false);
        Assert.Equal(trigger, normal?.Target);
        Assert.Equal(Tug.Unknown, normal?.ScoreTug);
        Assert.Equal(scored, current?.Target);
        Assert.Equal(Tug.Strong, current?.ScoreTug);
    }

    [Fact]
    public void Missing_guide_target_uses_its_own_bait_and_moves_back_to_points_once_recorded()
    {
        var target = Entry(29753, 238, 50, 2, Tug.Weak, 29715);
        var best = Entry(29756, 238, 400, 4, Tug.Strong, 29714);
        var catalog = Catalog(target, best);
        var needed = OceanTargets.ForStop(catalog, Rhotano.Id, 0, true, true, id => id != target.GuideId);
        Assert.True(needed?.Collection);
        Assert.Equal(target, needed?.Target);
        Assert.Equal(29715u, needed?.Bait);
        Assert.Equal(Tug.Unknown, needed?.ScoreTug);
        var done = OceanTargets.ForStop(catalog, Rhotano.Id, 0, true, true, _ => true);
        Assert.False(done?.Collection);
        Assert.Equal(best, done?.Target);
    }

    [Fact]
    public void A_guide_sailing_prepares_special_bait_only_for_reachable_missing_fish()
    {
        var target = Entry(29753, 238, 50, 2, Tug.Weak, 27590);
        var known = Entry(29756, 238, 100, 2, Tug.Weak, 36593);
        var catalog = Catalog(target, known);
        var tackle = OceanTargets.TackleFor(catalog, Rhotano, new HashSet<uint> { target.GuideId }, _ => true, _ => true);
        Assert.Contains(27590u, tackle);
        Assert.DoesNotContain(36593u, tackle);
    }

    [Fact]
    public void Missing_bait_keeps_the_guide_target_visible_while_fishing_with_owned_bait()
    {
        var wanted = Entry(29753, 238, 500, 4, Tug.Weak, 29715);
        var fallback = Entry(29756, 238, 100, 2, Tug.Strong, 29714);
        var plan = OceanTargets.ForStop(Catalog(wanted, fallback), Rhotano.Id, 0, true, true,
            _ => false, hasBait: bait => bait == 29714, requestedItemId: wanted.ItemId);
        Assert.Equal(wanted, plan?.Skipped);
        Assert.Equal(fallback, plan?.Target);
        Assert.False(plan?.Collection);
        Assert.Equal(29714u, plan?.Bait);
    }

    [Fact]
    public void A_crab_works_towards_both_the_species_and_weak_bite_missions()
    {
        var crab = Entry(32055, 237, 9, 3, Tug.Weak) with { BonusIds = [21] };
        var shark = Entry(29784, 237, 100, 1, Tug.Legendary);
        var species = new OceanMission(1, "Catch jellyfish or crabs", 7);
        var weak = new OceanMission(4, "Catch fish with a weak bite (!)", 34);
        var catalog = new OceanCatalog([Rhotano], [shark, crab], [species, weak], []);
        var plan = OceanTargets.ForStop(catalog, Rhotano.Id, 0, false, false, _ => false, activeMissions: [1, 4]);
        Assert.Equal(crab, plan?.Target);
        Assert.Equal(species, plan?.Mission);
        Assert.Equal(Tug.Weak, plan?.ScoreTug);
        Assert.Equal(shark, OceanTargets.ForStop(catalog, Rhotano.Id, 0, false, false, _ => false, activeMissions: [999])?.Target);
    }

    [Fact]
    public void Sailing_counts_unique_reachable_guide_rows_including_both_waters_and_required_mooches()
    {
        var junior = Entry(51687, 237, 300, 1, Tug.Weak, 0) with { SpotIds = [237, 238] };
        var links = Entry(29761, 238, 50, 2, Tug.Weak);
        links = links with { Angling = links.Angling! with { Voyage = new(50, VoyageTime.Night, 2) } };
        var mooch = Entry(29763, 238, 400, 1, Tug.Legendary);
        mooch = mooch with { Angling = mooch.Angling! with { Mooch = [links.ItemId] } };
        var unknown = Entry(90000, 237, 0, 0, Tug.Unknown) with { Angling = null };
        var catalog = Catalog(junior, links, mooch, unknown);
        var missing = catalog.Fish.Select(f => f.GuideId).ToHashSet();
        Assert.Equal(1, OceanTargets.MissingOn(catalog, Rhotano, missing));
        Assert.Equal(3, OceanTargets.MissingOn(catalog, Rhotano with { Stops = [Galadion with { TimeOfDay = VoyageTime.Night }] }, missing));
        var plan = OceanTargets.ForStop(catalog, Rhotano.Id, 0, true, true, _ => false, hasBait: bait => bait == 29716);
        Assert.Equal(junior, plan?.Target);
        Assert.Equal(29716u, plan?.Bait);
    }

    [Fact]
    public void Intuition_requires_bait_for_the_predators_and_weather_is_checked_on_the_ship()
    {
        var predator = Entry(29749, 238, 25, 2, Tug.Weak, 29714);
        var boss = Entry(29788, 238, 500, 1, Tug.Legendary, 2603);
        boss = boss with { Angling = boss.Angling! with { Predators = [(predator.ItemId, 2)] }, Stars = 5 };
        var regular = Entry(29756, 238, 200, 3, Tug.Weak, 29715);
        var weather = Entry(29751, 238, 400, 5, Tug.Strong, 29715);
        weather = weather with { Angling = weather.Angling! with { Weather = [8] } };
        var catalog = Catalog(predator, boss, regular, weather);
        var plan = OceanTargets.ForStop(catalog, Rhotano.Id, 0, true, true, _ => false, 1,
            bait => bait != 29714, requestedItemId: boss.ItemId);
        Assert.Equal(boss, plan?.Skipped);
        Assert.Equal(regular, plan?.Target);
        Assert.Equal(weather, OceanTargets.ForStop(catalog, Rhotano.Id, 0, true, false, _ => true, 8)?.Target);
    }

    // Nothing sells bait at sea, so a few pieces left from the last voyage don't make do.
    [Theory]
    [InlineData(0, 20, 40)]
    [InlineData(1, 20, 39)]
    [InlineData(19, 20, 21)]
    [InlineData(20, 20, 0)]
    [InlineData(300, 20, 0)]
    [InlineData(5, 0, 15)]
    [InlineData(0, 999, 99)]
    [InlineData(19, 999, 80)]
    public void A_voyage_bait_below_twenty_is_topped_up(int held, int spare, int buy)
        => Assert.Equal(buy, OceanTargets.BaitToBuy(held, spare));

    [Fact]
    public void A_failed_top_up_costs_the_sailing_only_when_a_bait_is_missing_altogether()
    {
        Assert.True(OceanTargets.SailsWithoutTopUp([1, 19, 40]));
        Assert.False(OceanTargets.SailsWithoutTopUp([19, 0, 40]));
    }

    private static OceanFish Entry(uint item, uint spot, int points, int yield, Tug tug, uint bait = 29714)
    {
        var fish = MissionCatch.AnyFishInfo(bait) with
        {
            ItemId = item, Spots = [spot], Ocean = true, Tug = tug, Voyage = new(points, VoyageTime.Always, yield),
        };
        return new(item - 100, item, $"Fish {item}", 2, [spot], fish, []);
    }

    private static OceanCatalog Catalog(params OceanFish[] fish) => new([Rhotano], fish, [], []);
}
