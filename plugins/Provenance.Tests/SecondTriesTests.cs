using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>The same trip once more to an NPC the way to was refused for a passing reason.</summary>
public sealed class SecondTriesTests
{
    [Fact]
    public void A_passing_refusal_gets_the_same_trip_once_more_per_npc()
    {
        var again = new SecondTries();
        Assert.True(again.Take(10, passing: true));
        // Refused again: whatever it calls itself, it didn't pass.
        Assert.False(again.Take(10, passing: true));
        Assert.True(again.Take(20, passing: true));
    }

    [Fact]
    public void A_way_that_is_not_there_gets_none_and_uses_none_up()
    {
        var again = new SecondTries();
        Assert.False(again.Take(10, passing: false));
        Assert.True(again.Take(10, passing: true));
    }

    [Fact]
    public void A_new_visit_starts_afresh()
    {
        var again = new SecondTries();
        again.Take(10, passing: true);
        again.Reset();
        Assert.True(again.Take(10, passing: true));
    }
}
