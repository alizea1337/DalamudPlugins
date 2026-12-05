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
        Assert.Equal(VoyageState.ChangingArea, voyage.Observe(Now, false, false, enteringDuty: true, expectedDuty: 952, liveDuty: 952));
        Assert.Equal(VoyageState.AtSea, voyage.Observe(Now.AddSeconds(5), true, false));
        var foreign = new VoyageProgress(Now, Now, 90);
        foreign.Observe(Now, false, false, enteringDuty: true, expectedDuty: 952, liveDuty: 952);
        Assert.Equal(VoyageState.Left, foreign.Observe(Now.AddSeconds(31), false, false, enteringDuty: true, expectedDuty: 952, liveDuty: 952));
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
        Assert.True(guide.AcceptsRoute(0));
        Assert.Equal(0u, guide.RouteId);
        Assert.True(guide.AcceptsRoute(23));
        Assert.Equal(23u, guide.RouteId);
        Assert.True(guide.AcceptsRoute(0));
        Assert.False(guide.AcceptsRoute(24));
        Assert.Equal(23u, guide.RouteId);
        var regular = new VoyageProgress(Now, Now, 90, 0);
        Assert.True(regular.AcceptsRoute(23));
        Assert.Equal(23u, regular.RouteId);
        Assert.False(regular.AcceptsRoute(24));
        var registered = new VoyageProgress(Now, Now, 90, 11);
        Assert.False(registered.AcceptsRoute(23));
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

    [Fact]
    public void Transfer_pauses_the_missing_director_clock_even_after_duty_entry()
    {
        var voyage = new VoyageProgress(Now, Now, 90);
        voyage.Observe(Now, false, false, true, expectedDuty: 952, liveDuty: 952);
        voyage.Observe(Now.AddSeconds(5), false, false, true, loading: true);
        Assert.Equal(VoyageState.ChangingArea, voyage.Observe(Now.AddSeconds(65), false, false, true, expectedDuty: 952, liveDuty: 952));
        Assert.Equal(VoyageState.AtSea, voyage.Observe(Now.AddSeconds(66), true, false, true, expectedDuty: 952, liveDuty: 952));
    }

    [Fact]
    public void The_finder_condition_identifies_the_sailing_independently_of_the_director()
    {
        var voyage = new VoyageProgress(Now, Now, 90);
        Assert.Equal(VoyageState.ChangingArea, voyage.Observe(Now, false, false, true, expectedDuty: 952, liveDuty: 0));
        var route = new OceanRoute(23, 952, 0, "Test sailing", []);
        var finder = (RowId: 952u, Content: 78u);
        var director = (Content: 78u, Route: route.Id);
        Assert.True(voyage.AcceptsRoute(director.Route));
        Assert.NotEqual(route.DutyId, director.Content);
        Assert.Equal(VoyageState.AtSea, voyage.Observe(Now.AddSeconds(40), director.Content == finder.Content,
            false, true, expectedDuty: route.DutyId, liveDuty: finder.RowId));
        Assert.Equal(VoyageState.DifferentDuty, voyage.Observe(Now.AddSeconds(41), false, false, true, expectedDuty: 952, liveDuty: 721));
    }

    [Theory]
    [InlineData(0u, 952u)]
    [InlineData(952u, 0u)]
    public void Ship_completes_with_an_unknown_finder_condition(uint expected, uint live)
    {
        var voyage = new VoyageProgress(Now, Now, 90);
        Assert.Equal(VoyageState.AtSea, voyage.Observe(Now, true, false, true, expectedDuty: expected, liveDuty: live));
        Assert.Equal(VoyageState.Completed, voyage.Observe(Now.AddMinutes(20), true, true, true, expectedDuty: expected, liveDuty: live));
    }
}
