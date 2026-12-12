using System;
using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public class CrowdChoiceTests
{
    [Fact]
    public void OffersOncePerZoneThroughAnInstanceChangeOrAReplan()
    {
        var choice = new CrowdChoice();
        var now = DateTime.UnixEpoch;
        Assert.False(choice.Offer(100, 0, 9, 5, now));
        Assert.False(choice.Offer(100, 1, 4, 5, now));
        Assert.True(choice.Offer(100, 1, 5, 5, now));
        Assert.False(choice.Offer(100, 2, 20, 5, now.AddMinutes(2)));
        Assert.True(choice.Offer(101, 2, 5, 5, now.AddMinutes(2)));
        Assert.False(choice.Offer(100, 2, 20, 5, now.AddMinutes(5)));
    }

    [Fact]
    public void SelectsOnlyAnotherNumberInTheVerifiedGameMenu()
    {
        string[] options = ["The Ruby Sea \uE0B2", "The Ruby Sea \uE0B1", "Cancel"];
        Assert.Equal(1, CrowdChoice.Destination(options, 2)?.Index);
        Assert.Equal(1, CrowdChoice.Destination(options, 2)?.Instance);
        Assert.Null(CrowdChoice.Destination(["The Ruby Sea \uE0B2", "Cancel"], 2));
        Assert.Null(CrowdChoice.Destination(["The Ruby Sea 1", "Cancel"], 2));
    }
}
