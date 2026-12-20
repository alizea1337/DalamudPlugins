using System.Linq;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>Which fish a bite is, from its tug and the community's per-bait bite windows (finding F1).</summary>
public class OceanBitesTests
{
    private const uint Krill = 29715, Ragworm = 29714;
    private const uint MermansMane = 29766, GhostShark = 29750, Fishmonger = 29754, Heavenskey = 29749;

    private static System.Collections.Generic.IReadOnlyList<OceanFishFacts> GaladionCurrent(uint bait, VoyageTime time = VoyageTime.Night)
        => OceanBites.Pool(OceanFactsTests.Shipped().Values.Where(f => f.Stop == "Galadion" && f.Spectral), time, bait);

    [Theory]
    // Merman's Mane bites 2-3 s on Krill, Ghost Shark 3-4 s, Fishmonger 4.5-8 s (all "!!").
    [InlineData(2.5, MermansMane, OceanBiteRefusal.None)]
    [InlineData(2.9, 0u, OceanBiteRefusal.SeveralFit)]
    [InlineData(3.5, GhostShark, OceanBiteRefusal.None)]
    [InlineData(6.0, Fishmonger, OceanBiteRefusal.None)]
    [InlineData(20.0, 0u, OceanBiteRefusal.NoFishFits)]
    public void A_bite_is_the_one_fish_whose_window_on_the_bait_in_use_holds_it(double seconds, uint fish, OceanBiteRefusal refusal)
    {
        var read = OceanBites.Identify(GaladionCurrent(Krill), Krill, Tug.Strong, seconds, intuition: false);
        Assert.Equal(fish, read.Fish);
        Assert.Equal(refusal, read.Refusal);
    }

    [Fact]
    public void The_tug_must_match_and_the_window_is_the_bait_in_uses()
    {
        var pool = GaladionCurrent(Krill);
        // Heavenskey ("!") also bites 2-3 s on Krill: a weak bite then is never Merman's Mane.
        Assert.Equal(Heavenskey, OceanBites.Identify(pool, Krill, Tug.Weak, 2.5, false).Fish);
        // A fish without a window on this bait isn't in the pool for it.
        Assert.All(GaladionCurrent(Ragworm), f => Assert.True(f.Bites.ContainsKey(Ragworm)));
        Assert.DoesNotContain(pool, f => !f.Bites.ContainsKey(Krill));
    }

    [Fact]
    public void Intuition_and_fabled_fish_only_count_under_Fishers_Intuition()
    {
        var all = OceanFactsTests.Shipped().Values.Where(f => f.Stop == "Galadion").ToList();
        // Drunkfish (normal water, needs Fisher's Intuition) bites 15-28 s on Krill with "!!!".
        var pool = OceanBites.Pool(all.Where(f => !f.Spectral), VoyageTime.Night, Krill);
        Assert.Contains(29744u, OceanBites.Identify(pool, Krill, Tug.Legendary, 20, intuition: true).Candidates);
        Assert.DoesNotContain(29744u, OceanBites.Identify(pool, Krill, Tug.Legendary, 20, intuition: false).Candidates);
    }

    [Fact]
    public void The_identifiable_share_is_the_part_of_a_window_no_other_same_tug_fish_shares()
    {
        var pool = GaladionCurrent(Krill);
        var mane = pool.Single(f => f.ItemId == MermansMane);
        // 2-3 s, of which 2.7-3 s is shared with Ghost Shark's widened 2.7-4.3 s (1.7-2 s is the target's own slack).
        Assert.Equal(0.7, OceanBites.IdentifiableShare(pool, mane, Krill), 2);
        Assert.Equal(1.0, OceanBites.IdentifiableShare(pool, pool.Single(f => f.ItemId == Fishmonger), Krill), 2);
    }
}
