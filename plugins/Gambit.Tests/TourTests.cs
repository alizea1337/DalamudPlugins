using Gambit.Logic;
using Xunit;

namespace Gambit.Tests;

public class TourTests
{
    private static TriadNpc Npc(uint id) => new(id, 1000 + id, $"npc {id}", $"npc {id}", 1, id * 10, 0, 0, [], false, [7], [70], 10);

    /// <summary>A tour against a list of NPCs: the next is the first one the tour hasn't been to yet.</summary>
    private sealed class Run(TourKind kind, params TriadNpc[] npcs)
    {
        public readonly Tour Tour = Start(kind);
        public long Now = 1000;

        private static Tour Start(TourKind kind)
        {
            var t = new Tour();
            t.Start(kind);
            return t;
        }

        public TourAct Tick(TourView view, long step = 100)
        {
            Now += step;
            return Tour.Tick(Now, view, been => npcs.FirstOrDefault(n => !been.Contains(n.Id)));
        }

        /// <summary>Ticks with the same view until the tour asks for something, at most <paramref name="ms"/>.</summary>
        public TourAct Until(TourView view, long ms = 20000)
        {
            for (long end = Now + ms; Now < end;)
                if (Tick(view) is var act && act != TourAct.None) return act;
            return TourAct.None;
        }
    }

    private static readonly TourView Away = new(SceneClear: true, Trip: Trip.Idle, Distance: null, Window: Shown.None);
    private static TourView Near => Away with { Trip = Trip.Moving, Distance = 2 };
    private static TourView At(Shown window, bool entry = true) => Away with { Distance = 2, Window = window, Entry = entry };

    /// <summary>From the start to a match being played at the first NPC.</summary>
    private static void ToMatch(Run run)
    {
        Assert.Equal(TourAct.Travel, run.Tick(Away));
        Assert.Equal(TourAct.None, run.Tick(Away with { Trip = Trip.Moving, Distance = 30 }));
        // In reach while still moving: the trip is ended and the NPC talked to (some stand behind counters).
        Assert.Equal(TourAct.StopTrip, run.Tick(Near));
        Assert.Equal(TourAct.Interact, run.Until(Away with { Distance = 2 }));
        Assert.Equal(TourAct.PickEntry, run.Until(At(Shown.Menu)));
        Assert.Equal(TourAct.AnswerYes, run.Until(At(Shown.Challenge)));
        Assert.Equal(TourAct.Challenge, run.Until(At(Shown.Request)));
        // The deck is the player's own choice: the tour waits for it.
        Assert.Equal(TourAct.None, run.Until(At(Shown.Deck), 5000));
        Assert.Equal(TourAct.None, run.Until(At(Shown.Board), 5000));
        Assert.Equal(TourStep.Match, run.Tour.Step);
    }

    [Fact]
    public void AResultWindowThatIsBusyForAMomentIsAnsweredOnceItClears()
    {
        var run = new Run(TourKind.Beat, Npc(1), Npc(2));
        ToMatch(run);
        var won = At(Shown.Result) with { Outcome = 1, Beaten = true };
        Assert.Equal(TourAct.None, run.Until(won with { SceneClear = false }, 4000));
        Assert.True(run.Tour.Running);
        Assert.Equal(TourAct.Leave, run.Until(won));
    }

    [Fact]
    public void ABeatTourTalksPlaysAndMovesOnAfterAWin()
    {
        var run = new Run(TourKind.Beat, Npc(1), Npc(2));
        ToMatch(run);
        Assert.Equal(1u, run.Tour.Target!.Id);
        Assert.Equal(TourAct.Leave, run.Until(At(Shown.Result) with { Outcome = 1, Beaten = true }));
        // The window closes; on to the next NPC.
        Assert.Equal(TourAct.Travel, run.Until(Away));
        Assert.Equal(2u, run.Tour.Target!.Id);
        Assert.Equal(1, run.Tour.Won);
    }

    [Fact]
    public void TheTourEndsWhenNoNpcIsLeft()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        ToMatch(run);
        run.Until(At(Shown.Result) with { Outcome = 1, Beaten = true });
        run.Until(At(Shown.None), 3000);
        Assert.False(run.Tour.Running);
        Assert.Equal(TourEnd.Finished, run.Tour.Stopped);
    }

    [Fact]
    public void NothingIsSentToAWindowWhileTheGameIsBetweenSceneSteps()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        run.Tick(Near);
        run.Until(Away with { Distance = 2 });
        // The menu stays open but the scene never clears: no pick, and the tour stops for the player.
        Assert.Equal(TourAct.None, run.Until(At(Shown.Menu) with { SceneClear = false }, 30000));
        Assert.Equal(TourEnd.GameBusy, run.Tour.Stopped);
    }

    [Fact]
    public void AMenuWithoutTheTripleTriadEntryIsLeftToThePlayer()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        run.Tick(Near);
        run.Until(Away with { Distance = 2 });
        Assert.Equal(TourAct.None, run.Until(At(Shown.Menu, entry: false), 3000));
        Assert.Equal(TourEnd.NoEntry, run.Tour.Stopped);
    }

    [Fact]
    public void AMenuStillFillingItsEntriesIsNotJudgedAtOnce()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        run.Tick(Near);
        run.Until(Away with { Distance = 2 });
        // The first frames of a new menu can show no entries yet.
        Assert.Equal(TourAct.None, run.Tick(At(Shown.Menu, entry: false)));
        Assert.Equal(TourAct.None, run.Tick(At(Shown.Menu, entry: false)));
        Assert.True(run.Tour.Running);
        Assert.Equal(TourAct.PickEntry, run.Until(At(Shown.Menu)));
    }

    [Fact]
    public void DialogueIsClickedOnAtMostOnceASecondUntilTheMenuShows()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        run.Tick(Near);
        Assert.Equal(TourAct.Interact, run.Until(Away with { Distance = 2 }));
        Assert.Equal(TourAct.Advance, run.Until(At(Shown.Talk)));
        Assert.Equal(TourAct.None, run.Tick(At(Shown.Talk)));
        Assert.Equal(TourAct.Advance, run.Until(At(Shown.Talk), 1100));
        Assert.Equal(TourAct.PickEntry, run.Until(At(Shown.Menu)));
    }

    [Fact]
    public void TheWinnersLineIsClickedAwayBeforeTheNextTrip()
    {
        var run = new Run(TourKind.Beat, Npc(1), Npc(2));
        ToMatch(run);
        Assert.Equal(TourAct.Leave, run.Until(At(Shown.Result) with { Outcome = 1, Beaten = true }));
        Assert.Equal(TourAct.Advance, run.Until(At(Shown.Talk)));
        Assert.Equal(1u, run.Tour.Target!.Id);
        Assert.Equal(TourAct.Travel, run.Until(Away));
    }

    [Fact]
    public void DialogueThatNeverEndsStopsTheTour()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        run.Tick(Near);
        run.Until(Away with { Distance = 2 });
        int clicks = 0;
        for (int i = 0; i < 400 && run.Tour.Running; i++)
            if (run.Tick(At(Shown.Talk)) == TourAct.Advance) clicks++;
        Assert.False(run.Tour.Running);
        Assert.Equal(TourEnd.Stuck, run.Tour.Stopped);
        Assert.Equal(Tour.TalkClicks, clicks);
    }

    [Fact]
    public void ATripInTheAirIsNotEndedWhenTheNpcComesInReach()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        // Overhead and still flying: Provenance lands first.
        Assert.Equal(TourAct.None, run.Tick(Near with { Flying = true }));
        Assert.Equal(TourStep.Travel, run.Tour.Step);
        Assert.Equal(TourAct.StopTrip, run.Tick(Near));
    }

    [Fact]
    public void OnlyTheMatchWindowsAreFollowedFromTheResult()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        ToMatch(run);
        Assert.Equal(TourAct.Rematch, run.Until(At(Shown.Result) with { Outcome = -1 }));
        Assert.Equal(TourAct.None, run.Until(At(Shown.Board), 2000));
        run.Until(At(Shown.Result) with { Outcome = -1 }, 500);
        // A menu showing while the result is being handled is never answered from there.
        Assert.Equal(TourAct.None, run.Until(At(Shown.Challenge), 3000));
    }

    [Fact]
    public void AQuestionNotAskedByTripleTriadStopsTheTour()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        run.Tick(Near);
        run.Until(Away with { Distance = 2 });
        Assert.Equal(TourAct.None, run.Tick(At(Shown.Question)));
        Assert.Equal(TourEnd.Question, run.Tour.Stopped);
    }

    [Fact]
    public void AnNpcThatNeverAnswersIsSkippedAfterSixTries()
    {
        var run = new Run(TourKind.Beat, Npc(1), Npc(2));
        run.Tick(Away);
        run.Tick(Near);
        int tries = 0;
        for (int i = 0; i < 200 && run.Tour.Target?.Id == 1; i++)
            if (run.Tick(Away with { Distance = 2 }) == TourAct.Interact) tries++;
        Assert.Equal(6, tries);
        Assert.Equal((1u, Skip.NoAnswer), run.Tour.Skipped.Single());
    }

    [Fact]
    public void AfterALossItAsksForARematchAndAfterThreeItMovesOn()
    {
        var run = new Run(TourKind.Beat, Npc(1), Npc(2));
        ToMatch(run);
        for (int loss = 1; loss <= 2; loss++)
        {
            Assert.Equal(TourAct.Rematch, run.Until(At(Shown.Result) with { Outcome = -1 }));
            Assert.Equal(TourAct.None, run.Until(At(Shown.Board), 3000));
        }
        // A draw counts as not won as well.
        Assert.Equal(TourAct.Leave, run.Until(At(Shown.Result) with { Outcome = 0 }));
        Assert.Equal(TourAct.Travel, run.Until(Away));
        Assert.Equal((1u, Skip.LostTooOften), run.Tour.Skipped.Single());
        Assert.Equal(3, run.Tour.Matches);
    }

    [Fact]
    public void AnOpponentWhoDeclinesTheRematchIsChallengedAgain()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        ToMatch(run);
        Assert.Equal(TourAct.Leave, run.Until(At(Shown.Result) with { Outcome = -1, RematchDeclined = true }));
        Assert.Equal(TourAct.Interact, run.Until(At(Shown.None)));
        Assert.Equal(1u, run.Tour.Target!.Id);
    }

    [Fact]
    public void AFailedTripSkipsTheNpcAndASecondInARowStopsTheTour()
    {
        var run = new Run(TourKind.Beat, Npc(1), Npc(2), Npc(3));
        Assert.Equal(TourAct.Travel, run.Tick(Away));
        run.Tick(Away with { Trip = Trip.Moving });
        run.Tick(Away with { Trip = Trip.Failed });
        Assert.Equal((1u, Skip.TravelFailed), run.Tour.Skipped.Single());
        Assert.Equal(TourAct.Travel, run.Tick(Away with { Trip = Trip.Failed }));
        Assert.Equal(2u, run.Tour.Target!.Id);
        run.Tick(Away with { Trip = Trip.Planning });
        run.Tick(Away with { Trip = Trip.Failed });
        Assert.False(run.Tour.Running);
        Assert.Equal(TourEnd.TripsFailed, run.Tour.Stopped);
    }

    [Fact]
    public void TheLastTripsEndStateIsNotTakenForTheNewTrip()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        // "failed" left from an earlier trip, read before Provenance has taken the new one.
        Assert.Equal(TourAct.None, run.Tick(Away with { Trip = Trip.Failed }));
        Assert.Empty(run.Tour.Skipped);
        Assert.True(run.Tour.Running);
    }

    [Fact]
    public void AnNpcNotFoundWhereTheTripEndedIsSkipped()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        run.Tick(Away with { Trip = Trip.Moving });
        run.Until(Away with { Trip = Trip.Arrived }, 30000);
        Assert.Equal((1u, Skip.NpcNotFound), run.Tour.Skipped.Single());
    }

    [Fact]
    public void WithoutProvenanceOrWhenItRefusesTheTourStops()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        run.Tick(Away with { Trip = Trip.Missing });
        Assert.Equal(TourEnd.ProvenanceMissing, run.Tour.Stopped);

        var busy = new Run(TourKind.Beat, Npc(1));
        Assert.Equal(TourAct.Travel, busy.Tick(Away));
        busy.Tour.TravelRefused();
        Assert.Equal(TourEnd.ProvenanceBusy, busy.Tour.Stopped);
    }

    [Fact]
    public void ADeckNotChosenInTimeStopsTheTour()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        run.Tick(Near);
        run.Until(Away with { Distance = 2 });
        run.Until(At(Shown.Request));
        run.Until(At(Shown.Deck), 200000);
        Assert.Equal(TourEnd.DeckNotChosen, run.Tour.Stopped);
    }

    [Fact]
    public void TooLittleMgpForTheFeeQuitsTheChallengeAndStops()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        run.Tick(Near);
        run.Until(Away with { Distance = 2 });
        Assert.Equal(TourAct.Quit, run.Until(At(Shown.Request) with { ShortOfMgp = true }));
        run.Until(At(Shown.None), 2000);
        Assert.Equal(TourEnd.NotEnoughMgp, run.Tour.Stopped);
    }

    [Fact]
    public void FarmingRematchesUntilTheCardsAreGot()
    {
        var run = new Run(TourKind.Farm, Npc(4));
        ToMatch(run);
        // A won match without the card: stay for another.
        Assert.Equal(TourAct.Rematch, run.Until(At(Shown.Result) with { Outcome = 1, Beaten = true }));
        run.Until(At(Shown.Board), 2000);
        Assert.Equal(TourAct.Leave, run.Until(At(Shown.Result) with { Outcome = 1, Beaten = true, CardsDone = true }));
        run.Until(At(Shown.None), 2000);
        Assert.Equal(TourEnd.Finished, run.Tour.Stopped);
        Assert.Equal(2, run.Tour.Matches);
    }

    [Fact]
    public void FarmingStopsAfterItsMatchLimit()
    {
        var run = new Run(TourKind.Farm, Npc(4));
        ToMatch(run);
        int rematches = 0;
        while (run.Until(At(Shown.Result) with { Outcome = 1 }) == TourAct.Rematch)
        {
            rematches++;
            run.Until(At(Shown.Board), 2000);
        }
        Assert.Equal(Tour.FarmLimit - 1, rematches);
        run.Until(At(Shown.None), 2000);
        Assert.Equal((4u, Skip.FarmLimit), run.Tour.Skipped.Single());
    }

    [Fact]
    public void StoppingDuringATripSaysTheTripIsOursToEnd()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        Assert.True(run.Tour.Stop(TourEnd.Player));
        Assert.False(run.Tour.Running);
        Assert.False(run.Tour.Stop(TourEnd.Player));
    }
    /// <summary>From the start to the Talk step at the first NPC, before anything is said to it.</summary>
    private static Run AtTalk(TourKind kind = TourKind.Beat, params TriadNpc[] npcs)
    {
        var run = new Run(kind, npcs.Length == 0 ? [Npc(1)] : npcs);
        run.Tick(Away);
        run.Tick(Near);
        Assert.Equal(TourStep.Talk, run.Tour.Step);
        return run;
    }

    [Fact]
    public void DialogueIsNotClickedWhileTheSceneIsBusyAndABusySceneStopsTheTour()
    {
        var run = AtTalk();
        run.Until(Away with { Distance = 2 });
        Assert.Equal(TourAct.None, run.Until(At(Shown.Talk) with { SceneClear = false }, 30000));
        Assert.Equal(TourEnd.GameBusy, run.Tour.Stopped);
    }

    [Fact]
    public void ClicksHeldBackByABusySceneDontCountAgainstTheDialogue()
    {
        var run = AtTalk();
        run.Until(Away with { Distance = 2 });
        Assert.Equal(TourAct.None, run.Until(At(Shown.Talk) with { SceneClear = false }, 5000));
        int clicks = 0;
        for (int i = 0; i < 400 && run.Tour.Running; i++)
            if (run.Tick(At(Shown.Talk)) == TourAct.Advance) clicks++;
        Assert.Equal(Tour.TalkClicks, clicks);
    }

    [Fact]
    public void InCombatTheTourDoesntTalkAndKeepsItsTimeForAfter()
    {
        var run = AtTalk();
        Assert.Equal(TourAct.None, run.Until(Away with { Distance = 2, InCombat = true }, 60000));
        Assert.True(run.Tour.Running);
        Assert.Equal(TourAct.Interact, run.Until(Away with { Distance = 2 }));
    }

    [Fact]
    public void InACutsceneTheDialogueIsNotClicked()
    {
        var run = AtTalk();
        run.Until(Away with { Distance = 2 });
        Assert.Equal(TourAct.None, run.Until(At(Shown.Talk) with { Interrupted = true }, 20000));
        Assert.Equal(TourAct.Advance, run.Until(At(Shown.Talk)));
    }

    [Fact]
    public void CombatThatLastsTooLongStopsTheTour()
    {
        var run = AtTalk();
        Assert.Equal(TourAct.None, run.Until(Away with { Distance = 2, InCombat = true }, 400000));
        Assert.Equal(TourEnd.Interrupted, run.Tour.Stopped);
    }

    [Fact]
    public void TheNpcIsTalkedToOnlyWhileTheSceneIsClear()
    {
        var run = AtTalk(TourKind.Beat, Npc(1), Npc(2));
        Assert.Equal(TourAct.None, run.Until(Away with { Distance = 2, SceneClear = false }, 15000));
        Assert.Equal((1u, Skip.NoAnswer), run.Tour.Skipped.Single());
    }

    [Fact]
    public void TheTripIsAskedForOnlyWhileTheSceneIsClearAndNotInCombat()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        Assert.Equal(TourAct.None, run.Tick(Away with { SceneClear = false }));
        Assert.Equal(TourAct.None, run.Tick(Away with { Interrupted = true }));
        Assert.Equal(TourAct.Travel, run.Tick(Away));
    }

    [Fact]
    public void ATripThatRunsOutOfTimeIsEndedByTheTour()
    {
        var run = new Run(TourKind.Beat, Npc(1), Npc(2));
        Assert.Equal(TourAct.Travel, run.Tick(Away));
        Assert.Equal(TourAct.StopTrip, run.Until(Away with { Trip = Trip.Moving, Distance = 30 }, 12 * 60_000));
        Assert.Equal((1u, Skip.TravelFailed), run.Tour.Skipped.Single());
    }

    [Fact]
    public void ASecondTripOutOfTimeStopsTheTourAndEndsTheTrip()
    {
        var run = new Run(TourKind.Beat, Npc(1), Npc(2));
        run.Tick(Away);
        run.Until(Away with { Trip = Trip.Moving, Distance = 30 }, 12 * 60_000);
        Assert.Equal(TourAct.Travel, run.Tick(Away with { Trip = Trip.Moving, Distance = 30 }));
        Assert.Equal(TourAct.StopTrip, run.Until(Away with { Trip = Trip.Moving, Distance = 30 }, 12 * 60_000));
        Assert.Equal(TourEnd.TripsFailed, run.Tour.Stopped);
    }

    [Fact]
    public void AnNpcAlreadyBeatenEndsTheTripOnTheWay()
    {
        var run = new Run(TourKind.Beat, Npc(1), Npc(2));
        run.Tick(Away);
        Assert.Equal(TourAct.StopTrip, run.Tick(Away with { Trip = Trip.Moving, Distance = 30, Beaten = true }));
        Assert.Null(run.Tour.Target);
    }

    [Fact]
    public void ClosingTheDeckWindowSkipsTheNpc()
    {
        var run = AtTalk(TourKind.Beat, Npc(1), Npc(2));
        Assert.Equal(TourAct.Challenge, run.Until(At(Shown.Request)));
        run.Until(At(Shown.Deck), 2000);
        // The next NPC stands right here in this test, so the first thing asked for is talking to it.
        Assert.Equal(TourAct.Interact, run.Until(At(Shown.None), 8000));
        Assert.Equal((1u, Skip.DeckClosed), run.Tour.Skipped.Single());
        Assert.Equal(2u, run.Tour.Target!.Id);
    }

    [Fact]
    public void ADeckWindowGoneForAMomentBeforeTheBoardIsNoCancel()
    {
        var run = AtTalk();
        run.Until(At(Shown.Request));
        // The player takes a while over the deck; the board takes a moment to open after it.
        run.Until(At(Shown.Deck), 10000);
        run.Tick(At(Shown.None));
        run.Tick(At(Shown.None));
        run.Tick(At(Shown.Board));
        Assert.Equal(TourStep.Match, run.Tour.Step);
        Assert.Empty(run.Tour.Skipped);
    }

    [Fact]
    public void ARequestThatLeadsNowhereSkipsTheNpc()
    {
        var run = AtTalk();
        Assert.Equal(TourAct.Challenge, run.Until(At(Shown.Request)));
        run.Until(At(Shown.None), 20000);
        Assert.Equal((1u, Skip.NoAnswer), run.Tour.Skipped.Single());
    }

    [Fact]
    public void AChallengeTheTourDidntAskForIsLeftToThePlayer()
    {
        var run = AtTalk();
        Assert.Equal(TourAct.None, run.Tick(At(Shown.Challenge)));
        Assert.Equal(TourEnd.Question, run.Tour.Stopped);
    }

    [Fact]
    public void AChallengeRightAfterTalkingIsAnsweredOnceAndMayLinger()
    {
        var run = AtTalk();
        Assert.Equal(TourAct.Interact, run.Until(Away with { Distance = 2 }));
        Assert.Equal(TourAct.AnswerYes, run.Until(At(Shown.Challenge)));
        // The list takes a frame or two to close: no second answer, no stop.
        Assert.Equal(TourAct.None, run.Until(At(Shown.Challenge), 500));
        Assert.True(run.Tour.Running);
    }

    [Fact]
    public void ARequestWhoseButtonsDontCarryTheGamesLabelsStopsTheTour()
    {
        var run = AtTalk();
        Assert.Equal(TourAct.None, run.Until(At(Shown.Request) with { ButtonsReady = false }, 30000));
        Assert.Equal(TourEnd.NoButton, run.Tour.Stopped);
    }

    [Fact]
    public void AResultWhoseButtonsDontCarryTheGamesLabelsStopsTheTour()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        ToMatch(run);
        Assert.Equal(TourAct.None, run.Until(At(Shown.Result) with { Outcome = 1, Beaten = true, ButtonsReady = false }, 30000));
        Assert.Equal(TourEnd.NoButton, run.Tour.Stopped);
    }

    [Fact]
    public void AfterALossWithoutMgpToSpareTheBeatTourLeavesAndStops()
    {
        var run = new Run(TourKind.Beat, Npc(1), Npc(2));
        ToMatch(run);
        Assert.Equal(TourAct.Leave, run.Until(At(Shown.Result) with { Outcome = -1, ShortOfMgp = true }));
        run.Until(At(Shown.None), 2000);
        Assert.Equal(TourEnd.NotEnoughMgp, run.Tour.Stopped);
    }
    [Fact]
    public void InCombatNoWindowIsAnswered()
    {
        var run = AtTalk();
        Assert.Equal(TourAct.None, run.Until(At(Shown.Request) with { InCombat = true }, 60000));
        Assert.True(run.Tour.Running);
        Assert.Equal(TourAct.Challenge, run.Until(At(Shown.Request)));
    }

    [Fact]
    public void ATripFailedByAnAttackIsAskedForAgainAfterTheFight()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        run.Tick(Away with { Trip = Trip.Moving, Distance = 30 });
        Assert.Equal(TourAct.None, run.Until(Away with { Trip = Trip.Failed, Distance = 30, InCombat = true }, 30000));
        Assert.Equal(TourAct.Travel, run.Tick(Away with { Trip = Trip.Failed, Distance = 30 }));
        Assert.Empty(run.Tour.Skipped);
    }

    [Fact]
    public void ARequestThatEndsInDialogueHasItClickedAwayBeforeTheNextNpc()
    {
        var run = AtTalk(TourKind.Beat, Npc(1), Npc(2));
        Assert.Equal(TourAct.Challenge, run.Until(At(Shown.Request)));
        Assert.Equal(TourAct.Advance, run.Until(At(Shown.Talk), 20000));
        Assert.Equal(1u, run.Tour.Target!.Id);
        run.Until(Away, 3000);
        Assert.Equal((1u, Skip.NoAnswer), run.Tour.Skipped.Single());
    }

    [Fact]
    public void AMenuBackOverAndOverWithoutAMatchIsLeftToThePlayer()
    {
        var run = AtTalk(TourKind.Beat, Npc(1), Npc(2));
        int picks = 0;
        // The player quits each request and the NPC's menu shows again.
        for (int i = 0; i < 10 && run.Tour.Running; i++)
        {
            if (run.Until(At(Shown.Menu), 3000) == TourAct.PickEntry) picks++;
            run.Until(At(Shown.Challenge), 2000);
            run.Until(At(Shown.Request), 2000);
        }
        Assert.Equal(Tour.TriesWithoutMatch, picks);
        Assert.Equal(TourEnd.Stuck, run.Tour.Stopped);
    }

    [Fact]
    public void WithoutMgpToSpareTheTourDoesntSetOut()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        Assert.Equal(TourAct.None, run.Tick(Away with { ShortOfMgp = true }));
        Assert.Equal(TourEnd.NotEnoughMgp, run.Tour.Stopped);
    }
    [Fact]
    public void ATripJustAskedForIsEndedWhenTheTourGivesUpBeforeItIsSeenUnderWay()
    {
        // The NPC is read only from the tick after the trip is asked for, before Provenance reports it moving.
        var short_ = new Run(TourKind.Beat, Npc(1));
        Assert.Equal(TourAct.Travel, short_.Tick(Away));
        Assert.Equal(TourAct.StopTrip, short_.Tick(Away with { ShortOfMgp = true }));
        Assert.Equal(TourEnd.NotEnoughMgp, short_.Tour.Stopped);

        var beaten = new Run(TourKind.Beat, Npc(1), Npc(2));
        Assert.Equal(TourAct.Travel, beaten.Tick(Away));
        Assert.Equal(TourAct.StopTrip, beaten.Tick(Away with { Beaten = true }));
        Assert.Null(beaten.Tour.Target);
    }

    [Fact]
    public void ATripStillUnderWayAfterAFightIsNotAskedForAgain()
    {
        var run = new Run(TourKind.Beat, Npc(1));
        run.Tick(Away);
        run.Tick(Away with { Trip = Trip.Moving, Distance = 30 });
        run.Until(Away with { Trip = Trip.Moving, Distance = 30, InCombat = true }, 5000);
        Assert.Equal(TourAct.None, run.Tick(Away with { Trip = Trip.Moving, Distance = 30 }));
    }

    [Fact]
    public void TripsFailedByAttacksAreAskedForAgainOnlyTwice()
    {
        var run = new Run(TourKind.Beat, Npc(1), Npc(2));
        run.Tick(Away);
        int travels = 0;
        for (int i = 0; i < 5 && run.Tour.Target?.Id == 1; i++)
        {
            run.Tick(Away with { Trip = Trip.Moving, Distance = 30 });
            run.Until(Away with { Trip = Trip.Failed, Distance = 30, InCombat = true }, 3000);
            if (run.Tick(Away with { Trip = Trip.Failed, Distance = 30 }) == TourAct.Travel) travels++;
        }
        Assert.Equal(2, travels);
        Assert.Equal((1u, Skip.TravelFailed), run.Tour.Skipped.Single());
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    public void AutoplayGoesBackToThePlayersChoiceWhenTheTourEndsUnlessItWentOffMeanwhile(bool before, bool atEnd, bool after)
    {
        var loan = new AutoplayLoan();
        loan.Take(before);
        Assert.True(loan.Lent);
        Assert.Equal(after, loan.GiveBack(atEnd));
        Assert.False(loan.Lent);
    }

    [Fact]
    public void ATourStartedAgainBeforeAutoplayWasGivenBackKeepsTheFirstChoice()
    {
        var loan = new AutoplayLoan();
        loan.Take(false);
        loan.Take(true);
        Assert.False(loan.GiveBack(true));
    }
}
