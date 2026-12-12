using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

public class CollectableGpModeTests
{
    [Theory]
    [InlineData(true, false, CollectableGpMode.WaitForFullRotation)]
    [InlineData(true, true, CollectableGpMode.GatherAtOnce)]
    [InlineData(false, false, CollectableGpMode.NeverWait)]
    // Not waiting at all wins over the "at once" flag, which only counts while the run waits.
    [InlineData(false, true, CollectableGpMode.NeverWait)]
    public void TheTwoSavedSettingsReadAsOneChoice(bool wait, bool skip, CollectableGpMode mode)
        => Assert.Equal(mode, CollectableGpModes.Of(wait, skip));

    [Theory]
    [InlineData(CollectableGpMode.WaitForFullRotation, true, false)]
    [InlineData(CollectableGpMode.GatherAtOnce, true, true)]
    [InlineData(CollectableGpMode.NeverWait, false, false)]
    public void OneChoiceIsWrittenToTheTwoSavedSettings(CollectableGpMode mode, bool wait, bool skip)
        => Assert.Equal((wait, skip), CollectableGpModes.Settings(mode));

    [Theory]
    [InlineData(CollectableGpMode.WaitForFullRotation)]
    [InlineData(CollectableGpMode.GatherAtOnce)]
    [InlineData(CollectableGpMode.NeverWait)]
    public void EveryChoiceRoundTrips(CollectableGpMode mode)
    {
        var (wait, skip) = CollectableGpModes.Settings(mode);
        Assert.Equal(mode, CollectableGpModes.Of(wait, skip));
    }

    [Fact]
    public void CordialsAreOnlyOfferedWhileTheRunWaitsOrGathersAtOnce()
    {
        Assert.True(CollectableGpModes.UsesCordials(CollectableGpMode.WaitForFullRotation));
        Assert.True(CollectableGpModes.UsesCordials(CollectableGpMode.GatherAtOnce));
        Assert.False(CollectableGpModes.UsesCordials(CollectableGpMode.NeverWait));
    }
}
