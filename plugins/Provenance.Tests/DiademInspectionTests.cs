using System;
using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class DiademInspectionTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void BothBagChangesMustMatchBeforeAnotherInspection()
    {
        var receipt = new InspectionReceipt(52, 7, 5, Now);
        Assert.Equal(0, receipt.Received(2, 7, Now.AddSeconds(1)));
        Assert.Equal(0, receipt.Received(2, 12, Now.AddSeconds(2)));
        Assert.Equal(50, receipt.Received(2, 57, Now.AddSeconds(4)));
    }

    [Fact]
    public void AnUnacknowledgedOrPartialBatchTimesOut()
    {
        var receipt = new InspectionReceipt(12, 0, 5, Now);
        Assert.Equal(0, receipt.Received(9, 3, Now.AddSeconds(1)));
        Assert.Equal(-1, receipt.Received(9, 3, Now.AddSeconds(12)));
    }

    [Theory]
    [InlineData("Grade 4 Skybuilders' Iron Ore", true)]
    [InlineData("Grade 4 Skybuilders' Iron…", true)]
    [InlineData("Grade 4 Skybuilders' Iron...", true)]
    [InlineData("Grade 4 Skybuilders' Ir", false)]
    [InlineData("Grade 4 Skybuilders' Yew...", false)]
    [InlineData("…", false)]
    public void TheInspectionWindowCanShortenTheSelectedItemName(string visible, bool matches)
        => Assert.Equal(matches, InspectionReceipt.Displayed(visible, "Grade 4 Skybuilders' Iron Ore"));
}
