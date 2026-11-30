using System;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

public class VoyageProgressTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Registration_outside_the_run_limit_does_not_start_a_trip()
    {
        Assert.False(VoyageProgress.CanWait(Now, Now.AddMinutes(40), 40));
        Assert.False(VoyageProgress.CanWait(Now, Now.AddMinutes(40), 5));
        Assert.False(VoyageProgress.CanWait(Now, Now.AddMinutes(40), 41));
        Assert.True(VoyageProgress.CanWait(Now, Now.AddMinutes(40), 85));
        Assert.True(VoyageProgress.CanWait(Now, Now.AddMinutes(115), 0));
        Assert.False(VoyageProgress.CanWait(Now, Now.AddMinutes(-14), 1));
        Assert.True(VoyageProgress.CanWait(Now, Now.AddMinutes(-14), 31));
        Assert.False(VoyageProgress.CanWait(Now, Now.AddHours(25), 0));
    }

    [Fact]
    public void A_late_boarding_still_has_a_deadline_even_with_the_security_limit_off()
    {
        var opens = Now.AddMinutes(110);
        var voyage = new VoyageProgress(Now, opens, 0);
        Assert.Equal(VoyageState.BeforeBoarding, voyage.Observe(opens, false, false));
        Assert.Equal(VoyageState.AtSea, voyage.Observe(opens.AddMinutes(14), true, false));
        Assert.Equal(VoyageState.Expired, voyage.Observe(opens.AddHours(2), true, false));
    }

    [Fact]
    public void Entering_the_duty_waits_for_the_director_without_registering_again()
    {
        var voyage = new VoyageProgress(Now, Now, 90);
        Assert.Equal(VoyageState.ChangingArea, voyage.Observe(Now, false, false, enteringDuty: true));
        Assert.Equal(VoyageState.AtSea, voyage.Observe(Now.AddSeconds(5), true, false));
        var foreign = new VoyageProgress(Now, Now, 90);
        foreign.Observe(Now, false, false, enteringDuty: true);
        Assert.Equal(VoyageState.Left, foreign.Observe(Now.AddSeconds(31), false, false, enteringDuty: true));
    }

    [Fact]
    public void Zone_changes_cannot_silently_register_for_another_voyage()
    {
        var voyage = new VoyageProgress(Now, Now, 90);
        Assert.Equal(VoyageState.AtSea, voyage.Observe(Now, true, false));
        Assert.Equal(VoyageState.ChangingArea, voyage.Observe(Now.AddSeconds(1), false, false));
        Assert.Equal(VoyageState.AtSea, voyage.Observe(Now.AddSeconds(5), true, false));
        Assert.Equal(VoyageState.ChangingArea, voyage.Observe(Now.AddSeconds(12), false, false));
        Assert.Equal(VoyageState.Left, voyage.Observe(Now.AddMinutes(2), false, false));
    }

    [Fact]
    public void Joining_A_Fish_Guide_Voyage_Before_The_Route_Loads_Tracks_Only_Its_Eventual_Route()
    {
        var guide = new VoyageProgress(Now, Now, 90, 0);
        Assert.True(guide.AcceptsRoute(0, forGuide: true));
        Assert.Equal(0u, guide.RouteId);
        Assert.True(guide.AcceptsRoute(23, forGuide: true));
        Assert.Equal(23u, guide.RouteId);
        Assert.True(guide.AcceptsRoute(0, forGuide: true));
        Assert.False(guide.AcceptsRoute(24, forGuide: true));
        Assert.Equal(23u, guide.RouteId);
        var regular = new VoyageProgress(Now, Now, 90, 0);
        Assert.True(regular.AcceptsRoute(23, forGuide: false));
        Assert.Equal(0u, regular.RouteId);
        var registered = new VoyageProgress(Now, Now, 90, 11);
        Assert.False(registered.AcceptsRoute(23, forGuide: false));
        Assert.False(registered.AcceptsRoute(23, forGuide: true));
    }

    [Fact]
    public void Real_results_finish_immediately_and_a_security_limit_stops_work_at_sea()
    {
        var voyage = new VoyageProgress(Now, Now, 2);
        Assert.Equal(VoyageState.AtSea, voyage.Observe(Now, true, false));
        Assert.Equal(VoyageState.Expired, voyage.Observe(Now.AddMinutes(2), true, false));
        var finished = new VoyageProgress(Now, Now, 2);
        Assert.Equal(VoyageState.Completed, finished.Observe(Now.AddMinutes(1), true, true));
    }
}
