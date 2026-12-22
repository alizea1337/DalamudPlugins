using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public class DecisionTests
{
    [Fact]
    public void DeclareRiichiThenKeepTheChosenDiscardAndRespectLockedHands()
    {
        var turn = Turn("123456m 789p 45s 7z 22z", Call.Riichi, Call.Pass);
        var plan = Decision.Choose(turn);
        Assert.Equal(Call.Riichi, plan.Action);
        Assert.Equal(11, plan.Moves[0].Index);
        Assert.Equal(13, Decision.Choose(turn with { Locked = true, Options = [] }).Moves[0].Index);
        turn.Slots[11] = turn.Slots[11] with { Enabled = false };
        Assert.DoesNotContain(Decision.Choose(turn with { Options = [] }).Moves, m => m.Index == 11);
        Assert.Equal(Call.Manual, Decision.Choose(turn with { Options = [], Slots = turn.Slots[..13] }).Action);
    }

    [Fact]
    public void TakeADragonTripletThatImprovesTheHandButPassAnUnclearCall()
    {
        var turn = Turn("123m 789p 45s 22z 55z 7z", Call.Pon, Call.Pass);
        Assert.Equal(Call.Pass, Decision.Choose(turn).Action);
        Assert.Equal(Call.Pon, Decision.Choose(turn with { Offered = 31 }).Action);
        Assert.Equal(Call.Pass, Decision.Choose(turn with { Offered = 28 }).Action);
        Assert.Equal(Call.Pass, Decision.Choose(turn with { Offered = 31, Threats = [[1]] }).Action);
    }

    [Fact]
    public void SameHandCanHaveDifferentWaitsAfterAVisibleDiscard()
    {
        var turn = Turn("123456m 789p 45s 7z 22z");
        Assert.Equal(turn.Key(), (turn with { Slots = turn.Slots.ToArray() }).Key());
        Assert.NotEqual(turn.Key(), (turn with { Visible = [21] }).Key());
        Assert.NotEqual(turn.Key(), (turn with { Options = [Call.Pass] }).Key());
        Assert.NotEqual(turn.Key(), (turn with { NoWin = true }).Key());
        Assert.NotEqual(turn.Key(), (turn with { Slots = turn.Slots.Reverse().ToArray() }).Key());
    }

    [Fact]
    public void TheSameTableGivesTheSameKeysAndEveryFactTheEngineUsesChangesThem()
    {
        static Situation Table() => Turn("123456m 789p 45s 7z 22z") with
        {
            Opponents = [new([1, 2, 3], 0, true, Dealer: true, RiichiAt: 1, Passed: [9, 10], Dora: 1, ValueSets: 0),
                new([4, 5], 1, false, ValueSets: 1), new([6], 0, false)],
            Standing = new([25000, 24000, 26000, 25000], 2, Hand: 3, EastOnly: true, Honba: 1, Sticks: 1),
            Turn = 7,
        };
        var a = Table();
        var b = Table();
        Assert.Equal(a.Key(), b.Key());
        Assert.Equal(a.Seed(), b.Seed());

        Opponent First(Situation s) => s.Opponents![0];
        Situation With(Opponent first) => a with { Opponents = [first, .. a.Opponents![1..]] };
        Situation[] changed =
        [
            With(First(a) with { Dealer = false }),
            With(First(a) with { RiichiAt = 2 }),
            With(First(a) with { Passed = [9] }),
            With(First(a) with { Passed = null }),
            With(First(a) with { Dora = 2 }),
            With(First(a) with { ValueSets = 1 }),
            a with { Standing = a.Standing! with { Scores = [25000, 25000, 25000, 25000] } },
            a with { Standing = a.Standing! with { Dealer = 1 } },
            a with { Standing = a.Standing! with { Hand = null } },
            a with { Standing = a.Standing! with { EastOnly = false } },
            a with { Standing = a.Standing! with { Honba = 0 } },
            a with { Standing = a.Standing! with { Sticks = null } },
            a with { Standing = null },
            a with { Turn = 8 },
        ];
        foreach (var other in changed)
        {
            Assert.NotEqual(a.Key(), other.Key());
            Assert.NotEqual(a.Seed(), other.Seed());
        }
    }

    [Fact]
    public void FreshDiscardRequiresExactlyOneNewOpponentTile()
    {
        var river = new Rivers();
        Assert.Equal(-1, river.Update([[], [2], [], []], 0, asking: false));
        Assert.Equal(31, river.Update([[], [2,31], [], []], 200, asking: false));
        Assert.Equal(31, river.Update([[], [2,31], [], []], 600, asking: false));
        Assert.Equal(-1, river.Update([[], [2,31], [], []], 5000, asking: false));
        Assert.Equal(-1, river.Update([[], [2,31,9], [3], []], 5200, asking: false));
        Assert.Equal(-1, river.Update([[3], [2,31,9], [3], []], 5500, asking: false));
    }

    [Fact]
    public void ATileOnOfferStaysOnOfferForAsLongAsTheGameAsks()
    {
        // The look-ahead can think for longer than an offer is remembered: while the game still asks, the tile must not be
        // forgotten, or a planned call turns into a pass.
        var river = new Rivers();
        river.Update([[], [2], [], []], 0, asking: false);
        Assert.Equal(31, river.Update([[], [2,31], [], []], 200, asking: false));
        Assert.Equal(31, river.Update([[], [2,31], [], []], 1000, asking: true));
        for (long now = 1100; now <= 9000; now += 100) Assert.Equal(31, river.Update([[], [2,31], [], []], now, asking: true));
        // The list may flicker away for a moment; once it is gone for good, the offer runs out as it always did.
        Assert.Equal(31, river.Update([[], [2,31], [], []], 9100, asking: false));
        Assert.Equal(-1, river.Update([[], [2,31], [], []], 12100, asking: false));
        Assert.Equal(-1, river.Update([[], [2,31], [], []], 12200, asking: true));
        // An offer already too old when the game asks was not for this prompt.
        Assert.Equal(9, river.Update([[], [2,31], [9], []], 13000, asking: false));
        Assert.Equal(-1, river.Update([[], [2,31], [9], []], 17000, asking: true));
        // Rivers that change while the game asks are read anew.
        Assert.Equal(4, river.Update([[], [2,31,4], [9], []], 18000, asking: true));
        Assert.Equal(-1, river.Update([[], [2,31,4,5], [9,6], []], 18100, asking: true));
    }

    [Fact]
    public void ExpiringOfferCannotRearmTheSamePrompt()
    {
        var turn = Turn("123m 789p 45s 22z 55z 7z", Call.Pon, Call.Pass) with { Offered = 31 };
        var gate = new TableUI.Logic.TurnGate();
        var cycle = new PromptCycle();
        long prompt = cycle.Observe(15) * 2;
        Assert.True(gate.Begin(prompt));
        Assert.False(gate.Take(prompt, 0, true, turn.Key()));
        Assert.True(gate.Take(prompt, 500, true, turn.Key()));
        var expired = turn with { Offered = -1 };
        Assert.True(gate.Begin(cycle.Observe(15) * 2));
        Assert.False(gate.Take(prompt, 3500, true, expired.Key()));
        Assert.False(gate.Take(prompt, 4100, true, expired.Key()));
        Assert.True(gate.Stalled(4100));
    }

    [Fact]
    public void DeclarationRequiresTheOriginalTileEvenIfTheBadgeAppearsEarly()
    {
        var hand = Turn("123456m 789p 45s 7z 22z");
        var tile = hand.Slots[11];
        var after = hand with { Locked = true, DeclaredSlot = tile.Number };
        after.Slots[0] = after.Slots[0] with { Enabled = false };
        Assert.Equal(11, Decision.Choose(after).Moves[0].Index);
        after.Slots[11] = tile with { Enabled = false };
        Assert.Equal(Call.Manual, Decision.Choose(after).Action);
    }

    [Fact]
    public void RefuseGappedOptionsOrContradictoryHandsBeforeActing()
    {
        Assert.Equal(Call.Manual, Decision.Choose(Turn("123456m 789p 45s 22z", Call.Pass, Call.Unknown, Call.Ron)).Action);
        Assert.Equal(Call.Manual, Decision.Choose(Turn("111111m 789p 45s 22z", Call.Ron)).Action);
        Assert.Equal(Call.Manual, Decision.Choose(Turn("123456m 789p 45s 22z", Call.Tsumo)).Action);
        Assert.Equal(Call.Manual, Decision.Choose(Turn("123456m 789p 45s 22z", Call.Pass, Call.Pass)).Action);
    }

    [Fact]
    public void SamePopupIgnoresRiverFlickerButASeparatePopupIsANewChoice()
    {
        var cycle = new PromptCycle();
        var first = cycle.Observe(15);
        Assert.Equal(first, cycle.Observe(15));
        cycle.Observe(3);
        Assert.NotEqual(first, cycle.Observe(15));
        Assert.Equal(cycle.Observe(6), cycle.Observe(30));
    }

    [Fact]
    public void CompleteHandWithoutAnOfferNeedsThePlayer()
    {
        var complete = Turn("123456m 789p 345s 22z");
        Assert.Equal(Call.Manual, Decision.Choose(complete).Action);
    }

    [Fact]
    public void ChiThatMakesTheHandReadyIsTakenOnlyWithAYaku()
    {
        Meld[] white = [new(MeldKind.Pon, 31)];
        var hand = Turn("123m 78p 45s 22z 7z", Call.Chi, Call.Pass) with { Offered = 20, Melds = white };
        Assert.Equal(Call.Chi, Decision.Choose(hand).Action);
        Assert.Equal(20, Decision.Choose(hand).Low);
        var noYaku = Turn("123m 789m 78p 45s 22z 7z", Call.Chi, Call.Pass) with { Offered = 20 };
        Assert.Equal(Call.Pass, Decision.Choose(noYaku).Action);
    }

    [Fact]
    public void ChiPicksTheSequenceThatLeavesTheBestHand()
    {
        Meld[] white = [new(MeldKind.Pon, 31)];
        var turn = Turn("123m 24s 56s 22z 7z", Call.Chi, Call.Pass) with { Offered = 20, Melds = white };
        var plan = Decision.Choose(turn);
        Assert.Equal(Call.Chi, plan.Action);
        Assert.Equal(19, plan.Low);
    }

    [Fact]
    public void RonIsTakenUnlessTheOwnRiverHoldsAWait()
    {
        var turn = Turn("123456m 789p 45s 22z", Call.Ron, Call.Pass) with { Offered = 23 };
        Assert.Equal(Call.Ron, Decision.Choose(turn).Action);
        Assert.Equal(Call.Pass, Decision.Choose(turn with { OwnRiver = HandTests.Hand("3s") }).Action);
    }

    [Fact]
    public void AnOpenQuadIsTakenWhenItKeepsTheReadyHandAndItsValue()
    {
        var turn = Turn("123m 456p 5s 777z", Call.Pon, Call.Kan, Call.Pass) with { Offered = 33, Melds = [new(MeldKind.Pon, 27)] };
        var plan = Decision.Choose(turn);
        Assert.Equal(Call.Kan, plan.Action);
        Assert.Equal(1, plan.Option);
        // A closed ready hand loses riichi by opening: neither pon nor kan.
        var closed = Turn("123m 789p 45s 555z 22z", Call.Pon, Call.Kan, Call.Pass) with { Offered = 31 };
        Assert.Equal(Call.Pass, Decision.Choose(closed).Action);
    }

    [Fact]
    public void AddedQuadOntoTheOwnPonCostsNothingAndWaitsForSafety()
    {
        var turn = Turn("123m 789p 45s 22z 5z", Call.Kan, Call.Pass) with { Melds = [new(MeldKind.Pon, 31)] };
        Assert.Equal(Call.Kan, Decision.Choose(turn).Action);
        Assert.Equal(Call.Pass, Decision.Choose(turn with { Threats = [[1]] }).Action);
        Assert.Equal(Call.Kan, Decision.Choose(turn with { Threats = [[31]] }).Action);
    }

    [Fact]
    public void AfterRiichiAQuadIsTakenOnlyWithTheDrawnTileAndUnchangedWaits()
    {
        var kinds = HandTests.Hand("111m 789p 456s 22z 45m 1m");
        var slots = kinds.Select((k, i) => new Slot(i == kinds.Length - 1 ? 13 : i, 76041 + k)).ToArray();
        var turn = new Situation(slots, [], [], [], [], [Call.Kan, Call.Pass], Locked: true);
        Assert.Equal(Call.Kan, Decision.Choose(turn).Action);
        var other = HandTests.Hand("1111m 789p 456s 2z 45m 2z");
        var drawnPair = new Situation(other.Select((k, i) => new Slot(i == other.Length - 1 ? 13 : i, 76041 + k)).ToArray(),
            [], [], [], [], [Call.Kan, Call.Pass], Locked: true);
        Assert.Equal(Call.Pass, Decision.Choose(drawnPair).Action);
    }

    [Fact]
    public void TakesOneConcealedKanWithoutBreakingTheReadyHand()
    {
        var turn = Turn("1111m 789p 456s 22z 45m", Call.Kan, Call.Pass);
        Assert.Equal(Call.Kan, Decision.Choose(turn).Action);
        Assert.Equal(Call.Pass, Decision.Choose(turn with { Threats = [[1]] }).Action);
    }

    [Fact]
    public void TraditionalIndicatorIsTheLastCopyAndCannotBeDrawn()
    {
        var hand = Turn("123456m 789p 45s 22z 7z") with
            { Visible = HandTests.Hand("333s"), Bonus = HandTests.Hand("3s") };
        var traditional = hand.ResolveDora(2);
        Assert.Equal(HandTests.Hand("4s"), traditional.Bonus);
        Assert.Equal(HandTests.Hand("3333s"), traditional.Visible);
        var move = Decision.Choose(traditional).Moves[0];
        Assert.Equal(4, move.Copies);
        Assert.Equal(HandTests.Hand("6s"), move.Improving);
        Assert.Equal(5, Decision.Choose(hand.ResolveDora(0)).Moves[0].Copies);
        Assert.Equal(HandTests.Hand("3s"), hand.ResolveDora(1).Bonus);
    }

    [Fact]
    public void EveryCheckedOrLiftedButtonIsRaised()
    {
        Assert.Empty(Selection.Raised([(0, false, 50), (13, false, 50)]));
        Assert.Equal([13], Selection.Raised([(0, false, 50), (13, true, 50)]));
        Assert.Equal([13], Selection.Raised([(0, false, 50), (13, false, 42)]));
        Assert.Equal([0, 13], Selection.Raised([(0, true, 50), (13, false, 42)]));
    }

    [Fact]
    public void TheLogSaysHowEachSlotIsRaisedAsTheAdviceReadsIt()
    {
        Assert.Equal("none", Selection.Describe([(0, false, 50), (13, false, 48)]));
        Assert.Equal("slot 13 lifted", Selection.Describe([(0, false, 50), (13, false, 42)]));
        // The same raise a frame later, higher up, is the same text.
        Assert.Equal("slot 13 lifted", Selection.Describe([(0, false, 50), (13, false, 38)]));
        Assert.Equal("slot 0 checked; slot 13 checked and lifted", Selection.Describe([(0, true, 50), (13, true, 42)]));
    }

    [Fact]
    public void ALineIsLoggedOncePerPromptAndOnlySoManyOfThem()
    {
        var log = new PromptLog<(int, string)>(2);
        Assert.True(log.First(8, (6, "slot 13 lifted")));
        Assert.False(log.First(8, (6, "slot 13 lifted")));
        // The same raise in another state is new: that move is what the line is for.
        Assert.True(log.First(8, (30, "slot 13 lifted")));
        Assert.False(log.First(8, (30, "slot 4 lifted")));
        Assert.True(log.First(12, (6, "slot 13 lifted")));
    }

    [Fact]
    public void ADecisionThatGoesBackToAnEarlierOneIsToldAgain()
    {
        var log = new PromptLog<string>(3);
        Assert.False(log.Told(8));
        Assert.True(log.Changed(8, "discard 1s"));
        Assert.True(log.Told(8));
        Assert.False(log.Changed(8, "discard 1s"));
        Assert.True(log.Changed(8, "discard 9p"));
        Assert.True(log.Changed(8, "discard 1s"));
        // Three are enough for one prompt.
        Assert.False(log.Changed(8, "discard 9p"));
        Assert.False(log.Told(12));
        Assert.True(log.Changed(12, "discard 1s"));
    }

    [Fact]
    public void IdenticalPassButtonCannotMaskAChangedWinOffer()
    {
        var turn = Turn("123m 789p 45s 22z 55z 7z", Call.Pon, Call.Pass);
        var plan = Decision.Choose(turn);
        Assert.True(plan.Matches(turn, [Call.Pon, Call.Pass]));
        Assert.False(plan.Matches(turn, [Call.Ron, Call.Pass]));
        Assert.False(plan.Matches(turn, [Call.Pon, Call.Pass, Call.Kan]));
        Assert.False(plan.Matches(turn, [Call.Pass, Call.Pon]));
    }

    private static Situation Turn(string hand, params Call[] calls) => new(
        HandTests.Hand(hand).Select((kind, i) => new Slot(i, 76041 + kind)).ToArray(),
        [], [], [], [], calls);

    [Fact]
    public void WinBeforeAnythingElseAndKeepOriginalButtonIndex()
    {
        var turn = Turn("123456m 789p 45s 22z", Call.Chi, Call.Ron, Call.Pass);
        var plan = Decision.Choose(turn);
        Assert.Equal(Call.Ron, plan.Action);
        Assert.Equal(1, plan.Option);
        Assert.Empty(plan.Moves);
        Assert.Equal(Call.Manual, Decision.Choose(turn with { Options = [Call.Unknown, Call.Pass] }).Action);
    }
}
