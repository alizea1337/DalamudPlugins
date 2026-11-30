using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public class CosmicSideActivityTests
{
    [Theory]
    [InlineData(true, 0, 0, 0, ArtifactWork.Retrieve)]
    [InlineData(false, 2, 1, 200, ArtifactWork.Appraise)]
    [InlineData(false, 0, 1, 0, ArtifactWork.Deploy)]
    [InlineData(false, 0, 0, 199, ArtifactWork.None)]
    [InlineData(false, 0, 0, 200, ArtifactWork.Buy)]
    public void Artifact_actions_follow_the_current_planets_inventory_and_mark(bool marked, int records, int modules, int bits, ArtifactWork expected)
        => Assert.Equal(expected, CosmicSideRules.Artifact(marked, records, modules, bits, 200));

    private static readonly MechEvent Event = new(7, 100, 160, 120, 450, true, true, false, false, false, false);
    [Fact]
    public void Only_the_pilot_option_can_spend_or_submit_a_licence()
    {
        Assert.Equal(MechWork.Ground, CosmicSideRules.Mech(Event, 130, false, false));
        Assert.Equal(MechWork.Apply, CosmicSideRules.Mech(Event, 130, true, false));
        Assert.Equal(MechWork.WaitSelection, CosmicSideRules.Mech(Event with { Submitted = true }, 150, true, false));
        Assert.Equal(MechWork.WaitSelection, CosmicSideRules.Mech(Event with { Submitted = true }, 165, true, false));
        Assert.Equal(MechWork.Ground, CosmicSideRules.Mech(Event with { Submitted = true }, 165, true, true));
        Assert.Equal(MechWork.Board, CosmicSideRules.Mech(Event with { Accepted = true }, 165, true, false));
        Assert.Equal(MechWork.Pilot, CosmicSideRules.Mech(Event with { Accepted = true, Joined = true }, 180, true, false));
        Assert.Equal(MechWork.None, CosmicSideRules.Mech(Event with { Accepted = true, Joined = true }, 180, false, false));
    }

    [Fact]
    public void Expired_flags_or_an_unrelated_announcement_cannot_join_a_mech_op()
    {
        Assert.Equal(MechWork.None, CosmicSideRules.Mech(Event with { Id = 0 }, 130, true, false));
        Assert.Equal(MechWork.None, CosmicSideRules.Mech(Event, 450, true, false));
        Assert.Equal(MechWork.None, CosmicSideRules.Mech(Event, 90, true, false));
        Assert.Equal(MechWork.Ground, CosmicSideRules.Mech(Event, 161, true, false));
        Assert.Equal(MechWork.Support, CosmicSideRules.Mech(Event with { Joined = true }, 175, false, false));
    }

    [Fact]
    public void A_module_purchase_requires_both_the_new_module_and_its_dronebit_price()
    {
        Assert.True(CosmicSideRules.Bought(700, 500, 3, 4, 200));
        Assert.False(CosmicSideRules.Bought(700, 700, 3, 4, 200));
        Assert.False(CosmicSideRules.Bought(700, 500, 3, 5, 200));
    }

    [Fact]
    public void Shopping_protects_existing_modules_and_dronebits_except_for_a_confirmed_extra_module()
    {
        Assert.Equal(ArtifactWork.None, CosmicSideRules.Artifact(false, 0, 3, 399, 200, true, 200));
        Assert.Equal(ArtifactWork.Buy, CosmicSideRules.Artifact(false, 0, 3, 400, 200, true, 200));
        Assert.Equal(ArtifactWork.Deploy, CosmicSideRules.Artifact(false, 0, 3, 0, 200));
        Assert.Equal(ArtifactWork.Appraise, CosmicSideRules.Artifact(false, 1, 3, 0, 200, true, 200));
    }

    [Theory]
    [InlineData(true, false, 1200, 1000, false)]
    [InlineData(false, true, 1200, 1000, false)]
    [InlineData(true, true, 999, 1000, false)]
    [InlineData(true, true, 1500, 1001, false)]
    [InlineData(true, true, 1000, 1000, true)]
    public void Buying_a_licence_needs_two_permissions_and_an_affordable_quote_within_the_limit(
        bool pilot, bool buy, int balance, int price, bool allowed)
        => Assert.Equal(allowed, CosmicSideRules.CanBuyLicence(pilot, buy, balance, price));
}
