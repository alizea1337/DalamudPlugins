using System.Linq;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Deliveries.Logic;
using Xunit;

namespace Provenance.Tests;

public class DeliveryScripWarningTests
{
    // Keep each slot's punctuation even when its item name is missing, as a translated list can do.
    private static string Warning(uint? first, uint? second)
    {
        string Name(uint? item) => item switch
        {
            33913 => "Purple Crafters’ Scrips", 33914 => "Purple Gatherers’ Scrips",
            41784 => "Orange Crafters’ Scrips", 41785 => "Orange Gatherers’ Scrips", 0 => "", _ => "Company Seals",
        };
        var items = new[] { first, second }.Where(c => c.HasValue).Select(c => "\n- " + Name(c));
        return "Unable to receive the following items:" + string.Concat(items) + "\nProceed?";
    }

    [Theory]
    [InlineData(DeliveryKind.Craft, 33913u, 41784u, 33914u)]
    [InlineData(DeliveryKind.Gather, 33914u, 41785u, 33913u)]
    [InlineData(DeliveryKind.Fish, 33914u, 41785u, 33913u)]
    public void OnlyTheScripsOfferedByThisDeliveryCanBeLost(DeliveryKind kind, uint first, uint second, uint otherJob)
    {
        var known = DeliveryScripWarning.For(kind, first, second, Warning);
        Assert.True(QuestionShape.AnyFits(Warning(first, null), known));
        Assert.True(QuestionShape.AnyFits(Warning(null, second), known));
        Assert.True(QuestionShape.AnyFits(Warning(first, second), known));
        Assert.False(QuestionShape.AnyFits(Warning(first, 9), known));
        Assert.False(QuestionShape.AnyFits(Warning(otherJob, null), known));
        Assert.False(QuestionShape.AnyFits(Warning(null, null), known));
        Assert.False(QuestionShape.AnyFits("Accept party invitation?", known));
    }

    [Fact]
    public void ADeliveryBelowTheLevelForOrangeScripsCanOnlyLosePurpleScrips()
    {
        var purpleOnly = DeliveryScripWarning.For(DeliveryKind.Craft, 33913, 0, Warning);
        Assert.True(QuestionShape.AnyFits(Warning(33913, null), purpleOnly));
        Assert.False(QuestionShape.AnyFits(Warning(33913, 41784), purpleOnly));
        Assert.False(QuestionShape.AnyFits(Warning(null, 41784), purpleOnly));
    }

    [Theory]
    [InlineData(0u, 0u)]
    [InlineData(0u, 41784u)]
    [InlineData(2u, 6u)]
    [InlineData(99u, 41784u)]
    [InlineData(33913u, 99u)]
    [InlineData(33913u, 41785u)]
    [InlineData(33914u, 41785u)]
    public void UnknownOrMismatchedRewardItemsGiveNoPermission(uint first, uint second)
        => Assert.Empty(DeliveryScripWarning.For(DeliveryKind.Craft, first, second, Warning));

    [Fact]
    public void AWarningWithUnreadableItemNamesIsNeverAccepted()
    {
        string Unreadable(uint? first, uint? second) => Warning(first.HasValue ? 0u : null, second.HasValue ? 0u : null);
        Assert.Empty(DeliveryScripWarning.For(DeliveryKind.Craft, 33913, 41784, Unreadable));
    }
}
