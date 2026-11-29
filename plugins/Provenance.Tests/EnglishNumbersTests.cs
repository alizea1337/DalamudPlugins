using System;
using System.Globalization;
using Provenance.Core.Catalog;
using Provenance.Core.Cosmic;
using Provenance.Core.Crafting;
using Provenance.Core.Gathering;
using Provenance.Core.Planning;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The sentences are English, so their numbers are written the English way ("12,000") whatever language Windows is set
/// to. Each check runs as on a German Windows, which writes "12.000".
/// </summary>
public class EnglishNumbersTests
{
    private static void OnGermanWindows(Action check)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try { check(); }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void The_vendor_cap()
        => OnGermanWindows(() => Assert.Equal("Vendor price 12,000 gil is above your cap of 10,000 (Settings, General)", Reasons.VendorCap(12000, 10000)));

    [Fact]
    public void What_a_shop_asks_for()
        => OnGermanWindows(() =>
        {
            Assert.Equal("sold for 12,000 company seals at your Grand Company, and Provenance doesn't spend seals",
                Reasons.Describe(new OtherSource(OtherWay.CompanySeals, Cost: 12000)));
            Assert.Equal("sold for 1,500 Cosmocredits, and Provenance doesn't spend Cosmocredits",
                Reasons.Describe(new OtherSource(OtherWay.Shop, "Cosmocredits", "Cosmocredits", 1500)));
        });

    [Fact]
    public void The_quality_a_craft_reacted_its_way_to()
        => OnGermanWindows(() =>
        {
            Assert.Equal("Reacted to 3 Good steps: quality 16,820 instead of the planned 14,286.", ConditionReaction.Summary(3, 0, 16820, 14286));
            Assert.Equal("Reacted to 1 Good step: quality 16,820.", ConditionReaction.Summary(1, 0, 16820, -1));
        });

    [Fact]
    public void The_score_a_gatherer_mission_is_expected_to_reach()
        => OnGermanWindows(() =>
        {
            var mission = CosmicGatherTests.Gatherer(1, GatherGoal.Chains);
            var judged = CosmicPicker.JudgeGatherer(mission, null, new ScoreEstimate(2000, 20, 600, ScoreNodePlan.Nothing));
            Assert.Equal("expected score about 2,000, gold at 1,050", judged.Reason);
        });
}
