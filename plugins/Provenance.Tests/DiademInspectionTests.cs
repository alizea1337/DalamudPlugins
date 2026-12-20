using System;
using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class DiademInspectionTests
{
    [Theory]
    [InlineData(12, 9, 5, 5)]
    [InlineData(7, 100, 5, 5)]
    [InlineData(380, 19, 5, 15)]
    [InlineData(90, 4, 5, 0)]
    [InlineData(100, 100, 0, 0)]
    public void Presents_only_complete_sets_within_the_selected_allowance(int stack, int allowed, int batch, int expected)
        => Assert.Equal(expected, InspectionReceipt.Quantity(stack, allowed, batch));

    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void BothBagChangesMustMatchBeforeAnotherInspection()
    {
        var receipt = new InspectionReceipt(52, 7, 50, Now);
        Assert.Equal(0, receipt.Received(47, 12, Now.AddSeconds(1)));
        Assert.Equal(0, receipt.Received(2, 7, Now.AddSeconds(1)));
        Assert.Equal(0, receipt.Received(2, 12, Now.AddSeconds(2)));
        Assert.Equal(50, receipt.Received(2, 57, Now.AddSeconds(4)));
    }

    [Fact]
    public void AnUnacknowledgedOrPartialBatchTimesOut()
    {
        var receipt = new InspectionReceipt(12, 0, 10, Now);
        Assert.Equal(0, receipt.Received(9, 3, Now.AddSeconds(1)));
        Assert.Equal(-1, receipt.Received(9, 3, Now.AddSeconds(12)));
    }

    [Fact]
    public void Changes_beyond_the_submitted_quantity_require_a_fresh_inspection()
    {
        var receipt = new InspectionReceipt(30, 0, 10, Now);
        Assert.Equal(-1, receipt.Received(10, 20, Now.AddSeconds(12)));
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

    [Theory]
    [InlineData("Approved Grade 4 Skybuilders' White Cedar", true, true)]
    [InlineData("Approved Grade 4 Skybuilders' White Cedar", false, false)]
    [InlineData("Approved Grade 4 Skybuilders' Wh", true, true)]
    [InlineData("Approved Grade", true, true)]
    [InlineData("Approved Gr", true, false)]
    [InlineData("Approved Grade 4 Skybuilders' Yew", true, false)]
    [InlineData("Approved Grade 4 Skybuilders' White Cedar Log", false, true)]
    public void ANameCutWithoutAnEllipsisNeedsTheRowIconAndALongPrefix(string visible, bool iconMatches, bool matches)
        => Assert.Equal(matches, InspectionReceipt.Displayed(visible, "Approved Grade 4 Skybuilders' White Cedar Log", iconMatches));

    [Fact]
    public void ACutNameThatAlsoStartsAnotherMaterialsNameIsRefused()
    {
        const string cedar = "Approved Grade 4 Skybuilders' White Cedar Log";
        Assert.False(InspectionReceipt.Displayed("Approved Grade 4 Skybuilders' White", cedar, true, "Approved Grade 4 Skybuilders' White Ash Log"));
        Assert.True(InspectionReceipt.Displayed("Approved Grade 4 Skybuilders' White Ce", cedar, true, "Approved Grade 4 Skybuilders' White Ash Log"));
        Assert.False(InspectionReceipt.Displayed("Approved Grade", cedar, true, "Approved Grade 4 Skybuilders' White Ash Log"));
        Assert.True(InspectionReceipt.Displayed(cedar, cedar, true, cedar + " Extra"));
    }

    [Theory]
    [InlineData("10", 10)]
    [InlineData("10/10", 10)]
    [InlineData(" 5 / 10", 0)]
    [InlineData("20/10", 0)]
    [InlineData("0/10", 0)]
    [InlineData("10/0", 0)]
    [InlineData("10 / 10 / 10", 10)]
    [InlineData("x10", 10)]
    [InlineData("", 0)]
    [InlineData("none", 0)]
    public void TheSetSizeIsTheOneNumberTheLabelRepeats(string label, int expected)
        => Assert.Equal(expected, InspectionReceipt.SetSize(label));
}
