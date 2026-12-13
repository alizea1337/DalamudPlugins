using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Modules.Sightseeing.Logic;
using Xunit;

namespace Provenance.Tests;

public class VistaUnlockTests
{
    private const uint Gladiator = 1, Carpenter = 8, Paladin = 19;
    private const uint FirstQuest = 65698, North = 67643;

    private static readonly UnlockQuest SightsOfTheNorth = new(North, "Sights of the North", 52, [Gladiator, Carpenter, Paladin],
        [(67145u, "Where the Chocobos Roam"), (FirstQuest, "A Sight to Behold")], false);

    private static UnlockFacts Facts(uint job = Paladin, bool completed = false, bool accepted = false, uint[]? done = null,
        Dictionary<uint, int>? levels = null, uint[]? gearsets = null)
    {
        var lv = levels ?? new Dictionary<uint, int> { [Paladin] = 60 };
        var sets = gearsets ?? [Paladin, Carpenter];
        return new(completed, accepted, (done ?? [67145u, FirstQuest]).ToHashSet(), job, j => lv.GetValueOrDefault(j), sets.Contains);
    }

    [Fact]
    public void AQuestWhoseNeedsAreMetCanBeDoneOnTheClassWorn()
        => Assert.Equal(UnlockCan.Go, VistaUnlock.Judge(SightsOfTheNorth, Facts()).Can);

    [Fact]
    public void ADoneQuestIsDoneAndOneInTheJournalIsResumed()
    {
        Assert.Equal(UnlockCan.Done, VistaUnlock.Judge(SightsOfTheNorth, Facts(completed: true)).Can);
        Assert.Equal(UnlockCan.Resume, VistaUnlock.Judge(SightsOfTheNorth, Facts(accepted: true, done: [])).Can);
    }

    [Fact]
    public void AMissingEarlierQuestIsNamedFirstInTheGamesOrder()
    {
        var v = VistaUnlock.Judge(SightsOfTheNorth, Facts(done: [FirstQuest]));
        Assert.Equal(UnlockCan.NeedsQuest, v.Can);
        Assert.Equal("Where the Chocobos Roam", v.Quest);
        Assert.Equal(67145u, v.QuestId);
    }

    [Fact]
    public void AnyOfSeveralEarlierQuestsIsEnoughWhenTheGameSaysSo()
    {
        var either = SightsOfTheNorth with { AnyPrevious = true };
        Assert.Equal(UnlockCan.Go, VistaUnlock.Judge(either, Facts(done: [FirstQuest])).Can);
        Assert.Equal(UnlockCan.NeedsQuest, VistaUnlock.Judge(either, Facts(done: [])).Can);
    }

    private const uint Marauder = 3, Warrior = 21, Miner = 16;

    [Fact]
    public void TooLowOnTheClassWornSwitchesToTheHighestCombatClassWithAGearset()
    {
        var levels = new Dictionary<uint, int> { [Paladin] = 40, [Carpenter] = 90, [Gladiator] = 90, [Warrior] = 60 };
        // Gladiator is higher but has no gearset: never worn without one; Carpenter is never changed to (it can't fight).
        var quest = SightsOfTheNorth with { Jobs = [Gladiator, Carpenter, Paladin, Warrior] };
        var v = VistaUnlock.Judge(quest, Facts(levels: levels, gearsets: [Paladin, Carpenter, Warrior]));
        Assert.Equal(UnlockCan.GoAsOther, v.Can);
        Assert.Equal(Warrior, v.Job);
    }

    [Fact]
    public void ACrafterOrGathererWornThatQualifiesStaysOn()
    {
        var v = VistaUnlock.Judge(SightsOfTheNorth, Facts(job: Carpenter, levels: new Dictionary<uint, int> { [Carpenter] = 60, [Paladin] = 90 }));
        Assert.Equal(UnlockCan.Go, v.Can);
        Assert.Equal(Carpenter, v.Job);
    }

    [Fact]
    public void TheCombatJobPickedUnderSettingsComesFirst()
    {
        var quest = SightsOfTheNorth with { Jobs = [Paladin, Warrior, Marauder] };
        var levels = new Dictionary<uint, int> { [Miner] = 10, [Paladin] = 90, [Warrior] = 60 };
        var facts = Facts(job: Miner, levels: levels, gearsets: [Paladin, Warrior, Miner]) with { PreferredJob = Warrior };
        Assert.Equal(Warrior, VistaUnlock.Judge(quest, facts).Job);
        Assert.Equal(Paladin, VistaUnlock.Judge(quest, facts with { PreferredJob = Marauder }).Job);
    }

    [Fact]
    public void NoChangeIsOfferedWhenTheClassWornCantBeChangedBackTo()
    {
        var levels = new Dictionary<uint, int> { [Miner] = 10, [Paladin] = 90 };
        var v = VistaUnlock.Judge(SightsOfTheNorth with { Jobs = [Paladin] },
            Facts(job: Miner, levels: levels) with { WearsGearset = false });
        Assert.Equal(UnlockCan.ChangeYourself, v.Can);
        Assert.Equal(Paladin, v.Job);
        Assert.False(v.CanStart);
    }

    [Fact]
    public void NoClassHighEnoughNamesTheLevel()
    {
        var v = VistaUnlock.Judge(SightsOfTheNorth, Facts(levels: new Dictionary<uint, int> { [Paladin] = 51 }));
        Assert.Equal(UnlockCan.NeedsLevel, v.Can);
        Assert.Equal(52, v.Level);
    }

    [Fact]
    public void AClassTheQuestDoesntTakeIsNeverPicked()
    {
        var onlyCrafters = SightsOfTheNorth with { Jobs = [Carpenter] };
        var v = VistaUnlock.Judge(onlyCrafters, Facts(levels: new Dictionary<uint, int> { [Paladin] = 90, [Carpenter] = 10 }));
        Assert.Equal(UnlockCan.NeedsLevel, v.Can);
    }

    private static VistaEntry Locked(uint id, uint quest, string name) => new(new Vista(
        id, (int)id, "Heavensward", "Vista " + id, "Coerthas", 397, 1, Vector3.One, quest, name, false, "/lookout", 0, 0,
        new VistaWindow(0xffffff, []), "", 0, VistaVolume.FromLevel(Vector3.One, 1)), VistaState.NeedsQuest, null);

    [Fact]
    public void LockedVistasAreGroupedOncePerQuestInTheLogsOrder()
    {
        var entries = new[]
        {
            Locked(1, North, "Sights of the North"), Locked(2, 68456, "Sights of Crimson and Dawn"), Locked(3, North, "Sights of the North"),
            new VistaEntry(Locked(4, North, "Sights of the North").Spot, VistaState.Ready, null),
        };
        var groups = VistaUnlock.Group(entries);
        Assert.Equal(new[] { North, 68456u }, groups.Select(g => g.QuestId).ToArray());
        Assert.Equal(new uint[] { 1, 3 }, groups[0].Vistas.Select(v => v.Spot.Id).ToArray());
    }
}
