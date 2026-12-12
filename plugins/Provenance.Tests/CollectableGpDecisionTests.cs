using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public class CollectableGpDecisionTests
{
    [Fact]
    public void Setting_off_keeps_waiting_for_the_full_rotation()
        => Assert.Equal(new CollectableGpChoice(true, 600, 0, false), CollectableGpDecision.Decide(false, 220, 700, false, 220));

    [Fact]
    public void Setting_on_goes_now_with_the_gp_it_has()
        => Assert.Equal(new CollectableGpChoice(false, 0, 220, true), CollectableGpDecision.Decide(true, 220, 700, false, 220));

    [Fact]
    public void Enough_gp_goes_now_either_way()
    {
        Assert.Equal(new CollectableGpChoice(false, 0, 650, false), CollectableGpDecision.Decide(false, 650, 700, false, 650));
        Assert.Equal(new CollectableGpChoice(false, 0, 650, false), CollectableGpDecision.Decide(true, 650, 700, false, 650));
    }

    [Fact]
    public void A_kept_reserve_caps_the_budget_and_never_waits()
    {
        Assert.Equal(new CollectableGpChoice(false, 0, 100, false), CollectableGpDecision.Decide(false, 300, 700, true, 100));
        Assert.Equal(new CollectableGpChoice(false, 0, 100, false), CollectableGpDecision.Decide(true, 300, 700, true, 100));
    }

    [Fact]
    public void Zero_gp_with_the_setting_on_goes_now_with_nothing()
        => Assert.Equal(new CollectableGpChoice(false, 0, 0, true), CollectableGpDecision.Decide(true, 0, 700, false, 0));

    [Fact]
    public void A_job_below_the_full_rotation_has_nothing_to_wait_for()
        => Assert.Equal(new CollectableGpChoice(false, 0, 400, false), CollectableGpDecision.Decide(false, 400, 500, false, 400));
}
