using System.Linq;
using Provenance.Core.Logic.Character;
using Xunit;

namespace Provenance.Tests;

public class GearsetSaveTests
{
    [Theory]
    [InlineData("Character")]
    [InlineData("GearSetList")]
    [InlineData("GearSetView")]
    [InlineData("_GearsetPreview")]
    [InlineData("BannerEditor")]
    [InlineData("BannerPreview")]
    [InlineData("ArmouryBoard")]
    [InlineData("RecommendEquip")]
    [InlineData("MiragePrismPrismBox")]
    [InlineData("MiragePrismPrismBoxCrystallize")]
    [InlineData("MiragePrismMiragePlate")]
    [InlineData("MiragePrismPlate")]
    public void VisibleGearsetWindowsBlockUpdatesEvenWithoutFocus(string name)
    {
        Assert.True(GearsetSave.GearsetWindow(name));
        Assert.False(GearsetSave.GearsetWindow("ChatLog"));
    }

    [Fact]
    public void GearsetUpdateRequiresTheSameSetAndAllOtherSlotsIncludingQuality()
    {
        uint[] saved = [2500, 1003000, 0, 450, 0, 0, 0, 0, 1000, 0, 0, 0, 0, 0];
        uint[] worn = [38726, .. saved.Skip(1)];
        Assert.True(GearsetSave.OnlyMainHandChanged(4, 4, 2500, 38726, saved, worn));
        Assert.False(GearsetSave.OnlyMainHandChanged(4, 2, 2500, 38726, saved, worn));
        Assert.False(GearsetSave.OnlyMainHandChanged(4, 4, 2500, 38726, saved, worn[..13]));
        Assert.False(GearsetSave.OnlyMainHandChanged(4, 4, 2400, 38726, saved, worn));
        worn[1] = 3000;
        Assert.False(GearsetSave.OnlyMainHandChanged(4, 4, 2500, 38726, saved, worn));
    }
}
