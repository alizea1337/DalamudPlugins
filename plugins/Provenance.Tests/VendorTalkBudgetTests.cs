using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public sealed class VendorTalkBudgetTests
{
    [Fact]
    public void GuardPollsDoNotSpendTheClicksNeededAfterWalkAroundTheCounter()
    {
        var budget = new VendorTalkBudget();
        var now = DateTime.UnixEpoch;
        budget.Start(now);
        budget.Observe(false);
        for (var i = 0; i < 50; i++) budget.Observe(null);
        Assert.False(budget.ClicksUsed);
        Assert.False(budget.Expired(now + TalkTries.StepPatience * 2));
        for (var i = 0; i < 5; i++) budget.Observe(false);
        Assert.True(budget.ClicksUsed);
        budget.Start(now);
        Assert.False(budget.ClicksUsed);
    }

    [Fact]
    public void AGuardThatNeverClearsStillTimesOut()
    {
        var budget = new VendorTalkBudget();
        var now = DateTime.UnixEpoch;
        budget.Start(now);
        budget.Observe(null);
        Assert.False(budget.ClicksUsed);
        Assert.True(budget.Expired(now.AddSeconds(30)));
    }
}
