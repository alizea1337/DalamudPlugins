using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The spectral-current target and its backups (finding F2), on the shipped tables. Expected picks are the Teamcraft "Ocean
/// Fishing Scoring" guide's (2026-04-25).
/// </summary>
public class OceanScoreTargetsTests
{
    [Theory]
    // Bartholomew the Chopper scores more but can't be told apart from other "!" bites: the guide's Mopbeard.
    [InlineData("Northern", VoyageTime.Night, 29773u, OceanScoreMode.Combo)]
    [InlineData("Galadion", VoyageTime.Day, 29756u, OceanScoreMode.Combo)]
    [InlineData("Rhotano", VoyageTime.Night, 29762u, OceanScoreMode.Combo)]
    [InlineData("Bloodbrine", VoyageTime.Day, 32090u, OceanScoreMode.Combo)]
    // The guide prefers the commoner Skaldminni to Quartz Hammerhead at night.
    [InlineData("Bloodbrine", VoyageTime.Night, 32087u, OceanScoreMode.Combo)]
    // Ruby: Prize Catch, let other bites go, Triple Hook the target.
    [InlineData("Sirensong", VoyageTime.Day, 40532u, OceanScoreMode.Prize)]
    [InlineData("Kugane", VoyageTime.Night, 40554u, OceanScoreMode.Prize)]
    [InlineData("Ruby Sea", VoyageTime.Day, 40579u, OceanScoreMode.Prize)]
    public void The_current_target_is_the_guides(string stop, VoyageTime time, uint target, OceanScoreMode mode)
    {
        var preset = ShippedOcean.Current(stop, time);
        Assert.Equal(target, preset?.Target?.ItemId);
        Assert.Equal(mode, preset?.Score?.Mode);
        Assert.Equal(target, preset?.Score?.Targets[0].ItemId);
        Assert.Equal(preset?.Target?.Angling?.Bait, preset?.Score?.Bait);
    }

    [Theory]
    [InlineData(VoyageTime.Day)]
    [InlineData(VoyageTime.Sunset)]
    [InlineData(VoyageTime.Night)]
    public void One_river_targets_both_fish_the_guide_triple_hooks_rather_than_the_rare_krill_fish(VoyageTime time)
    {
        var score = ShippedOcean.Current("One River", time)?.Score;
        Assert.NotNull(score);
        // "When you get a Gensui Shrimp or Crowshadow Mussel bite, use Triple Hook."
        Assert.Equal(new[] { 40591u, 40594u }, score!.Targets.Take(2).Select(t => t.ItemId).OrderBy(id => id));
        Assert.All(score.Targets.Take(2), t => Assert.True(t.Prize));
    }

    [Fact]
    public void A_current_with_nothing_to_tell_apart_catches_everything_else_its_regions_method()
    {
        var plans = OceanFactsTests.Shipped().Values.Select(f => f.Stop).Distinct()
            .SelectMany(stop => new[] { VoyageTime.Day, VoyageTime.Sunset, VoyageTime.Night }.Select(time => ShippedOcean.Current(stop, time)?.Score))
            .OfType<OceanScorePlan>().ToList();
        Assert.NotEmpty(plans);
        Assert.All(plans, p => Assert.Equal(p.Targets.Count == 0, p.Mode == OceanScoreMode.CatchAll));
        Assert.All(plans, p => Assert.NotEqual(OceanScoreMode.Mission, p.Mode));
    }

    [Fact]
    public void Backups_bite_on_the_targets_bait_and_can_be_told_apart()
    {
        var score = ShippedOcean.Current("Galadion", VoyageTime.Day)!.Score!;
        Assert.InRange(score.Targets.Count, 2, 3);
        Assert.All(score.Targets, t => Assert.True(t.Share > 0));
        Assert.All(score.Targets.Skip(1), t => Assert.True(score.Pool.Single(f => f.ItemId == t.ItemId).Bites.ContainsKey(score.Bait)));
        // Targets are ranked by points x Triple Hook yield x the share of their window no other fish shares.
        Assert.True(score.Targets.Zip(score.Targets.Skip(1)).All(p => p.First.Value >= p.Second.Value));
    }

    [Fact]
    public void A_fish_at_the_hole_missing_from_the_table_brings_back_the_old_rule()
    {
        var catalog = ShippedOcean.Catalog("Northern", VoyageTime.Night);
        var spot = catalog.Route(1)!.Stops[0].SpectralSpotId;
        var unlisted = MissionCatch.AnyFishInfo(29715) with { ItemId = 99999, Spots = [spot], Ocean = true, Tug = Tug.Weak, Voyage = new(10, VoyageTime.Always, 1) };
        var partial = new OceanCatalog(catalog.Routes, [.. catalog.Fish, new OceanFish(99999, 99999, "New", 4, [spot], unlisted, [])], [], []);
        Assert.Null(OceanTargets.ForStop(partial, 1, 0, true, false, _ => true, hasBait: _ => true)?.Score);
    }

    [Fact]
    public void Without_community_data_the_old_points_per_hook_choice_stands()
    {
        var spot = new OceanStop(1, 237, 238, "Galadion Bay", VoyageTime.Day);
        var fish = MissionCatch.AnyFishInfo(29714) with { ItemId = 29756, Spots = [238], Ocean = true, Tug = Tug.Strong, Voyage = new(444, VoyageTime.Always, 2) };
        var catalog = new OceanCatalog([new OceanRoute(5, 733, 0, "Route", [spot])], [new OceanFish(1, 29756, "F", 2, [238], fish, [])], [], []);
        var preset = OceanTargets.ForStop(catalog, 5, 0, true, false, _ => false);
        Assert.Null(preset?.Score);
        Assert.Equal(Tug.Strong, preset?.ScoreTug);
    }
}

/// <summary>A one-stop catalog of a stop's fish from the shipped fish.json and oceanfish.json.</summary>
internal static class ShippedOcean
{
    public static OceanPreset? Current(string stop, VoyageTime time, IReadOnlyCollection<uint>? missions = null)
        => OceanTargets.ForStop(Catalog(stop, time), 1, 0, spectral: true, collection: false, _ => true, hasBait: _ => true, activeMissions: missions);

    public static OceanCatalog Catalog(string stop, VoyageTime time, IReadOnlyList<OceanMission>? missions = null)
    {
        var facts = OceanFactsTests.Shipped().Values.Where(f => f.Stop == stop).ToList();
        uint Hole(bool spectral) => facts.Where(f => f.Spectral == spectral).SelectMany(f => ShippedFish.Get(f.ItemId).Spots)
            .GroupBy(s => s).OrderByDescending(g => g.Count()).First().Key;
        var normal = Hole(false);
        var current = Hole(true);
        var fish = facts.Select(f =>
        {
            var info = ShippedFish.Get(f.ItemId) with { Voyage = new VoyageCatch(f.Points, f.Spectral ? f.Times : VoyageTime.Always, f.DoubleHook.Low) };
            var spot = f.Spectral ? current : normal;
            return new OceanFish(f.ItemId, f.ItemId, $"Fish {f.ItemId}", 4, [spot], info, []) { Facts = f };
        }).ToList();
        var route = new OceanRoute(1, 1, 0, stop, [new OceanStop(1, normal, current, stop, time)]);
        return new OceanCatalog([route], fish, missions ?? [], []);
    }
}
