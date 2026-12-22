using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public class BoardTests
{
    private static Reading Table(string hand, int state = 30) => new()
    {
        State = state,
        Slots = HandTests.Hand(hand).Select((kind, i) => new Slot(i == 13 ? 13 : i, 76041 + kind)).ToArray(),
        Rivers = [[], [], [], []],
        Melds = [[], [], [], []],
    };

    [Fact]
    public void TheOwnersHandReadsOnTheirDiscardTurn()
    {
        // 1 character, circles, bamboo, two South, North, three dragons and a drawn 8 of circles.
        var turn = Board.Read(Table("1m 24688p 35s 224567z"), out var reason, out _);
        Assert.Equal(Reason.None, reason);
        Assert.NotNull(turn);
        Assert.Equal(14, turn!.Slots.Length);
        Assert.Empty(turn.Options);
    }

    [Fact]
    public void StaleCallLabelsOutsideAPopupAreNotOptions()
    {
        var turn = Board.Read(Table("1m 24688p 35s 224567z") with { Options = [Call.Pon, Call.Pass] }, out _, out _);
        Assert.Empty(turn!.Options);
        var popup = Board.Read(Table("1m 24688p 35s 224567z") with { Popup = true, Options = [Call.Riichi, Call.Pass] }, out _, out _);
        Assert.Equal([Call.Riichi, Call.Pass], popup!.Options);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(30)]
    public void ARonPassedEarlierDoesNotHoldUpTheNextOwnTurn(int state)
    {
        // Its label stays in the values. On the own turn there is no discard to win on, so it can only be the one left from before.
        var turn = Board.Read(Table("1m 24688p 35s 224567z", state) with { Options = [Call.Ron, Call.Pass] }, out var reason, out _);
        Assert.Equal(Reason.None, reason);
        Assert.Empty(turn!.Options);
        // A win drawn there still waits for its list.
        var won = Table("123m 456p 789s 111z 22z", state) with { Options = [Call.Ron, Call.Pass] };
        var plan = Decision.Choose(Board.Read(won, out _, out _)!);
        Assert.Equal(Reason.Complete, plan.Why);
        Assert.True(Board.WinMayCome(won, plan.Why));
        // The win the values name themselves is never discarded past.
        Assert.Null(Board.Read(won with { Options = [Call.Tsumo, Call.Pass] }, out reason, out _));
        Assert.Equal(Reason.NoOptions, reason);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(30)]
    public void ADrawnWinNamedForAHandThatIsNotCompleteIsALabelLeftFromBefore(int state)
    {
        var table = Table("1m 24688p 35s 224567z", state) with { Options = [Call.Tsumo, Call.Pass] };
        var turn = Board.Read(table, out var reason, out _);
        Assert.Equal(Reason.None, reason);
        Assert.Empty(turn!.Options);
        // A tile that can't be read yet may be the one that completes it: still waited for.
        var slots = table.Slots.ToArray();
        slots[^1] = slots[^1] with { Icon = 0 };
        Assert.Null(Board.Read(table with { Slots = slots }, out reason, out _));
        Assert.Equal(Reason.NoOptions, reason);
    }

    // The hand beside the called 234m, its last tile in the drawn tile's slot, and slots a call left without a face.
    private static Reading Called(string hand, int faceless = 0, int state = 6)
    {
        var slots = Table(hand, state).Slots;
        slots[^1] = slots[^1] with { Number = 13 };
        return new()
        {
            State = state,
            Slots = [.. slots, .. Enumerable.Range(slots.Length - 1, faceless).Select(i => new Slot(i, 0))],
            Melds = [[HandTests.Hand("234m")], [], [], []],
        };
    }

    [Theory]
    // Whole and not complete: the label is an old one, whatever slots the call left behind.
    [InlineData("123p 678s 55p 23s 9s", 3, nameof(Reason.None))]
    [InlineData("123p 678s 55p 23s 9s", 0, nameof(Reason.None))]
    // Whole and complete: its list is on the way.
    [InlineData("123p 678s 55p 23s 1s", 3, nameof(Reason.NoOptions))]
    // The drawn tile doesn't show yet.
    [InlineData("123p 678s 55p 23s", 0, nameof(Reason.NoOptions))]
    [InlineData("123p 678s 55p 23s", 4, nameof(Reason.NoOptions))]
    // More tiles than the hand has are no tile still to come.
    [InlineData("123p 678s 55p 23s 9s 9s", 0, nameof(Reason.HandCount))]
    [InlineData("123p 678s 55p 23s 9s 9s", 1, nameof(Reason.HandTile))]
    public void AWinTheValuesNameIsJudgedByTheWholeHand(string hand, int faceless, string why)
    {
        var table = Called(hand, faceless) with { Options = [Call.Tsumo, Call.Pass] };
        Board.Read(table, out var reason, out _);
        Assert.Equal(why, reason.ToString());
        Assert.Equal(why == nameof(Reason.NoOptions), Board.WinMayCome(table, reason));
        // Without the label nothing is waited for: a hand that is not whole says so.
        Board.Read(table with { Options = [] }, out reason, out _);
        Assert.NotEqual(Reason.NoOptions, reason);
        // An own set that can't be read leaves open whether the hand is complete.
        Assert.Null(Board.Read(table with { Melds = [[HandTests.Hand("147z")], [], [], []] }, out reason, out _));
        Assert.Equal(Reason.NoOptions, reason);
    }

    [Fact]
    public void AWinThatWasPassedIsNotWaitedForAgain()
    {
        // Its label stays in the values, and the game asks for a discard.
        var table = Called("123p 678s 55p 23s 1s") with { Options = [Call.Tsumo, Call.Pass], WinPassed = true };
        var turn = Board.Read(table, out var reason, out _);
        Assert.Equal(Reason.None, reason);
        Assert.Empty(turn!.Options);
        // The list still being up says the pass was not taken: the question stands.
        Assert.Equal([Call.Tsumo, Call.Pass], Board.Read(table with { Popup = true }, out _, out _)!.Options);
    }

    [Fact]
    public void AfterACallAWinTheValuesNameIsAnOldOneOnceATileIsRaisedToo()
    {
        var table = Called("123p 678s 55p 23s 1s") with { State = EmjState.Selecting, Options = [Call.Tsumo, Call.Pass] };
        Assert.Null(Board.Read(table, out var reason, out _));
        Assert.Equal(Reason.NoOptions, reason);
        Assert.NotNull(Board.Read(table with { AfterCall = true }, out _, out _));
    }

    [Fact]
    public void TheCallListOnScreenWinsOverLabelsLeftFromAnEarlierCall()
    {
        // A pon was passed, then the win is drawn: as many lines, other calls.
        Assert.Equal([Call.Tsumo, Call.Pass], Board.OnOffer([Call.Pon, Call.Pass], [Call.Tsumo, Call.Pass]));
        Assert.Equal([Call.Tsumo, Call.Pass], Board.OnOffer([], [Call.Tsumo, Call.Pass]));
        Assert.Equal([Call.Riichi, Call.Pass], Board.OnOffer([Call.Riichi, Call.Kan, Call.Pass], [Call.Riichi, Call.Pass]));
        // A list whose lines aren't written yet is named by the values.
        Assert.Equal([Call.Riichi, Call.Pass], Board.OnOffer([Call.Riichi, Call.Pass], [Call.Unknown, Call.Unknown]));
        Assert.Equal([Call.Unknown, Call.Pass], Board.OnOffer([], [Call.Unknown, Call.Pass]));
    }

    [Fact]
    public void ACallPromptWithoutReadableButtonsWaits()
    {
        Assert.Null(Board.Read(Table("1m 24688p 35s 224567z") with { Popup = true }, out var reason, out _));
        Assert.Equal(Reason.NoOptions, reason);
        Assert.Null(Board.Read(Table("1m 2468p 35s 224567z", 15) with { Popup = true }, out reason, out _));
        Assert.Equal(Reason.NoOptions, reason);
    }

    [Fact]
    public void ADrawnWinIsWaitedForUntilItsCallListIsUp()
    {
        const string Won = "123m 456p 789s 111z 22z";
        foreach (int state in new[] { 6, 30 })
        {
            // The hand is complete and nothing is on offer yet.
            var table = Table(Won, state);
            Assert.Equal(Reason.Complete, Decision.Choose(Board.Read(table, out _, out _)!).Why);
            Assert.True(Board.WinMayCome(table, Reason.Complete));
            // The values name the win before the list can be read.
            var named = table with { Options = [Call.Tsumo, Call.Pass] };
            Assert.Null(Board.Read(named, out var reason, out _));
            Assert.True(Board.WinMayCome(named, reason));
            // A ron belongs to another player's discard: a label left over.
            Assert.False(Board.WinMayCome(table with { Options = [Call.Ron, Call.Pass] }, Reason.NoOptions));
            // The list is up and holds no win, or can't be read: waiting brings nothing.
            Assert.False(Board.WinMayCome(table with { Popup = true, Options = [Call.Kan, Call.Pass] }, Reason.Complete));
            Assert.False(Board.WinMayCome(table with { Popup = true }, Reason.NoOptions));
            Assert.False(Board.WinMayCome(table, Reason.HandCount));
        }
        // The first turn after a call offers no win, and another player's discard has its own list.
        Assert.False(Board.WinMayCome(Table(Won, 28), Reason.Complete));
        Assert.False(Board.WinMayCome(Table(Won, 15) with { Options = [Call.Tsumo] }, Reason.NoOptions));
    }

    [Fact]
    public void AnOpponentsTurnIsWaitedOutNotAFailure()
    {
        // State 15 without the call list is every opponent's turn; the 14th slot may still hold an old or empty face.
        var table = Table("1m 2468p 35s 224567z 3s", 15);
        table.Slots[13] = table.Slots[13] with { Icon = 0 };
        Assert.Null(Board.Read(table, out var reason, out _));
        Assert.Equal(Reason.Waiting, reason);
        Assert.Null(Board.Read(table with { Options = [Call.Pon, Call.Pass] }, out reason, out _));
        Assert.Equal(Reason.Waiting, reason);
        Assert.NotNull(Board.Read(Table("1m 2468p 35s 224567z", 15) with { Popup = true, Options = [Call.Pon, Call.Pass] }, out reason, out _));
        Assert.Equal(Reason.None, reason);
    }

    [Fact]
    public void EmptySlotsLeftOverAfterACallAreSkipped()
    {
        // After a North pon the hand shows 11 tiles; the three slots the called tiles left keep no readable face.
        var table = Table("1m 2468p 35s 2256z 999m") with { Melds = [[HandTests.Hand("444z")], [], [], []] };
        for (int i = 11; i < 14; i++) table.Slots[i] = table.Slots[i] with { Icon = i == 13 ? 76040 : 0 };
        var turn = Board.Read(table, out var reason, out _);
        Assert.Equal(Reason.None, reason);
        Assert.Equal(11, turn!.Slots.Length);
        Assert.Equal(Enumerable.Range(0, 11), turn.Slots.Select(s => s.Number));

        // An unreadable tile among the real ones is still named: the count would not fit without it.
        table.Slots[4] = table.Slots[4] with { Icon = 76040 };
        Assert.Null(Board.Read(table, out reason, out int detail));
        Assert.Equal(Reason.HandTile, reason);
        Assert.Equal(4, detail);
    }

    [Fact]
    public void AnOpenTilePickerOrUnreadableTileGivesItsReason()
    {
        Assert.Null(Board.Read(Table("1m 24688p 35s 224567z") with { Picker = true }, out var reason, out _));
        Assert.Equal(Reason.Picker, reason);
        Assert.NotNull(Board.Read(Table("1m 24688p 35s 224567z") with { Picker = null }, out _, out _));
        var table = Table("1m 24688p 35s 224567z");
        table.Slots[4] = table.Slots[4] with { Icon = 76040 };
        Assert.Null(Board.Read(table, out reason, out int detail));
        Assert.Equal(Reason.HandTile, reason);
        Assert.Equal(4, detail);
        Assert.Null(Board.Read(table with { Slots = [] }, out reason, out _));
        Assert.Equal(Reason.NoHand, reason);
    }

    [Fact]
    public void TheTileCountMustMatchTheCalledSets()
    {
        Assert.Null(Board.Read(Table("1m 2468p 35s 224567z"), out var reason, out int detail));
        Assert.Equal(Reason.HandCount, reason);
        Assert.Equal(13, detail);
        var called = Table("2468p 357s 2245z") with { Melds = [[HandTests.Hand("777z")], [], [], []] };
        Assert.Equal(Reason.None, Read(called));
        var concealedKan = Table("2468p 357s 2245z") with { Melds = [[HandTests.Hand("77z")], [], [], []] };
        Assert.Equal(Reason.None, Read(concealedKan));
        var broken = Table("2468p 357s 2245z") with { Melds = [[HandTests.Hand("147z")], [], [], []] };
        Assert.Equal(Reason.OwnMeld, Read(broken));
    }

    [Fact]
    public void RiversSkipAFacelessSlotAndTakeTheFirstTileOfACrowdedOne()
    {
        Assert.Equal([5, 0, 9, 4], Board.River([[5], [0], [], [9, 10], [4]]));
        Assert.Empty(Board.River([]));
    }

    [Fact]
    public void OpponentTilesAreVisibleButNeverMoreThanTheCopiesLeft()
    {
        var table = Table("1m 24688p 35s 224567z") with
        {
            Rivers = [[[27]], [[27], [28]], [], []],
            Melds = [[], [HandTests.Hand("222z"), HandTests.Hand("123m")], [], []],
            Riichi = [false, true, false, false],
        };
        var turn = Board.Read(table, out _, out _)!;
        Assert.Equal(2, turn.Visible.Count(t => t == 28));
        Assert.Equal(2, turn.Visible.Count(t => t == 27));
        Assert.Equal([[27, 28]], turn.Threats);
        Assert.Equal([27], turn.OwnRiver);
    }

    [Fact]
    public void EachOpponentCarriesTheDealerTheirRiichiTheirBonusTilesAndValueSetsAndTheOwnTurnCountsClaimedDiscards()
    {
        var table = Table("1m 24688p 35s 224567z") with
        {
            SeatWind = 1,
            RoundWind = 0,
            // The own river had its second discard claimed.
            Rivers = [[[5], [], [6]], [[9], [10]], [], []],
            // Right: a White pon and a run with the 3 of characters. Top (North): a North pon. Left (East): an East pon.
            Melds = [[], [HandTests.Hand("555z"), HandTests.Hand("123m")], [HandTests.Hand("444z")], [HandTests.Hand("111z")]],
            Riichi = [false, true, false, false],
            Declared = [Declared.Unknown, new(1, [7]), Declared.Unknown, Declared.Unknown],
            Dora = [2],
        };
        var turn = Board.Read(table, out _, out _)!;
        Assert.Equal(3, turn.Turn);
        Assert.Equal([5, 6], turn.OwnRiver);
        var (right, top, left) = (turn.Opponents![0], turn.Opponents[1], turn.Opponents[2]);
        Assert.Equal((false, 1, 1, 1), (right.Dealer, right.RiichiAt, right.Dora, right.ValueSets));
        Assert.Equal([7], right.Passed!);
        Assert.Equal((false, -1, 0, 1), (top.Dealer, top.RiichiAt, top.Dora, top.ValueSets));
        Assert.Null(top.Passed);
        Assert.Equal((true, 1), (left.Dealer, left.ValueSets));

        // The faces shown are indicators in mode 2 (the bonus is the 4 of characters) and nothing counts in mode 0.
        Assert.Equal(0, Board.Read(table, out _, out _, doraMode: 2)!.Opponents![0].Dora);
        Assert.Equal(0, Board.Read(table, out _, out _, doraMode: 0)!.Opponents![0].Dora);

        // Without the seat wind the dealer comes from the standing, and only the round wind and dragons are value tiles.
        var unread = Board.Read(table with { SeatWind = -1, Standing = new([25000, 25000, 25000, 25000], 2) }, out _, out _)!;
        Assert.Equal([false, true, false], unread.Opponents!.Select(o => o.Dealer));
        Assert.Equal([1, 0, 1], unread.Opponents!.Select(o => o.ValueSets));
    }

    private static Reason Read(Reading table)
    {
        Board.Read(table, out var reason, out _);
        return reason;
    }
}

public class RefusalTests
{
    private static Situation Turn(string hand, params Call[] calls) => new(
        HandTests.Hand(hand).Select((kind, i) => new Slot(i, 76041 + kind)).ToArray(), [], [], [], [], calls);

    [Fact]
    public void EveryRefusalNamesItsReason()
    {
        Assert.Equal(Reason.UnknownOption, Decision.Choose(Turn("123456m 789p 45s 22z", Call.Unknown, Call.Pass)).Why);
        Assert.Equal(Reason.HandCopies, Decision.Choose(Turn("111111m 789p 45s 22z", Call.Ron)).Why);
        Assert.Equal(Reason.OddOptions, Decision.Choose(Turn("123456m 789p 45s 22z", Call.Tsumo)).Why);
        Assert.Equal(Reason.Complete, Decision.Choose(Turn("123456m 789p 345s 22z")).Why);
        Assert.Equal(Reason.None, Decision.Choose(Turn("123456m 789p 45s 22z 7z")).Why);
    }
}

public class KanFlowTests
{
    [Fact]
    public void AQuadStartsANewPromptForTheReplacementDraw()
    {
        var cycle = new PromptCycle();
        long before = cycle.Observe(6, 0);
        Assert.Equal(before, cycle.Observe(30, 0));
        long after = cycle.Observe(6, 1);
        Assert.NotEqual(before, after);
        Assert.Equal(after, cycle.Observe(30, 1));
    }

    [Fact]
    public void ATurnThatBeganWithACallStaysOneUntilItIsOver()
    {
        var cycle = new PromptCycle();
        cycle.Observe(15, 0);
        Assert.False(cycle.AfterCall);
        cycle.Observe(28, 0);
        Assert.True(cycle.AfterCall);
        // A tile is raised, and the called set shows only then. A reading without a state tells nothing.
        cycle.Observe(30, 1);
        Assert.True(cycle.AfterCall);
        cycle.Observe(-1, 1);
        Assert.True(cycle.AfterCall);
        // Another player's turn, then one of the own that begins with a drawn tile.
        cycle.Observe(15, 1);
        Assert.False(cycle.AfterCall);
        cycle.Observe(6, 1);
        cycle.Observe(30, 1);
        Assert.False(cycle.AfterCall);
    }

    [Fact]
    public void AFourthTileOnAnOwnTripletIsANewSetToo()
    {
        // The triplet becomes a quad: still one meld on the table, but a replacement tile and a new decision.
        Assert.Equal(1, PromptCycle.Sets([[9, 9, 9]]));
        Assert.Equal(2, PromptCycle.Sets([[9, 9, 9, 9]]));
        Assert.Equal(3, PromptCycle.Sets([[1, 2, 3], [9, 9, 9, 9]]));
        Assert.Equal(0, PromptCycle.Sets([]));
    }
}

public class ReviewTests
{
    [Fact]
    public void AnOpenCallPromptDoesNotRestartWhenTheNewSetAppears()
    {
        var cycle = new PromptCycle();
        long prompt = cycle.Observe(15, 0);
        Assert.Equal(prompt, cycle.Observe(15, 1));
        Assert.NotEqual(prompt, cycle.Observe(6, 1));
    }

    [Fact]
    public void EachDiscardOfAnotherPlayerIsAQuestionOfItsOwn()
    {
        // The state stays 15 from one opponent's discard to the next: a pass on the first must not use up the answer to the second.
        var cycle = new PromptCycle();
        long first = cycle.Observe(15, 0, discards: 7);
        Assert.Equal(first, cycle.Observe(15, 0, 7));
        long second = cycle.Observe(15, 0, 8);
        Assert.NotEqual(first, second);
        // A river read short for a moment, and read whole again, is the same question.
        Assert.Equal(second, cycle.Observe(15, 0, 5));
        Assert.Equal(second, cycle.Observe(15, 0, 8));
        // The own turn never restarts on a river.
        long own = cycle.Observe(6, 0, 8);
        Assert.Equal(own, cycle.Observe(6, 0, 9));
        // The next hand's rivers start short again.
        long next = cycle.Observe(15, 0, 1);
        Assert.NotEqual(next, cycle.Observe(15, 0, 2));
    }

    [Fact]
    public void AWinNamedInTheValuesWaitsForItsPromptToBeReadable()
    {
        var table = new Reading
        {
            State = 6,
            Slots = HandTests.Hand("123456m 789p 345s 22z").Select((k, i) => new Slot(i, 76041 + k)).ToArray(),
            Options = [Call.Tsumo, Call.Pass],
        };
        Assert.Null(Board.Read(table, out var reason, out _));
        Assert.Equal(Reason.NoOptions, reason);
        Assert.NotNull(Board.Read(table with { Options = [Call.Pon, Call.Pass] }, out _, out _));
    }

    [Fact]
    public void AnUnreadSeatWindGivesNoWindYakuAndNoDealer()
    {
        var hand = new Hand(Kind.Counts(HandTests.Hand("123m 456p 789s 111z 5z")), [], new int[34], SeatWind: -1, RoundWind: 1);
        Assert.False(hand.Dealer);
        Assert.False(Evaluator.Value(26, hand));
        Assert.False(Evaluator.Value(27, hand));
        Assert.True(Evaluator.Value(28, hand));
        var win = Yakus.Score(Kind.Counts(HandTests.Hand("123m 456p 789s 111z 55z")), [], new WinContext { WinTile = 31, SeatWind = -1, RoundWind = -1, Tsumo = true });
        Assert.DoesNotContain(Yaku.SeatWind, win!.Yaku);
    }
}

public class DeclarationTests
{
    // One slot per discard; an empty slot is a claimed discard.
    private static int[][] River(params int[] tiles) => tiles.Select(t => t < 0 ? Array.Empty<int>() : [t]).ToArray();

    private static readonly bool[] Nobody = new bool[4];
    private static readonly bool[] Right = [false, true, false, false];

    [Fact]
    public void TheRiichiTileAndTheTilesPassedSinceAreTheDiscardsAfterTheBadge()
    {
        var marks = new Declarations();
        marks.Update([River(1), River(2, 3), River(4), River(5)], Nobody);
        // The right seat discards its riichi tile, then the badge shows.
        marks.Update([River(1), River(2, 3, 6), River(4), River(5)], Nobody);
        var at = marks.Update([River(1), River(2, 3, 6), River(4), River(5)], Right);
        Assert.Equal(2, at[1].At);
        Assert.Empty(at[1].Passed!);
        // Everyone else discards once; the top seat's tile is claimed. The riichi seat lets one go too.
        var later = marks.Update([River(1, 7), River(2, 3, 6, 8), River(4, -1), River(5, 9)], Right);
        Assert.Equal(2, later[1].At);
        Assert.Equal([7, 9], later[1].Passed!.Order());
        Assert.Equal(-1, later[0].At);
        Assert.Null(later[0].Passed);
    }

    [Fact]
    public void ABadgeShownBeforeItsTileLandsPointsAtTheNextDiscard()
    {
        var marks = new Declarations();
        marks.Update([River(1), River(2), River(4), River(5)], Nobody);
        // The seat before discards last; the badge shows before the right seat's own tile lands.
        var early = marks.Update([River(1), River(2), River(4), River(5, 3)], Right);
        Assert.Equal(-1, early[1].At);
        var landed = marks.Update([River(1), River(2, 6), River(4), River(5, 3)], Right);
        Assert.Equal(1, landed[1].At);
        Assert.Empty(landed[1].Passed!);
    }

    [Fact]
    public void TheIndexCountsOnlyTheTilesStillInTheRiverAndAClaimedRiichiTileIsUnknown()
    {
        var marks = new Declarations();
        marks.Update([River(1), River(2, -1, 3), River(4), River(5)], Nobody);
        marks.Update([River(1), River(2, -1, 3, 6), River(4), River(5)], Nobody);
        Assert.Equal(2, marks.Update([River(1), River(2, -1, 3, 6), River(4), River(5)], Right)[1].At);
        Assert.Equal(-1, marks.Update([River(1), River(2, -1, 3, -1), River(4), River(5)], Right)[1].At);
    }

    [Fact]
    public void ANewDealSeenWithoutAResetForgetsTheLastHandsRiichi()
    {
        var marks = new Declarations();
        // The right seat declares on its first discard.
        marks.Update([River(1), [], [], []], Nobody);
        marks.Update([River(1), River(3), [], []], Nobody);
        Assert.Equal(0, marks.Update([River(1), River(3), [], []], Right)[1].At);
        marks.Update([River(1, 7), River(3, 8), River(9), River(6)], Right);
        // The next deal starts with empty rivers; the right seat declares on its second discard.
        marks.Update([[], [], [], []], Nobody);
        marks.Update([River(11), River(12), River(13), River(14)], Nobody);
        marks.Update([River(11, 15), River(12, 16), River(13), River(14)], Nobody);
        var next = marks.Update([River(11, 15), River(12, 16), River(13), River(14)], Right);
        Assert.Equal(1, next[1].At);
        Assert.Empty(next[1].Passed!);
    }

    [Fact]
    public void ARiichiAlreadyShownWhenReadingStartsStaysUnknownUntilReset()
    {
        var marks = new Declarations();
        var first = marks.Update([River(1), River(2, 3), River(4), River(5)], Right);
        Assert.Equal(-1, first[1].At);
        Assert.Null(first[1].Passed);
        Assert.Null(marks.Update([River(1, 7), River(2, 3), River(4), River(5)], Right)[1].Passed);
        marks.Reset();
        marks.Update([[], [], [], []], Nobody);
        marks.Update([[], River(2), [], []], Nobody);
        Assert.Equal(0, marks.Update([[], River(2), [], []], Right)[1].At);
    }
}
