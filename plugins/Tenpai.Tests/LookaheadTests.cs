using System.Diagnostics;
using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public class LookaheadTests
{
    private static int T(string tile) => HandTests.Hand(tile)[0];

    // A closed hand; on the own turn the last tile is the drawn one (slot 13).
    private static Situation Turn(string hand, Opponent[]? opponents = null, int offered = -1, params Call[] calls)
    {
        var kinds = HandTests.Hand(hand);
        var slots = kinds.Select((kind, i) => new Slot(kinds.Length == 14 && i == 13 ? 13 : i, 76041 + kind)).ToArray();
        opponents ??= [Quiet("1z 9m 1p"), Quiet("2z 9p 1s"), Quiet("3z 9s 1m")];
        var visible = opponents.SelectMany(o => o.River).ToArray();
        return new(slots, visible, [], opponents.Where(o => o.Riichi).Select(o => o.River).ToArray(), [], calls,
            Offered: offered, Melds: [], SeatWind: 1, RoundWind: 0, Opponents: opponents);
    }

    private static Opponent Quiet(string river) => new(HandTests.Hand(river), 0, false);

    [Fact]
    public void AWinOnOfferIsTakenWithoutSearching()
    {
        var tsumo = Turn("123456m 789p 456s 22z", calls: [Call.Tsumo, Call.Pass]);
        var look = Lookahead.Think(tsumo, Decision.Choose(tsumo), new Limits(Rounds: 64));
        Assert.Equal(Call.Tsumo, look.Choice.Action);
        Assert.True(look.Done);

        var ron = Turn("123456m 789p 45s 22z", offered: T("6s"), calls: [Call.Chi, Call.Ron, Call.Pass]);
        Assert.Equal(Call.Ron, Lookahead.Think(ron, Decision.Choose(ron), new Limits(Rounds: 64)).Choice.Action);
    }

    [Fact]
    public void ADangerousDiscardIntoARiichiLosesToASafeOne()
    {
        // Far from ready. The red dragon is in the riichi player's river; the 5 of circles is live with no suji.
        var riichi = new Opponent(HandTests.Hand("7z 1m 9p 1s 9s 1z"), 0, true);
        var turn = Turn("2468m 2457p 357s 66z 7z", [riichi, Quiet("2z 9m 1p 3z"), Quiet("4z 9s 1m 2z")]);
        Candidate safe = new(Call.Discard, T("7z")), live = new(Call.Discard, T("5p"));
        var tallies = Lookahead.Evaluate(turn, [live, safe], new Limits(Rounds: 384, Threads: 2), 12345);
        var s = tallies.Single(t => t.Move == safe);
        var d = tallies.Single(t => t.Move == live);
        Assert.True(d.DealIn > s.DealIn, $"deal-in live {d.DealIn:P1}, safe {s.DealIn:P1}");
        Assert.True(s.Points > d.Points, $"points live {d.Points:F0}, safe {s.Points:F0}");
    }

    [Fact]
    public void TheSameTableAndSeedGiveTheSameAnswer()
    {
        var a = Turn("1237m 456p 2389s 55z 1m");
        var b = Turn("1237m 456p 2389s 55z 1m");
        Assert.Equal(a.Seed(), b.Seed());
        Assert.NotEqual(a.Seed(), Turn("1237m 456p 2389s 55z 2m").Seed());
        var limits = new Limits(Rounds: 64, Threads: 3);
        var first = Lookahead.Think(a, Decision.Choose(a), limits);
        var second = Lookahead.Think(b, Decision.Choose(b), limits);
        Assert.Equal(64, first.Rounds);
        Assert.Equal(first.Tallies.Select(t => (t.Move, t.Points, t.Win, t.DealIn)), second.Tallies.Select(t => (t.Move, t.Points, t.Win, t.DealIn)));
        Assert.Equal((first.Choice.Action, first.Choice.Moves[0].Index), (second.Choice.Action, second.Choice.Moves[0].Index));
    }

    [Fact]
    public void TheTimeBudgetIsKept()
    {
        var turn = Turn("1237m 456p 2389s 55z 1m");
        var clock = Stopwatch.StartNew();
        var look = Lookahead.Think(turn, Decision.Choose(turn), new Limits(Budget: 300, MinRounds: int.MaxValue, Batch: 1, Threads: 2));
        clock.Stop();
        Assert.True(look.Done);
        Assert.True(clock.ElapsedMilliseconds < 300 + 250, $"{clock.ElapsedMilliseconds} ms");
        Assert.True(look.Rounds > 0);
    }

    [Fact]
    public void CancellingStopsTheSearchAndKeepsWhatItFound()
    {
        var turn = Turn("1237m 456p 2389s 55z 1m");
        using var cancel = new CancellationTokenSource(150);
        var clock = Stopwatch.StartNew();
        var look = Lookahead.Think(turn, Decision.Choose(turn), new Limits(Budget: 10_000, MinRounds: int.MaxValue), cancel.Token);
        Assert.True(clock.ElapsedMilliseconds < 150 + 350, $"{clock.ElapsedMilliseconds} ms");
        Assert.True(look.Done);
        Assert.Contains(look.Choice.Action, new[] { Call.Discard });
    }

    [Fact]
    public async Task TheRunnerCancelsAnOldTableAndNeverShowsItsResult()
    {
        var search = new Thinker();
        var stopped = new TaskCompletionSource();
        Look Endless(CancellationToken token, Action<Look> progress)
        {
            while (!token.IsCancellationRequested) Thread.Sleep(5);
            stopped.SetResult();
            return new Look(new Decision(Call.Discard, -1, []), [], 1, 0, true);
        }
        Assert.Null(search.Get(1, Endless));
        var next = new Look(new Decision(Call.Pass, 0, []), [], 2, 0, true);
        Assert.Null(search.Get(2, (_, _) => next));
        Assert.Same(stopped.Task, await Task.WhenAny(stopped.Task, Task.Delay(1000)));
        var waited = Stopwatch.StartNew();
        Look? seen = null;
        while (seen == null && waited.ElapsedMilliseconds < 1000) { await Task.Delay(5); seen = search.Get(2, (_, _) => next); }
        Assert.Same(next, seen);
        search.Invalidate();
        Assert.Null(search.Get(3, (_, _) => next));
    }

    [Fact]
    public void CandidatesComeFromTheEngine()
    {
        var turn = Turn("1237m 456p 2389s 55z 1m");
        var prior = Decision.Choose(turn);
        var moves = Lookahead.Candidates(turn, prior);
        Assert.Equal(new Candidate(Call.Discard, turn.Slots[prior.Moves[0].Index].Tile.Kind), moves[0]);
        Assert.InRange(moves.Length, 2, 4);
        Assert.All(moves, m => Assert.Equal(Call.Discard, m.Action));

        // A ready hand that may declare: riichi and staying quiet are both compared.
        var ready = Turn("123m 456p 789s 2233z 5z", calls: [Call.Riichi, Call.Pass]);
        var options = Lookahead.Candidates(ready, Decision.Choose(ready));
        Assert.Contains(new Candidate(Call.Riichi, T("5z")), options);
        Assert.Contains(new Candidate(Call.Discard, T("5z")), options);

        // After riichi only the drawn tile can go: nothing to compare.
        var locked = ready with { Locked = true, Options = [] };
        Assert.Empty(Lookahead.Candidates(locked, Decision.Choose(locked)));

        // A call that leaves no yaku is never a candidate; passing always is.
        var chi = Turn("13m 456p 789s 2349s 1z", offered: T("2m"), calls: [Call.Chi, Call.Pass]) with { Melds = [] };
        var calls = Lookahead.Candidates(chi, Decision.Choose(chi));
        Assert.DoesNotContain(calls, c => c.Action == Call.Chi);
    }

    [Fact]
    public void TheOfferedTileAtTheEndOfARiverNamesItsDiscarder()
    {
        // Equal river lengths would guess the last seat; the offered 7 of circles ends seat 2's river.
        var turn = Turn("123m 456p 77p 789s 11z", [Quiet("1z 9m 1p"), Quiet("2z 9p 7p"), Quiet("3z 9s 1m")], T("7p"), Call.Pon, Call.Pass);
        Assert.Equal(2, new Known(turn).From);
        Assert.Equal(3, new Known(turn with { Options = [Call.Chi, Call.Pass] }).From);
    }

    [Fact]
    public void AnOwnQuadIntoARiichiGivesTheSameAnswerOnAnyNumberOfThreads()
    {
        var riichi = new Opponent(HandTests.Hand("7z 1m 9p 1s 9s 1z"), 0, true);
        var turn = Turn("1111m 456p 789s 23s 55z", [riichi, Quiet("2z 9m 1p 3z"), Quiet("4z 9s 1m 2z")]);
        Candidate[] moves = [new(Call.Kan, T("1m")), new(Call.Discard, T("5z"))];
        var one = Lookahead.Evaluate(turn, moves, new Limits(Rounds: 96, Threads: 1), 99);
        var many = Lookahead.Evaluate(turn, moves, new Limits(Rounds: 96, Threads: 4), 99);
        Assert.Equal(one.Select(t => (t.Points, t.Win, t.DealIn)), many.Select(t => (t.Points, t.Win, t.DealIn)));
    }

    [Fact]
    public void TheTimerTextGivesSeconds()
    {
        Assert.Equal(12, Clock.Seconds("Time remaining: 0:12", "Time remaining: :"));
        Assert.Equal(75, Clock.Seconds("Verbleibende Zeit: 1:15", "Verbleibende Zeit: :"));
        Assert.Equal(9, Clock.Seconds("Time remaining: 9", "Time remaining: :"));
        Assert.Null(Clock.Seconds("Time remaining: ", "Time remaining: :"));
        Assert.Null(Clock.Seconds("Score 1200", "Time remaining: :"));
    }

    [Fact]
    public void AnotherTextThatStartsWithTheTimerWordsIsNotTheTurnClock()
    {
        Assert.Null(Clock.Seconds("Time remaining until new hand: 79 minutes", "Time remaining: :"));
        Assert.Null(Clock.Seconds("Time remaining until new hand: 79", "Time remaining: :"));
        Assert.Null(Clock.Seconds("Time remaining: 79 minutes", "Time remaining: :"));
        Assert.True(Clock.IsLabel("Time remaining:", "Time remaining: :"));
        Assert.True(Clock.IsLabel("Time remaining: 6", "Time remaining: :"));
        Assert.False(Clock.IsLabel("Time remaining until new hand: 79 minutes", "Time remaining: :"));
        Assert.True(Clock.IsLabel("残り時間：", "残り時間：："));
        // EmjAddon row 155 is "Time remaining: <time>:00"; its plain text keeps the words and the colons.
        Assert.True(Clock.IsLabel("Time remaining:", "Time remaining: :00"));
        Assert.Equal(6, Clock.Seconds("Time remaining: 0:06", "Time remaining: :00"));
    }

    [Fact]
    public void TheTurnSecondsAreTheNumberShownNearestTheLabel()
    {
        Assert.Equal(6, Clock.Shown("6"));
        Assert.Equal(12, Clock.Shown("0:12"));
        Assert.Null(Clock.Shown("Riichi"));
        Assert.Null(Clock.Shown("25000"));
        // Label at 1644,833: the "6" beside it wins over a far "0".
        Assert.Equal(6, Clock.Nearest([("0", 1609, 375), ("6", 1760, 830), ("Pass", 1650, 870)], 1644, 833));
        Assert.Null(Clock.Nearest([("Pass", 1650, 870)], 1644, 833));
        // A number far from the label is not the timer.
        Assert.Null(Clock.Nearest([("0", 1609, 375)], 1644, 833));
    }

    [Fact]
    public void TheTimerDrawnAsOneCounterPerDigitReadsAsTheWholeNumber()
    {
        // The live layout (2026-12-21): "Time remaining:" at 1644,833, the tens counter '1' at 1644,847 and the ones
        // counter '5' at 1659,847. Read alone, the nearer '1' made a 15 s turn look like 1 s and the look-ahead never ran.
        Assert.Equal(15, Clock.Nearest([("5", 1659, 847), ("1", 1644, 847), ("Pass", 1312, 859)], 1644, 833));
        Assert.Equal(9, Clock.Nearest([("0", 1644, 847), ("9", 1659, 847)], 1644, 833));
        // Below ten seconds the tens counter may be hidden: the ones digit alone.
        Assert.Equal(7, Clock.Nearest([("7", 1659, 847)], 1644, 833));
        // Digits on another row or far apart are separate numbers.
        Assert.Equal(1, Clock.Nearest([("1", 1644, 847), ("5", 1659, 900)], 1644, 833));
        Assert.Equal(1, Clock.Nearest([("1", 1644, 847), ("5", 1760, 847)], 1644, 833));
        // Two digits of one number may stand a fraction of a pixel apart in height.
        Assert.Equal(15, Clock.Nearest([("5", 1659, 846.6f), ("1", 1644, 847)], 1644, 833));
    }

    [Fact]
    public void AWindowThreeTimesItsSizeIsMeasuredAtItsNormalSize()
    {
        (string, float, float)[] shown = [("5", 1689, 875), ("1", 1644, 875)];
        Assert.Equal(15, Clock.Nearest(shown, 1644, 833, scale: 3));
        // Unscaled the digits stand too far apart for one number.
        Assert.Equal(1, Clock.Nearest(shown, 1644, 833));
    }

    [Fact]
    public void TheLookaheadLeavesAtLeastHalfTheTurnToAct()
    {
        Assert.Equal(7500, Clock.Budget(15, 10));
        Assert.Equal(4500, Clock.Budget(10, 10));
        Assert.Equal(500, Clock.Budget(6, 10));
        Assert.Equal(2500, Clock.Budget(8, 10));
        Assert.Equal(0, Clock.Budget(5, 10));
        Assert.Equal(3000, Clock.Budget(15, 3));
        Assert.Equal(0, Clock.Budget(15, 0));
        // An unread clock never gets the full ten seconds.
        Assert.Equal(4000, Clock.Budget(null, 10));
        Assert.Equal(2000, Clock.Budget(null, 2));
    }

    private static TurnClock Opened(int? seconds, int think = 10)
    {
        var clock = new TurnClock();
        clock.Open(8, seconds, think, now: 0, since: 0);
        return clock;
    }

    [Fact]
    public void ATurnThatOpensWithLessThanAPlayableClockCountsAsUnread()
    {
        // 2026-12-21: a misread "1 s" at the start of every turn left the look-ahead no time at all. No turn opens that short
        // (the shortest is ten seconds), so such a reading gets the unread budget instead of none.
        Assert.Equal(Clock.UnreadMs, Opened(1).Budget);
        Assert.Equal(Clock.UnreadMs, Opened(5).Budget);
        Assert.Equal(Clock.UnreadMs, Opened(null).Budget);
        Assert.Equal(2000, Opened(1, think: 2).Budget);
        Assert.Equal(500, Opened(6).Budget);
        Assert.Equal(7500, Opened(15).Budget);
        Assert.Equal(0, Opened(1, think: 0).Budget);
    }

    [Fact]
    public void AMisreadClockTakesNoTimeAwayOnTheNextReadingsEither()
    {
        var clock = Opened(1);
        for (long now = 100; now < 3000; now += 100) clock.Read(1, now);
        Assert.Equal(4000, clock.Deadline);
        // The same for a turn that opened well and is misread for a moment.
        clock = Opened(15);
        clock.Read(1, 1000);
        Assert.Equal(7500, clock.Deadline);
        // One digit of two caught ("10" read as "1") on readings that follow each other closely: the next second gives it away.
        for (long now = 5200; now < 6100; now += 100) clock.Read(1, now);
        Assert.Equal(7500, clock.Deadline);
        clock.Read(9, 6200);
        Assert.Equal(7500, clock.Deadline);
        // Readings a second apart that agree on when the turn ends shorten the search, and none makes it longer.
        clock = Opened(15);
        clock.Read(8, 2000);
        Assert.Equal(7500, clock.Deadline);
        clock.Read(7, 3000);
        Assert.Equal(4500, clock.Deadline);
        clock.Read(15, 3100);
        clock.Read(14, 4100);
        Assert.Equal(4500, clock.Deadline);
    }

    [Fact]
    public void AnUnreadTurnIsCountedFromWhereItBegan()
    {
        // The hand was unreadable and the engine solved it first: 900 ms of the shortest turn are gone when the clock opens.
        var clock = new TurnClock();
        clock.Open(8, null, 10, now: 1900, since: 1000);
        Assert.Equal(3100, clock.Budget);
        Assert.Equal(5000, clock.Deadline);
        Assert.True(clock.Late(8, 8500));
        // A timer that was read says itself what is left.
        clock.Open(12, 14, 10, now: 1900, since: 1000);
        Assert.False(clock.Late(12, 13300));
        Assert.True(clock.Late(12, 13400));
    }

    [Fact]
    public void TheTurnIsHandedOverWhileThePlayerCanStillPlayIt()
    {
        var clock = Opened(10);
        Assert.False(clock.Late(8, 7400));
        Assert.True(clock.Late(8, 7500));
        // Another prompt's clock says nothing about this one.
        Assert.False(clock.Late(12, 7500));
        // An unread turn counts as the shortest one, until the timer can be read.
        clock = Opened(null);
        Assert.True(clock.Late(8, 7500));
        clock = Opened(null);
        clock.Read(15, 0);
        clock.Read(14, 1000);
        Assert.False(clock.Late(8, 12400));
        Assert.True(clock.Late(8, 12500));
        // A misread never ends a turn early.
        clock = Opened(null);
        clock.Read(1, 5500);
        Assert.False(clock.Late(8, 5600));
    }

    // The timer's first value, the seconds the turn really has, and when it goes to the player.
    [Theory]
    [InlineData(15, 15, false, 12500)]
    [InlineData(20, 20, false, 17500)]
    // The last turn's value still up as this one opened.
    [InlineData(15, 10, false, 7500)]
    [InlineData(20, 15, false, 12500)]
    // Read too low.
    [InlineData(10, 15, false, 12500)]
    [InlineData(8, 15, false, 12500)]
    // The tens digit goes missing after the first reading.
    [InlineData(20, 20, true, 17500)]
    [InlineData(15, 15, true, 12500)]
    public void TwoLaterReadingsThatAgreeSettleWhenTheTurnEnds(int first, int real, bool lost, long late)
    {
        var clock = Opened(first);
        long at = 0;
        for (long now = 100; now < real * 1000 && at == 0; now += 100)
        {
            int left = (int)Math.Ceiling((real * 1000 - now) / 1000.0);
            clock.Read(lost ? left % 10 : left, now);
            if (clock.Late(8, now)) at = now;
        }
        Assert.InRange(at, late - 1000, late + 200);
    }

    [Fact]
    public void ATurnClosesWhileADiscardStillFitsBeforeItIsHandedOver()
    {
        var clock = Opened(15);
        Assert.False(clock.Closing(8, 10400));
        Assert.True(clock.Closing(8, 10500));
        // The hand solved once more, the gate settling, a highlight the game never acknowledges, the gate settling again.
        Assert.False(clock.Late(8, 10500 + 500 + 400 + DiscardSteps.Acknowledge + 400));
        Assert.False(clock.Closing(12, 10500));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(15)]
    [InlineData(20)]
    public void EvenASearchThatRunsLateLeavesTimeForBothInputsOfADiscard(int? seconds)
    {
        // The slowest way to a discard: the whole budget, a second's grace, the gate settling, a highlight the game never
        // acknowledges, the gate settling again. It must be over before the turn would be handed to the player.
        const long Settle = 400;
        var clock = Opened(seconds);
        long committed = clock.Deadline + TurnClock.Grace + Settle + DiscardSteps.Acknowledge + Settle;
        Assert.False(clock.Late(8, committed), $"committed at {committed} ms");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(15)]
    [InlineData(20)]
    public void ARiichiLeavesTimeForItsThreeInputs(int? seconds)
    {
        // The riichi, given twice a second apart, the tile's highlight and its commit, each after the gate settled; the call list
        // closing and the hand solved again in between; a highlight the game never acknowledges.
        const long Settle = 400, Repeat = 1000, Again = 500;
        var clock = new TurnClock();
        clock.Open(8, seconds, 10, 0, 0, calls: true);
        long committed = clock.Deadline + TurnClock.Grace + Settle + Repeat + Again + Settle + DiscardSteps.Acknowledge + Settle;
        Assert.False(clock.Late(8, committed), $"committed at {committed} ms");
    }

    [Theory]
    [InlineData(null, 500)]
    [InlineData(null, 2000)]
    [InlineData(10, 500)]
    [InlineData(10, 2000)]
    [InlineData(11, 500)]
    [InlineData(12, 500)]
    [InlineData(12, 2000)]
    [InlineData(15, 500)]
    public void ACallListThatComesLateLeavesTheRiichiItsTimeToo(int? seconds, long at)
    {
        // The inputs of the test above, on a turn whose clock opened before the list was up.
        const long Settle = 400, Repeat = 1000, Again = 500;
        var clock = Opened(seconds);
        clock.Calls(at);
        Assert.True(clock.Deadline >= at);
        long deadline = clock.Deadline;
        long committed = deadline + TurnClock.Grace + Settle + Repeat + Again + Settle + DiscardSteps.Acknowledge + Settle;
        Assert.False(clock.Late(8, committed), $"committed at {committed} ms");
        // Only the list's coming counts, not every reading it is up on.
        clock.Calls(at + 1000);
        Assert.Equal(deadline, clock.Deadline);
    }

    [Fact]
    public void WithTheStandingKnownEachWorldIsScoredByTheRatingItLeaves()
    {
        var plain = Turn("2468m 2457p 357s 66z 7z");
        Candidate[] moves = [new(Call.Discard, T("7z")), new(Call.Discard, T("5p"))];
        var limits = new Limits(Rounds: 64, Threads: 2);
        var raw = Lookahead.Evaluate(plain, moves, limits, 99);
        Assert.All(raw, t => Assert.Null(t.Place));

        // The last hand: a lead no single hand can undo is first whatever happens, a gap no hand can close is fourth.
        var safe = plain with { Standing = new([90000, 4000, 3000, 3000], Dealer: 3, Hand: 3, EastOnly: true) };
        var tallies = Lookahead.Evaluate(safe, moves, limits, 99);
        Assert.All(tallies, t => Assert.Equal(30, t.Place!.Value, 6));
        // Raw points are kept for the window and the report: the standing does not change them.
        Assert.Equal(raw.Select(t => t.Points), tallies.Select(t => t.Points));

        var lost = plain with { Standing = new([1000, 50000, 50000, 50000], Dealer: 3, Hand: 3, EastOnly: true, Sticks: 0) };
        Assert.All(Lookahead.Evaluate(lost, moves, limits, 99), t => Assert.Equal(-30, t.Place!.Value, 6));
    }
}
