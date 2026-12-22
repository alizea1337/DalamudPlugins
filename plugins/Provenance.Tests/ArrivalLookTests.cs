using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>What a trip went to (a bell, an NPC) may come into view a moment after arriving: looked for a while, once a trip.</summary>
public class ArrivalLookTests
{
    private static readonly DateTime T0 = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void Finding_a_bell_ends_the_arrival_wait_even_if_the_player_resumes_elsewhere()
    {
        var scan = new ArrivalLook();
        scan.Begin(At(0));
        Assert.True(scan.Waiting(false, At(1)));
        Assert.False(scan.Waiting(true, At(2)));
        Assert.False(scan.Waiting(false, At(3)));
        scan.Begin(At(0));
        Assert.False(scan.Waiting(false, At(6)));
    }

    [Fact]
    public void An_npc_that_is_not_there_yet_is_waited_for_five_seconds_from_the_arrival_and_no_longer()
    {
        var look = new ArrivalLook();
        look.Begin(At(0));
        Assert.True(look.Waiting(false, At(0)));
        Assert.True(look.Waiting(false, At(4.9)));
        Assert.False(look.Waiting(false, At(5)));
        Assert.False(look.Waiting(false, At(5.3)));
    }

    [Fact]
    public void Without_an_arrival_nothing_is_waited_for()
    {
        var look = new ArrivalLook();
        Assert.False(look.Waiting(false, At(0)));
        look.Begin(At(0));
        look.Reset();
        Assert.False(look.Waiting(false, At(1)));
    }
}
