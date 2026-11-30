using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public class CosmicSideScheduleTests
{
    private static readonly MechEvent Directive = new(7, 90, 130, 110, 400, true, true, true, false, false, false);

    [Fact]
    public void A_search_uses_one_opportunity_even_if_it_times_out()
    {
        var schedule = new CosmicSideSchedule();
        Assert.True(schedule.CanSearch);
        schedule.Searched();
        Assert.False(schedule.CanSearch);
        schedule.FinishedMech((7, 400));
        Assert.False(schedule.CanSearch);
        schedule.ReportedMission();
        Assert.True(schedule.CanSearch);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void A_finished_attempt_waits_out_only_its_own_live_participation(bool joined, bool applied, bool selected)
    {
        var schedule = new CosmicSideSchedule();
        var live = Directive with { Joined = joined, Submitted = applied, Accepted = selected };
        Assert.True(schedule.CanWork(live));
        Assert.False(schedule.WaitingForExit(live, 150));
        schedule.FinishedMech((live.Id, live.Ends));
        Assert.False(schedule.CanWork(live));
        Assert.True(schedule.WaitingForExit(live, 150));
        Assert.False(schedule.WaitingForExit(Directive, 150));
        Assert.True(schedule.WaitingForExit(Directive, 150, personalReceipt: true));
        Assert.False(schedule.WaitingForExit(Directive with { Id = 8 }, 150, personalReceipt: true));
        Assert.False(schedule.WaitingForExit(live, 400));
        Assert.False(schedule.WaitingForExit(live with { Id = 8 }, 150));
        Assert.True(schedule.CanWork(live with { Ends = 800 }));
        Assert.False(schedule.CanWork(default));
    }
}
