using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

/// <summary>HQ pieces this run crafted, which the equipment picker may take for the player (owner, 2026-12-20).</summary>
public class RunCraftedHqTests
{
    [Fact]
    public void Counts_the_HQ_items_the_run_made_less_those_it_used_never_below_zero()
    {
        var run = new RunCraftedHq();
        run.Crafted(2802, 1);
        run.Crafted(2802, 2);
        run.Used(2802);
        Assert.Equal(2, run.Unused(2802));
        Assert.Equal(0, run.Unused(9999));
        run.Used(2802);
        run.Used(2802);
        run.Used(2802);
        Assert.Equal(0, run.Unused(2802));
    }

    [Fact]
    public void A_new_run_starts_with_none()
    {
        var run = new RunCraftedHq();
        run.Crafted(2802, 1);
        run.Clear();
        Assert.Equal(0, run.Unused(2802));
    }
}
