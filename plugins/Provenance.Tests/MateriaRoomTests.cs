using System.Collections.Generic;
using Provenance.Core.Logic.Character;
using Xunit;

namespace Provenance.Tests;

public class MateriaRoomTests
{
    [Fact]
    public void ExtractsWhileTheBagsKeepMoreThanTheFreeSlotLimit()
    {
        var room = new MateriaRoom();
        Assert.Equal(MateriaStep.Extract, room.Next(pieces: 3, freeSlots: 10, minFreeSlots: 2).Step);
        // One more materia (a new slot) still leaves 3 free, above the limit of 2.
        Assert.Equal(MateriaStep.Extract, room.Next(pieces: 3, freeSlots: 4, minFreeSlots: 2).Step);
    }

    [Fact]
    public void NeverExtractsIntoTheFreeSlotLimit()
    {
        // A materia in a new slot would leave 2 free: the run's own limit, and it would stop the run.
        var room = new MateriaRoom();
        Assert.Equal(MateriaStep.WaitForRoom, room.Next(pieces: 3, freeSlots: 3, minFreeSlots: 2).Step);
        Assert.Equal(MateriaStep.WaitForRoom, room.Next(pieces: 3, freeSlots: 2, minFreeSlots: 2).Step);
        Assert.Equal(MateriaStep.WaitForRoom, room.Next(pieces: 3, freeSlots: 0, minFreeSlots: 2).Step);
    }

    [Fact]
    public void LeavesTheSlotsAPlannedBatchStillFills()
    {
        var room = new MateriaRoom();
        // Four more items to come and the limit of 2: nine free are enough for one piece, seven are not.
        Assert.Equal(MateriaStep.Extract, room.Next(pieces: 3, freeSlots: 9, minFreeSlots: 2, spokenFor: 4).Step);
        Assert.Equal(MateriaStep.WaitForRoom, room.Next(pieces: 3, freeSlots: 7, minFreeSlots: 2, spokenFor: 4).Step);
        Assert.Equal(MateriaStep.WaitForRoom, room.BeforeCraft(enabled: true, last: (1, false), next: (2, false), pieces: 3, freeSlots: 7,
            minFreeSlots: 2, spokenFor: 4).Step);
        // The last craft is done: nothing more to come.
        Assert.Equal(MateriaStep.Extract, room.BeforeCraft(enabled: true, last: (1, false), next: null, pieces: 3, freeSlots: 7, minFreeSlots: 2).Step);
    }

    [Fact]
    public void TheTestersRunStopsExtractingBeforeTheBagsReachTheLimit()
    {
        // The report: 10 pieces at 100%, 7 free slots, the limit at 2, and every materia a kind not yet in the bags.
        var room = new MateriaRoom();
        int pieces = 10, free = 7, extracted = 0;
        var notes = new List<string>();
        while (pieces > 0)
        {
            var (step, note) = room.Next(pieces, free, minFreeSlots: 2);
            if (note != null) notes.Add(note);
            if (step != MateriaStep.Extract) break;
            pieces--;
            free--;
            extracted++;
        }
        Assert.Equal(4, extracted);
        Assert.Equal(3, free); // above the limit: the run's slot stop doesn't fire because of the extraction
        Assert.Equal(new[] { "Materia from 6 pieces of gear waits for bag space." }, notes);
    }

    [Fact]
    public void MateriaThatStacksLeavesTheSlotsAsTheyWereAndExtractionGoesOn()
    {
        // Free slots are read again before each piece: materia that joined a stack took no slot.
        var room = new MateriaRoom();
        for (var pieces = 5; pieces > 0; pieces--)
            Assert.Equal(MateriaStep.Extract, room.Next(pieces, freeSlots: 4, minFreeSlots: 2).Step);
    }

    [Fact]
    public void TheWaitIsSaidOnceNotEveryTimeTheRunLooksAgain()
    {
        var room = new MateriaRoom();
        Assert.Equal("Materia from 2 pieces of gear waits for bag space.", room.Next(2, 3, 2).Note);
        for (var i = 0; i < 10; i++) Assert.Null(room.Next(2, 3, 2).Note);
    }

    [Fact]
    public void AfterTheBagsHadRoomAgainANewWaitIsSaidAgain()
    {
        var room = new MateriaRoom();
        Assert.NotNull(room.Next(2, 3, 2).Note);
        Assert.Equal(MateriaStep.Extract, room.Next(2, 6, 2).Step);
        Assert.Equal("Materia from 1 piece of gear waits for bag space.", room.Next(1, 3, 2).Note);
    }

    [Fact]
    public void NothingAtFullSpiritbondNothingToDoOrSay()
    {
        var room = new MateriaRoom();
        Assert.Equal((MateriaStep.Nothing, (string?)null), room.Next(0, 0, 2));
    }

    // ------------------------------------------------------------------ between crafts

    [Fact]
    public void BetweenCraftsGearAt100PercentIsExtractedWhenTheSettingIsOnAndTheBagsHaveRoom()
    {
        var room = new MateriaRoom();
        Assert.Equal(MateriaStep.Extract, room.BeforeCraft(enabled: true, last: (1, false), next: (2, false), pieces: 2, freeSlots: 20, minFreeSlots: 2).Step);
    }

    [Fact]
    public void BetweenCraftsNothingHappensWithTheSettingOffOrTheQuestNotDone()
    {
        var room = new MateriaRoom();
        Assert.Equal((MateriaStep.Nothing, (string?)null), room.BeforeCraft(enabled: false, last: (1, false), next: (2, false), pieces: 5, freeSlots: 20, minFreeSlots: 2));
        // Nor is a wait for bag space said for an extraction that wouldn't happen anyway.
        Assert.Equal((MateriaStep.Nothing, (string?)null), room.BeforeCraft(enabled: false, last: (1, false), next: (2, false), pieces: 5, freeSlots: 2, minFreeSlots: 2));
    }

    [Fact]
    public void ACosmicExplorationMissionIsNotInterruptedForMateria()
    {
        var room = new MateriaRoom();
        Assert.Equal((MateriaStep.Nothing, (string?)null), room.BeforeCraft(enabled: true, last: (1, true), next: null, pieces: 5, freeSlots: 20, minFreeSlots: 2));
    }

    [Fact]
    public void WithoutBagRoomTheCrafterStaysAtTheLogAndSaysSoOnceForTheWholeBatch()
    {
        var room = new MateriaRoom();
        var notes = new List<string>();
        for (var craft = 0; craft < 30; craft++)
        {
            var (step, note) = room.BeforeCraft(enabled: true, last: (1, false), next: (2, false), pieces: 3, freeSlots: 3, minFreeSlots: 2);
            Assert.Equal(MateriaStep.WaitForRoom, step);
            if (note != null) notes.Add(note);
        }
        Assert.Equal(new[] { "Materia from 3 pieces of gear waits for bag space." }, notes);
    }

    [Fact]
    public void Ten_full_pieces_wait_during_a_repeat_and_can_be_extracted_when_crafting_ends()
    {
        var room = new MateriaRoom();
        Assert.Equal((MateriaStep.Nothing, (string?)null), room.BeforeCraft(enabled: true,
            last: (37825, false), next: (37825, false), pieces: 10, freeSlots: 20, minFreeSlots: 2));
        Assert.Equal(MateriaStep.Extract, room.BeforeCraft(enabled: true, last: (37825, false), next: null,
            pieces: 10, freeSlots: 20, minFreeSlots: 2).Step);
    }

    [Fact]
    public void Returning_from_gathering_checks_the_restored_gear_even_for_the_same_recipe()
    {
        var room = new MateriaRoom();
        Assert.Equal(MateriaStep.Extract, room.BeforeCraft(true, (1, false), (1, false), 3, 20, 2, incomingGear: true).Step);
        Assert.Equal(MateriaStep.WaitForRoom, room.BeforeCraft(true, (1, false), (1, false), 3, 3, 2, incomingGear: true).Step);
        Assert.Equal(MateriaStep.Nothing, room.BeforeCraft(true, (1, false), (1, true), 3, 20, 2, incomingGear: true).Step);
        Assert.Equal(MateriaStep.Nothing, room.BeforeCraft(false, (1, false), (1, false), 3, 20, 2, incomingGear: true).Step);
    }

    [Fact]
    public void Neither_side_of_a_mission_recipe_change_can_trigger_extraction()
    {
        var room = new MateriaRoom();
        Assert.Equal(MateriaStep.Nothing, room.BeforeCraft(true, (1, true), (2, false), 3, 20, 2).Step);
        Assert.Equal(MateriaStep.Nothing, room.BeforeCraft(true, (1, false), (2, true), 3, 20, 2).Step);
    }

    [Fact]
    public void BeforeANewRecipeOrAtTheEndOneFullPieceIsEnough()
    {
        var room = new MateriaRoom();
        Assert.Equal(MateriaStep.Extract, room.BeforeCraft(true, (1, false), (2, false), 1, 20, 2).Step);
        Assert.Equal(MateriaStep.Extract, room.BeforeCraft(true, (1, false), null, 1, 20, 2).Step);
    }
}
