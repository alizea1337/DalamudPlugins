using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public class StandingTests
{
    // East-only, the last hand (South deals, the player is West: dealer is seat 3 from the player).
    private static Standing Last(params int[] scores) => new(scores, Dealer: 3, Hand: 3, EastOnly: true);

    [Fact]
    public void ThePlaceCountsThePlayersAhead()
    {
        Assert.Equal(1, Last(40000, 30000, 20000, 10000).Place);
        Assert.Equal(3, Last(20000, 40000, 30000, 10000).Place);
        Assert.Equal(4, Last(5000, 40000, 30000, 25000).Place);
    }

    [Fact]
    public void ATieGoesToTheSeatThatDealtFirst()
    {
        // Hand 3 with the dealer at seat 3: the first dealer was seat 0, the player. Ties go the player's way.
        Assert.Equal(1, Last(30000, 30000, 20000, 20000).Place);
        // Hand 1 with the dealer at seat 3: the first dealer was seat 2, so seats 2 and 3 rank before the player.
        var early = new Standing([25000, 25000, 25000, 25000], Dealer: 3, Hand: 1, EastOnly: true);
        Assert.Equal(3, early.Place);
    }

    [Fact]
    public void AtTheEndOfTheMatchTheUtilityIsTheRating()
    {
        var s = Last(25000, 25000, 25000, 25000);
        Assert.Equal(30, s.Utility([40000, 30000, 20000, 10000], 0));
        Assert.Equal(10, s.Utility([30000, 40000, 20000, 10000], 0));
        Assert.Equal(-10, s.Utility([20000, 40000, 30000, 10000], 0));
        Assert.Equal(-30, s.Utility([0, 40000, 30000, 30000], 0));
    }

    [Fact]
    public void BeforeTheEndEqualScoresAreWorthNothingAndMorePointsAreWorthMore()
    {
        var s = new Standing([25000, 25000, 25000, 25000], Dealer: 0, EastOnly: true);
        // No hand number: ties count as half a place, so equal scores are worth the middle.
        Assert.Equal(0, s.Utility([25000, 25000, 25000, 25000], 3), 6);
        double ahead = s.Utility([33000, 25000, 25000, 17000], 3);
        Assert.InRange(ahead, 1, 30);
        Assert.True(s.Utility([41000, 25000, 25000, 9000], 3) > ahead);
        // The same lead counts for more with fewer hands to play.
        Assert.True(s.Utility([33000, 25000, 25000, 17000], 1) > ahead);
    }

    [Fact]
    public void TheMatchEndsAfterTheLastHandAgariyameOrAScoreBelowZero()
    {
        // East 2 of East-only, the player deals.
        var east2 = new Standing([25000, 25000, 25000, 25000], Dealer: 0, Hand: 1, EastOnly: true);
        Assert.Equal(2, east2.Left([25000, 25000, 25000, 25000], dealerKeeps: false));
        Assert.Equal(3, east2.Left([25000, 25000, 25000, 25000], dealerKeeps: true));
        Assert.Equal(0, east2.Left([50000, 25000, 25100, -100], dealerKeeps: true));
        Assert.Equal(2, east2.Left([50000, 25000, 25000, 0], dealerKeeps: false));
        // All-last: the dealer (seat 3) keeps the deal only while not first; first, the game ends there (agariyame).
        var last = new Standing([25000, 25000, 25000, 25000], Dealer: 3, Hand: 3, EastOnly: true);
        Assert.Equal(0, last.Left([30000, 25000, 25000, 20000], dealerKeeps: false));
        Assert.Equal(1, last.Left([30000, 25000, 25000, 20000], dealerKeeps: true));
        Assert.Equal(0, last.Left([20000, 25000, 25000, 30000], dealerKeeps: true));
        Assert.True(last.AllLast);
        Assert.False(east2.AllLast);
        // Without the hand number the end cannot be told: a fixed guess.
        Assert.Equal(Standing.Unknown, new Standing([25000, 25000, 25000, 25000], 0).Left([25000, 25000, 25000, 25000], false));
    }

    private static int T(string tile) => HandTests.Hand(tile)[0];

    // The player sits South (seat wind 1), so the dealer is seat 3; the last of an East-only match unless told otherwise.
    private static Situation Turn(string hand, Standing? standing, int offered = -1, Opponent[]? opponents = null, params Call[] calls)
    {
        var kinds = HandTests.Hand(hand);
        var slots = kinds.Select((kind, i) => new Slot(kinds.Length == 14 && i == 13 ? 13 : i, 76041 + kind)).ToArray();
        opponents ??= [Quiet("1z 9m 1p"), Quiet("2z 9p 1s"), Quiet("3z 9s 1m")];
        var visible = opponents.SelectMany(o => o.River).ToArray();
        return new(slots, visible, [], opponents.Where(o => o.Riichi).Select(o => o.River).ToArray(), [], calls,
            Offered: offered, Melds: [], SeatWind: 1, RoundWind: 0, Opponents: opponents, Standing: standing);
    }

    private static Opponent Quiet(string river) => new(HandTests.Hand(river), 0, false);

    private static Standing AllLast(params int[] scores) => new(scores, Dealer: 3, Hand: 3, EastOnly: true, Sticks: 0);

    [Fact]
    public void LastInTheLastHandTheWinThatLeavesItLastIsDeclined()
    {
        // Tanyao and pinfu on 6s from seat 3: 2,000 points.
        Opponent[] rivers = [Quiet("1z 9m 1p"), Quiet("2z 9p 1s"), Quiet("3z 9s 6s")];
        Situation Ron(Standing? s) => Turn("234567m 345p 45s 88p", s, T("6s"), rivers, Call.Ron, Call.Pass);
        Assert.Equal(Call.Pass, Placement.Choose(Ron(AllLast(10000, 40000, 30000, 20000))).Action);
        // The same win passes seat 3: taken.
        Assert.Equal(Call.Ron, Placement.Choose(Ron(AllLast(19000, 40000, 21000, 20000))).Action);
        // Not the last hand, no standing, or the player deals (the deal goes on): taken.
        Assert.Equal(Call.Ron, Placement.Choose(Ron(new([10000, 40000, 30000, 20000], Dealer: 3, Hand: 2, EastOnly: true))).Action);
        Assert.Equal(Call.Ron, Placement.Choose(Ron(null)).Action);
        Assert.Equal(Call.Ron, Placement.Choose(Ron(new([10000, 40000, 30000, 20000], Dealer: 0, Hand: 3, EastOnly: true))).Action);
        // The pass keeps the option list the game shows.
        var pass = Placement.Choose(Ron(AllLast(10000, 40000, 30000, 20000)));
        Assert.Equal(1, pass.Option);
    }

    [Fact]
    public void FirstInTheLastHandStaysQuietWithAHandThatWinsWithoutRiichi()
    {
        // Tanyao and pinfu waiting on 3s or 6s after the North wind goes.
        Situation Ready(Standing? s) => Turn("234567m 345p 45s 88p 4z", s, calls: [Call.Riichi, Call.Pass]);
        var quiet = Placement.Choose(Ready(AllLast(40000, 20000, 20000, 20000)));
        Assert.Equal(Call.Pass, quiet.Action);
        Assert.Equal(1, quiet.Option);
        Assert.Equal(T("4z"), Ready(null).Slots[quiet.Moves[0].Index].Tile.Kind);
        Assert.Equal(Call.Riichi, Placement.Choose(Ready(null)).Action);
        // Behind, the riichi stays.
        Assert.Equal(Call.Riichi, Placement.Choose(Ready(AllLast(20000, 40000, 20000, 20000))).Action);
    }

    [Fact]
    public void FirstInTheLastHandFoldsToASafeTileAgainstARiichiWhenNotReady()
    {
        var riichi = new Opponent(HandTests.Hand("1z 9m 4p 2z"), 0, true);
        var turn = Turn("23456m 456p 35s 799s 1m", AllLast(40000, 20000, 20000, 20000),
            opponents: [riichi, Quiet("2z 9p 1s"), Quiet("3z 9s 1m")]);
        var plan = Placement.Choose(turn);
        Assert.Equal(T("4p"), turn.Slots[plan.Moves[0].Index].Tile.Kind);
    }

    [Fact]
    public void BelowTwoThousandPointsNoRiichiUnlessAlreadyLastInTheLastHand()
    {
        Situation Ready(Standing s) => Turn("234567m 345p 45s 88p 4z", s, calls: [Call.Riichi, Call.Pass]);
        var early = new Standing([1500, 40000, 30000, 28500], Dealer: 3, Hand: 0, EastOnly: true);
        Assert.Equal(Call.Pass, Placement.Choose(Ready(early)).Action);
        Assert.Equal(Call.Riichi, Placement.Choose(Ready(AllLast(1500, 40000, 30000, 28500))).Action);
    }

    [Fact]
    public void TheTrackerCountsDealerTurnsFromTheSeatWindAndReadsSticksFromTheMissingPoints()
    {
        var track = new MatchTrack();
        track.Start(eastOnly: true);
        int?[] start = [25000, 25000, 25000, 25000];
        // East 1: the player sits South, so the dealer is seat 3.
        track.Observe(state: 2, seatWind: 1, start);
        track.Banner(0);
        var first = track.Standing()!;
        Assert.Equal(0, first.Hand);
        Assert.Equal(3, first.Dealer);
        Assert.Equal(0, first.Sticks);
        Assert.Equal(0, first.Honba);
        Assert.True(first.EastOnly);

        // A riichi: 1,000 points leave the scores for the table.
        track.Observe(15, 1, [24000, 25000, 25000, 25000]);
        Assert.Equal(1, track.Standing()!.Sticks);
        // Scores caught moving (state 27) are not taken; the last good reading stays.
        track.Observe(27, 1, [24191, 27065, 24622, 24122]);
        Assert.Equal(24000, track.Standing()!.Scores[0]);

        // The deal moves on: the player is East now. A new deal forgets the honba until its banner shows.
        track.Observe(2, 0, [20000, 33000, 23000, 24000]);
        var second = track.Standing()!;
        Assert.Equal(1, second.Hand);
        Assert.Equal(0, second.Dealer);
        Assert.Equal(0, second.Honba);
        track.Banner(1);
        Assert.Equal(1, track.Standing()!.Honba);
        // A repeat deal keeps the hand number.
        track.Observe(15, 0, [20000, 33000, 23000, 24000]);
        track.Observe(2, 0, [20000, 33000, 23000, 24000]);
        Assert.Equal(1, track.Standing()!.Hand);
    }

    [Fact]
    public void TheTrackerGivesNoStandingWhenTheStartWasMissedOrTheLengthIsUnknown()
    {
        var late = new MatchTrack();
        late.Start(eastOnly: true);
        // First seen mid-match: the hand number cannot be told.
        late.Observe(15, 1, [30000, 20000, 25000, 25000]);
        Assert.Null(late.Standing());

        var unknown = new MatchTrack();
        unknown.Start(eastOnly: null);
        unknown.Observe(2, 1, [25000, 25000, 25000, 25000]);
        Assert.Null(unknown.Standing());
        unknown.Length(eastOnly: false);
        Assert.False(unknown.Standing()!.EastOnly);

        var unread = new MatchTrack();
        unread.Start(eastOnly: true);
        unread.Observe(2, -1, [25000, 25000, null, 25000]);
        Assert.Null(unread.Standing());
    }

    [Fact]
    public void ADeclinedSelfDrawnWinDiscardsTheDrawnTile()
    {
        // Tanyao, pinfu and tsumo, drawn 6s: not enough to leave last place even with one han more.
        var standing = AllLast(5000, 40000, 35000, 20000);
        var turn = Turn("234567m 345p 45s 88p 6s", standing, calls: [Call.Tsumo, Call.Pass]);
        var plan = Placement.Choose(turn);
        Assert.Equal(Call.Pass, plan.Action);
        Assert.Equal(1, plan.Option);
        Assert.Equal(13, turn.Slots[plan.Moves[0].Index].Number);
        // After the pass the game asks for the discard with the complete hand and no options: the drawn tile goes.
        var after = Turn("234567m 345p 45s 88p 6s", standing);
        var discard = Placement.Choose(after);
        Assert.Equal(Call.Discard, discard.Action);
        Assert.Equal(13, after.Slots[discard.Moves[0].Index].Number);
        // Without the standing the engine still hands such a hand to the player.
        Assert.Equal(Call.Manual, Placement.Choose(Turn("234567m 345p 45s 88p 6s", null)).Action);
    }

    [Theory]
    // Last with the win, first with it, no standing to go by.
    [InlineData(5000, 20000, true, false)]
    [InlineData(19000, 20000, true, true)]
    [InlineData(0, 0, true, true)]
    // No line to pass it with.
    [InlineData(5000, 20000, false, true)]
    public void AWinThatComesOnOfferLateReplacesADiscardOnlyWhenItIsTaken(int own, int dealer, bool pass, bool taken)
    {
        var standing = own == 0 ? null : AllLast(own, 40000, 60000 - own - dealer, dealer);
        var turn = Turn("234567m 345p 45s 88p 6s", standing, calls: pass ? [Call.Tsumo, Call.Pass] : [Call.Tsumo]);
        Assert.Equal(taken, Placement.TakesWin(turn));
        Assert.Equal(taken, Placement.Choose(turn).Action == Call.Tsumo);
        Assert.False(Placement.TakesWin(turn with { Options = [] }));
        Assert.False(Placement.TakesWin(turn with { Options = [Call.Riichi, Call.Pass] }));
        // Its other line can't be read yet: still no discard past it.
        Assert.True(Placement.TakesWin(turn with { Options = [Call.Tsumo, Call.Unknown] }));
    }

    // The own hand beside its sets, the last tile drawn or, after a pon or a chi, none; the seat wind is not read.
    private static Reading Complete(string hand, string sets, int state, bool drawn, int each = 0)
    {
        var kinds = HandTests.Hand(hand);
        int[][] melds = sets.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(HandTests.Hand).ToArray();
        int[] left = Enumerable.Repeat(4, 34).ToArray();
        foreach (int k in kinds.Concat(melds.SelectMany(m => m))) left[k]--;
        var gone = Enumerable.Range(0, 34).SelectMany(k => Enumerable.Repeat(new[] { k }, left[k])).ToArray();
        return new()
        {
            State = state,
            AfterCall = state == EmjState.AfterCall,
            Slots = kinds.Select((k, i) => new Slot(drawn && i == kinds.Length - 1 ? 13 : i, 76041 + k)).ToArray(),
            Melds = [melds, [], [], []],
            Rivers = Enumerable.Range(0, 4).Select(seat => gone[(seat * each)..((seat + 1) * each)]).ToArray(),
            SeatWind = -1,
        };
    }

    [Theory]
    // Open and without a yaku: played on, but only once the turn is closing, as the scorer may miss one the game knows.
    [InlineData("567p 678s 55p 23s 1s", "234m", 6, true, 0, false, true)]
    [InlineData("567p 678s 55p 23s 1s", "234m", 30, true, 15, false, true)]
    // All simples; dragons; a closed hand, which wins on any own draw, a closed quad included.
    [InlineData("567p 678s 55p 23s 4s", "234m", 6, true, 0, false, false)]
    [InlineData("567p 678s 55p 23s 1s", "777z", 6, true, 0, false, false)]
    [InlineData("123m 567p 678s 55p 23s 1s", "", 6, true, 0, false, false)]
    [InlineData("567p 678s 55p 23s 1s", "99m", 6, true, 0, false, false)]
    // Winds count for a seat or a round that may not have been read.
    [InlineData("567p 222z 55p 23s 1s", "234m", 6, true, 0, false, false)]
    [InlineData("567p 55p 23s 1s", "234m 444z", 6, true, 0, false, false)]
    // The tile drawn after a quad is a yaku by itself, and so is the last tile of the wall.
    [InlineData("567p 55p 23s 1s", "234m 99m", 6, true, 0, false, false)]
    [InlineData("567p 55p 23s 1s", "234m 9999m", 6, true, 0, false, false)]
    [InlineData("567p 678s 55p 23s 1s", "234m", 6, true, 16, false, false)]
    [InlineData("567p 678s 55p 23s 1s", "234m", 6, true, 17, false, false)]
    // After a pon or a chi nothing was drawn to win on. A drawn tile there may be a quad's.
    [InlineData("567p 678s 55p 23s 1s", "234m", 28, false, 0, true, true)]
    [InlineData("567p 678s 55p 23s 1s", "234m", 28, true, 0, false, false)]
    [InlineData("567p 55p 23s 1s", "234m 9999m", 28, false, 0, false, false)]
    public void ACompleteHandIsPlayedOnOnlyWhenNoWinCanBeLeft(string hand, string sets, int state, bool drawn, int each, bool atOnce, bool closing)
    {
        var table = Complete(hand, sets, state, drawn, each);
        var turn = Board.Read(table, out _, out _)!;
        Assert.Equal(Reason.Complete, Placement.Choose(turn).Why);
        Assert.Equal(atOnce, Placement.NoWin(turn, table, closing: false));
        Assert.Equal(closing, Placement.NoWin(turn, table, closing: true));
    }

    [Theory]
    // The turn's own list was read whole and names no win: with the scorer finding none either, that is enough. Everything that
    // keeps such a hand while the turn is closing keeps it here as well.
    [InlineData("567p 678s 55p 78m 9m", "999m", 0, true)]
    [InlineData("567p 678s 55p 23s 4s", "222m", 0, false)]
    [InlineData("567p 222z 55p 23s 1s", "999m", 0, false)]
    [InlineData("567p 55p 78m 9m", "999m 2222s", 0, false)]
    [InlineData("567p 678s 55p 78m 9m", "999m", 16, false)]
    [InlineData("123m 567p 678s 55p 78m 9m", "", 0, false)]
    public void ACompleteHandIsPlayedOnAtOnceWhenItsOwnListOffersNoWin(string hand, string sets, int each, bool playedOn)
    {
        var table = Complete(hand, sets, 6, drawn: true, each) with { Popup = true, Options = [Call.Kan, Call.Pass] };
        var turn = Board.Read(table, out _, out _)!;
        Assert.False(Placement.NoWin(turn, table, closing: false));
        Assert.Equal(Reason.Complete, Placement.Choose(turn).Why);
        Assert.Equal(playedOn, Placement.NoWin(turn, table with { Winless = true }, closing: false));
        if (!playedOn) return;
        var plan = Placement.Choose(turn with { NoWin = true });
        Assert.Contains(plan.Action, new[] { Call.Kan, Call.Pass });
        Assert.NotEmpty(plan.Moves);
        Assert.Contains(Lookahead.Think(turn with { NoWin = true }, plan, new Limits(Rounds: 16))!.Choice.Action, new[] { Call.Kan, Call.Pass });
        // The list passed and gone, the discard follows.
        Assert.Equal(Call.Discard, Placement.Choose(turn with { NoWin = true, Options = [] }).Action);
        // The win's line, should it come after all.
        Assert.Equal(Call.Tsumo, Placement.Choose(turn with { NoWin = true, Options = [Call.Kan, Call.Tsumo, Call.Pass] }).Action);
    }

    [Theory]
    // Nothing was drawn to win on, and a tile raised since changes nothing about that.
    [InlineData("567p 678s 55p 23s 1s", "234m", false, true)]
    [InlineData("567p 678s 55p 23s 4s", "234m", false, true)]
    // A drawn tile there may be a quad's.
    [InlineData("567p 678s 55p 23s 1s", "234m", true, false)]
    [InlineData("567p 55p 23s 1s", "234m 9999m", false, false)]
    public void AfterACallACompleteHandIsPlayedOnOnceATileIsRaisedToo(string hand, string sets, bool drawn, bool playedOn)
    {
        var table = Complete(hand, sets, EmjState.Selecting, drawn);
        Assert.False(Placement.NoWin(Board.Read(table, out _, out _)!, table, closing: false));
        table = table with { AfterCall = true };
        Assert.Equal(playedOn, Placement.NoWin(Board.Read(table, out _, out _)!, table, closing: false));
    }

    [Theory]
    [InlineData("567p 678s 55p 23s 1s", "234m")]
    [InlineData("567p 678s 55p 23s 4s", "234m")]
    [InlineData("567p 55p 23s 1s", "234m 9999m")]
    [InlineData("123m 567p 678s 55p 23s 1s", "")]
    public void AfterAPassedWinTheHandIsPlayedOnAtOnce(string hand, string sets)
    {
        var table = Complete(hand, sets, 6, drawn: true) with { WinPassed = true };
        Assert.True(Placement.NoWin(Board.Read(table, out _, out _)!, table, closing: false));
    }

    [Fact]
    public void AHandThatIsNotCompleteHasNoWinToRuleOut()
    {
        // Its reading stays the same one when a highlight takes the game from 28 on to 30: the look-ahead must not start again.
        var table = Complete("567p 678s 55p 23s 9s", "234m", 28, drawn: false);
        Assert.False(Placement.NoWin(Board.Read(table, out _, out _)!, table, closing: true));
    }

    [Theory]
    [InlineData(6, true)]
    [InlineData(28, false)]
    public void AHandWithNoWinLeftIsDiscardedFromLikeAnyOtherAndTheWinIsStillTaken(int state, bool drawn)
    {
        var turn = Board.Read(Complete("567p 678s 55p 23s 1s", "234m", state, drawn), out _, out _)! with { NoWin = true };
        var plan = Placement.Choose(turn);
        Assert.Equal(Call.Discard, plan.Action);
        Assert.Equal("1s", $"{turn.Slots[plan.Moves[0].Index].Tile}");
        // The look-ahead can compare its discards too.
        var look = Lookahead.Think(turn, plan, new Limits(Rounds: 16));
        Assert.True(look is { Rounds: 16, Tallies.Length: > 1, Choice.Action: Call.Discard });
        // The win's list, should it come after all.
        Assert.Equal(Call.Tsumo, Placement.Choose(turn with { Options = [Call.Tsumo, Call.Pass] }).Action);
    }

    [Fact]
    public void AWinOneHanShortOfClimbingIsStillTaken()
    {
        // 2,000 points by ron leave the player last; 3,900 (one han more, a red five or a last-tile han missed) would
        // pass seat 3. Not certain enough to pass the win.
        Opponent[] rivers = [Quiet("1z 9m 1p"), Quiet("2z 9p 1s"), Quiet("3z 9s 6s")];
        var ron = Turn("234567m 345p 45s 88p", AllLast(12000, 40000, 30000, 18000), T("6s"), rivers, Call.Ron, Call.Pass);
        Assert.Equal(Call.Ron, Placement.Choose(ron).Action);
    }
}
