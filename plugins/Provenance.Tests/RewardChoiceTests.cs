using System;
using Provenance.Core.Logic.Quests;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public class RewardChoiceTests
{
    private static RewardOption Item(int slot, uint id, uint price, uint amount = 1, uint icon = 20204)
        => new(slot, id, false, icon, amount, $"item {id}", price);

    private static RewardOption Gil(int slot, uint amount, uint id = 0) => new(slot, id, false, RewardChoice.GilIcon, amount, "gil", 0);

    [Fact]
    public void NothingToChooseFrom()
        => Assert.Null(RewardChoice.Pick(Array.Empty<RewardOption>()));

    [Fact]
    public void QuickarmBattledanceAndSavageMightAreRankedBeforePressingAnEnabledCompleteButton()
    {
        var quickarm = Item(0, 5717, 90) with { MateriaParam = 45 };
        var battledance = Item(1, 5682, 90) with { MateriaParam = 19 };
        var savageMight = Item(2, 5677, 90) with { MateriaParam = 44 };
        var best = RewardChoice.Pick(new[] { quickarm, battledance, savageMight });
        Assert.Equal(savageMight, best);
        Assert.Equal(RewardAction.Select, RewardChoice.Next(true, best, null, canComplete: true));
        Assert.Equal(RewardAction.Select, RewardChoice.Next(true, best, quickarm, canComplete: true));
        Assert.Equal(RewardAction.Select, RewardChoice.Next(true, best, savageMight, canComplete: false));
        Assert.Equal(RewardAction.Complete, RewardChoice.Next(true, best, savageMight, canComplete: true));
    }

    [Fact]
    public void AStickySituationSelectsHeavensEyeFromItsOwnThreeRewards()
    {
        var piety = Item(0, 5632, 90) with { MateriaParam = 6 };
        var heavensEye = Item(1, 5667, 90) with { MateriaParam = 22 };
        var quickarm = Item(2, 5717, 90) with { MateriaParam = 45 };
        Assert.Equal(heavensEye, RewardChoice.Pick(new[] { piety, heavensEye, quickarm }));
    }

    [Theory]
    [InlineData(5717, 45)] // Quickarm IV
    [InlineData(5679, 19)] // Battledance I
    [InlineData(5682, 19)] // Battledance IV
    [InlineData(5692, 73)] // Gatherer's Guile IV
    public void ThePreferredMateriaBeatsTheAutomaticPickAtAnyGrade(uint id, uint stat)
    {
        var usual = Item(0, 5672, 90) with { MateriaParam = 27 };
        var preferred = Item(2, id, 10) with { MateriaParam = stat };
        var options = new[] { usual, Gil(1, 2000), preferred };
        Assert.Equal(preferred, RewardChoice.Pick(options, stat));
        Assert.Contains("your preferred materia", RewardChoice.Why(preferred, options, stat));
        Assert.Equal(usual, RewardChoice.Pick(options, 0));
        Assert.Equal(usual, RewardChoice.Pick(options, 11)); // CP isn't offered.
        Assert.Equal(usual, RewardChoice.Pick(options, uint.MaxValue));
    }

    [Fact]
    public void APreferenceNeverChangesAnOrdinaryRewardIntoMateria()
    {
        var valuable = Item(0, 5825, 8000);
        var gil = Gil(1, 1000);
        Assert.Equal(gil, RewardChoice.Pick(new[] { valuable, gil }, 19));
    }

    [Fact]
    public void AQuestWithOptionsWaitsForThemAndAnOrdinaryHandInCanComplete()
    {
        Assert.Equal(RewardAction.Wait, RewardChoice.Next(true, null, null, canComplete: true));
        Assert.Equal(RewardAction.Wait, RewardChoice.Next(false, null, null, canComplete: false));
        Assert.Equal(RewardAction.Complete, RewardChoice.Next(false, null, null, canComplete: true));
    }

    [Fact]
    public void ALingeringRewardWindowRetriesItsVisibleChoiceAfterComplete()
    {
        var reward = Item(0, 5682, 90) with { MateriaParam = 19 };
        Assert.Equal(RewardAction.Select, RewardChoice.Next(true, reward, reward, canComplete: true, submitted: true));
        Assert.Equal(RewardAction.Wait, RewardChoice.Next(true, null, reward, canComplete: true, submitted: true));
    }

    [Fact]
    public void BaGosBehestPicksCriticalHitFromTheThreeOfferedMateria()
    {
        var options = new[]
        {
            Item(0, 5632, 90) with { MateriaParam = 6 },  // Piety IV
            Item(1, 5672, 90) with { MateriaParam = 27 }, // Savage Aim IV
            Item(2, 5722, 90) with { MateriaParam = 46 }, // Quicktongue IV
        };
        var pick = RewardChoice.Pick(options)!;
        Assert.Equal(1, pick.Slot);
        Assert.Contains("materia", RewardChoice.Why(pick, options));
    }

    [Fact]
    public void GilComesFirstEvenWhenAnOrdinaryItemSellsForMore()
    {
        var options = new[] { Item(0, 2, 5000, 3), Gil(1, 500), Item(2, 3, 90) };
        var pick = RewardChoice.Pick(options)!;
        Assert.Equal(1, pick.Slot);
        Assert.Equal("gil comes first", RewardChoice.Why(pick, options));
    }

    [Fact]
    public void ItemOneIsGilWithoutTheSackIcon()
        => Assert.Equal(2, RewardChoice.Pick(new[] { Item(0, 2, 90), Item(1, 3, 90), new RewardOption(2, 1, false, 65002, 300, "gil", 0) })!.Slot);

    [Fact]
    public void TheLargerSumOfGilWins()
        => Assert.Equal(2, RewardChoice.Pick(new[] { Gil(0, 100), Item(1, 2, 90), Gil(2, 300) })!.Slot);

    [Fact]
    public void ThenTheItemThatSellsForTheMost()
    {
        var options = new[] { Item(0, 2, 90), Item(1, 3, 120), Item(2, 4, 100) };
        var pick = RewardChoice.Pick(options)!;
        Assert.Equal(1, pick.Slot);
        Assert.Equal("sells for the most (120 gil)", RewardChoice.Why(pick, options));
    }

    [Fact]
    public void TheAmountCounts()
        // Two at 50 sell for more than one at 90.
        => Assert.Equal(1, RewardChoice.Pick(new[] { Item(0, 2, 90), Item(1, 3, 50, 2) })!.Slot);

    [Fact]
    public void ATieGoesToTheFirstListed()
    {
        var options = new[] { Item(0, 2, 90), Item(1, 3, 90), Item(2, 4, 90) };
        var pick = RewardChoice.Pick(options)!;
        Assert.Equal(0, pick.Slot);
        Assert.Contains("the first listed", RewardChoice.Why(pick, options));
    }

    [Fact]
    public void TheListedOrderIsTheSlotsNotTheArrays()
        => Assert.Equal(1, RewardChoice.Pick(new[] { Item(3, 2, 90), Item(1, 3, 90) })!.Slot);

    [Theory]
    [InlineData(5667, 22)] // Direct Hit
    [InlineData(5677, 44)] // Determination
    [InlineData(5702, 70)] // Craftsmanship
    [InlineData(5712, 71)] // Control
    [InlineData(5687, 72)] // Gathering
    [InlineData(5692, 73)] // Perception
    public void ACommonMateriaBeatsGilAndAnItemThatSellsForMore(uint itemId, uint stat)
    {
        var options = new[] { Gil(0, 500), Item(1, 5825, 5000), Item(2, itemId, 10) with { MateriaParam = stat } };
        var pick = RewardChoice.Pick(options)!;
        Assert.Equal(2, pick.Slot);
        Assert.Contains("materia", RewardChoice.Why(pick, options));
    }

    [Fact]
    public void TwoGradesOfCriticalHitAreChosenInDisplayedOrder()
    {
        var gradeI = Item(1, 5669, 5) with { MateriaParam = 27 };
        var gradeXII = Item(4, 41772, 900, 3) with { MateriaParam = 27 };
        Assert.Equal(gradeI, RewardChoice.Pick(new[] { gradeXII, gradeI }));
        var higherListedFirst = gradeXII with { Slot = 0 };
        Assert.Equal(higherListedFirst, RewardChoice.Pick(new[] { gradeI, higherListedFirst }));
    }

    [Fact]
    public void IxalRewardsPreferCraftingOrGatheringPoints()
    {
        var cp = Item(1, 5707, 90) with { MateriaParam = 11 };
        var gp = Item(1, 5697, 90) with { MateriaParam = 10 };
        var highWind = new[] { Item(0, 5702, 90) with { MateriaParam = 70 }, cp, Item(2, 5692, 90) with { MateriaParam = 73 } };
        var westForFishing = new[] { Item(0, 5687, 90) with { MateriaParam = 72 }, gp, cp with { Slot = 2 } };
        Assert.Equal(cp, RewardChoice.Pick(highWind));
        Assert.Equal(gp, RewardChoice.Pick(westForFishing));
    }

    [Fact]
    public void ASpeedMateriaIsPickedWhenOnlySpecialistMateriaAreOffered()
    {
        // Allied quest 1242 offers Piety, Tenacity and Spell Speed, in that order.
        var piety = Item(0, 5632, 90) with { MateriaParam = 6 };
        var tenacity = Item(1, 5682, 90) with { MateriaParam = 19 };
        var speed = Item(2, 5722, 90) with { MateriaParam = 46 };
        var options = new[] { piety, tenacity, speed };
        Assert.Equal(speed, RewardChoice.Pick(options));
        Assert.Contains("speed", RewardChoice.Why(speed, options));
        var gil = Gil(4, 500);
        Assert.Equal(gil, RewardChoice.Pick(new[] { piety, speed, gil }));
    }

    [Fact]
    public void TwoRemainingSpecialistMateriaIgnorePriceAndQuantity()
    {
        var first = Item(0, 5632, 10) with { MateriaParam = 6 };
        var expensive = Item(1, 5682, 900, 3) with { MateriaParam = 19 };
        var options = new[] { expensive, first };
        Assert.Equal(first, RewardChoice.Pick(options));
        Assert.Contains("first listed", RewardChoice.Why(first, options));
    }

    [Fact]
    public void AnAmountOfZeroCountsAsOne()
    {
        Assert.Equal(90ul, Item(0, 5702, 90, 0).VendorValue);
        Assert.Equal(180ul, Item(0, 5702, 90, 2).VendorValue);
    }
}
