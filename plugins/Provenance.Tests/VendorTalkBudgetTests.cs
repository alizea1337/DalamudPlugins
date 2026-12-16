using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public sealed class VendorTalkBudgetTests
{
    [Fact]
    public void ExactVendorPathRejectsAmbiguousUnrecognisedAndRepeatedChoices()
    {
        string[] labels = ["Purchase items", "Materials"];
        Assert.Equal(1, VendorTalkBudget.ExactEntry(["Cancel", "Purchase items"], labels, 0));
        Assert.Equal(0, VendorTalkBudget.ExactEntry(["Materials", "Cancel"], labels, 1));
        Assert.Equal(-1, VendorTalkBudget.ExactEntry(["Materials", "Materials"], labels, 1));
        Assert.Equal(-1, VendorTalkBudget.ExactEntry(["Purchase items", "Cancel"], labels, 1));
        Assert.Equal(-1, VendorTalkBudget.ExactEntry(["Sell materials"], labels, 1));
        Assert.Equal(-1, VendorTalkBudget.ExactEntry(["Materials"], labels, 2));
    }

    [Fact]
    public void OnlyANewMenuEntryAllowsTryingAnotherShop()
    {
        var budget = new VendorTalkBudget();
        var now = DateTime.UnixEpoch;
        budget.Start(now);
        Assert.False(budget.TryAnotherShop(0, now.AddMinutes(2)));
        Assert.True(budget.TryAnotherShop(1, now.AddMinutes(2)));
        Assert.False(budget.Expired(now.AddMinutes(2)));
        Assert.False(budget.TryAnotherShop(1, now.AddMinutes(3)));
        Assert.True(budget.TryAnotherShop(2, now.AddMinutes(3)));
        budget.Start(now.AddMinutes(4));
        Assert.True(budget.TryAnotherShop(1, now.AddMinutes(4)));
    }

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
