using System;
using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class DiademSafetyTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_scene_right_after_entering_the_Diadem_is_waited_out()
        => Assert.Equal(DiademSafety.Verdict.Wait, DiademSafety.Classify(inside: true, alive: true, loggingOut: false,
            busy: true, Now, waitingSince: null));

    [Fact]
    public void A_scene_that_outlasts_the_bound_stops_the_run()
        => Assert.Equal(DiademSafety.Verdict.Stop, DiademSafety.Classify(true, true, false, busy: true,
            Now, waitingSince: Now - DiademSafety.Bound));

    [Fact]
    public void A_scene_still_inside_the_bound_keeps_waiting()
        => Assert.Equal(DiademSafety.Verdict.Wait, DiademSafety.Classify(true, true, false, busy: true,
            Now, waitingSince: Now - DiademSafety.Bound + TimeSpan.FromSeconds(1)));

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void Leaving_the_Diadem_dying_or_logging_out_stops_at_once(bool inside, bool alive, bool loggingOut)
    {
        Assert.Equal(DiademSafety.Verdict.Stop, DiademSafety.Classify(inside, alive, loggingOut, busy: false, Now, null));
        Assert.Equal(DiademSafety.Verdict.Stop, DiademSafety.Classify(inside, alive, loggingOut, busy: true, Now, null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Gathering_starts_inside_the_Diadem_even_while_its_opening_scene_plays(bool scene)
        => Assert.True(DiademSafety.MayStart(inside: true, alive: true, loggingOut: false, busy: scene));

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void Gathering_does_not_start_outside_the_Diadem_dead_or_logging_out(bool inside, bool alive, bool loggingOut)
    {
        Assert.False(DiademSafety.MayStart(inside, alive, loggingOut, busy: false));
        Assert.False(DiademSafety.MayStart(inside, alive, loggingOut, busy: true));
    }

    [Fact]
    public void A_clear_frame_inside_the_Diadem_goes_on()
        => Assert.Equal(DiademSafety.Verdict.Go, DiademSafety.Classify(true, true, false, busy: false, Now, Now));
}
