using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public sealed class GameLogTests
{
    private static Slot[] Hand(string tiles, bool drawn = false) =>
        HandTests.Hand(tiles).Select((kind, i) => new Slot(drawn && i == 13 ? 13 : i, 76001 + kind)).ToArray();

    private static int[][] River(string tiles) => HandTests.Hand(tiles).Select(k => new[] { k }).ToArray();

    private static Reading Table(string hand, bool drawn = false, int state = 6, int[][][]? rivers = null,
        int[][][]? melds = null, bool[]? riichi = null, Standing? standing = null) => new()
    {
        State = state,
        Slots = Hand(hand, drawn),
        Rivers = rivers ?? [[], [], [], []],
        Melds = melds ?? [[], [], [], []],
        Riichi = riichi ?? new bool[4],
        Dora = HandTests.Hand("3p"),
        Standing = standing,
    };

    // A log that has seen the hand's tiles being dealt.
    private static GameLog Dealt()
    {
        var log = new GameLog();
        log.Observe(new Reading { State = EmjState.Deal, Rivers = [[], [], [], []], Melds = [[], [], [], []], Riichi = new bool[4] });
        return log;
    }

    [Fact]
    public void AMatchStartsByNamingThePlayersByTheirSeatsOnly()
    {
        var lines = new GameLog().Start();
        Assert.Contains(lines, l => l.Contains("Player 1 is this client's own seat") && l.Contains("turn order"));
        // What the table doesn't show is said once instead of being guessed at in every line.
        Assert.Contains(lines, l => l.Contains("only told for Player 1's hand and draws") && l.Contains("Whether another player threw the tile it drew is told once the table's own marking has been recognised"));
    }

    [Fact]
    public void AHandIsToldFromItsDealThroughEveryDrawDiscardCallAndRiichiToItsEnd()
    {
        var log = new GameLog();
        log.Start();
        var scores = new Standing([25000, 25000, 25000, 25000], Dealer: 1, Hand: 1, Honba: 1, Sticks: 0);
        var deal = log.Observe(Table("123m 456p 789s 1122z", state: 15, standing: scores));
        Assert.Equal(["Hand starts: East 2, honba 1, sticks 0, dealer Player 2; scores 25000 / 25000 / 25000 / 25000 (Players 1-4); dora shown 3p; Player 1 holds 123m 456p 789s 1122z"], deal);
        // Nothing new, nothing logged.
        Assert.Empty(log.Observe(Table("123m 456p 789s 1122z", state: 15, standing: scores)));

        Assert.Equal(["Player 2 discards 9m"], log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("9m"), [], []], standing: scores)));
        var turn = log.Observe(Table("123m 456p 789s 1122z 5z", drawn: true, rivers: [[], River("9m"), [], []], standing: scores));
        Assert.Equal(["Player 1 draws 5z"], turn);
        Assert.Equal(["Player 1 discards 5z (drawn tile)"],
            log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [River("5z"), River("9m"), [], []], standing: scores)));

        // Player 3 declares riichi with 1s; Player 4 calls pon on it, and its river slot is left without a face.
        var riichi = log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [River("5z"), River("9m"), River("1s"), []],
            riichi: [false, false, true, false], standing: scores));
        Assert.Equal(["Player 3 declares riichi", "Player 3 discards 1s"], riichi);
        var pon = log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [River("5z"), River("9m"), [[]], []],
            melds: [[], [], [], [HandTests.Hand("111s")]], riichi: [false, false, true, false], standing: scores));
        Assert.Equal(["Player 4 calls pon 111s from Player 3"], pon);

        var end = log.Observe(Table("123m 456p 789s 1122z", state: 32, standing: scores) with { Rivers = [River("5z"), River("9m"), [[]], []] }, "Called Ron");
        Assert.Equal(["Hand ends: Called Ron"], end);

        // The next deal says how the scores moved.
        var next = new Standing([19200, 25000, 25000, 30800], Dealer: 2, Hand: 2, Honba: 0, Sticks: 0);
        var second = log.Observe(Table("123m 456p 789s 1122z", state: 15, standing: next));
        Assert.Single(second);
        Assert.StartsWith("Hand starts: East 3, honba 0, sticks 0, dealer Player 3; scores 19200 / 25000 / 25000 / 30800 (Players 1-4), change -5800 / 0 / 0 / +5800;", second[0]);
    }

    [Fact]
    public void ADiscardFromTheHandAndAnUnknownStandingAreSaidSo()
    {
        var log = new GameLog();
        Assert.Equal(["Hand starts: round unread, honba ?, sticks ?, dealer unknown; scores unknown; dora shown 3p; Player 1 holds 123m 456p 789s 1122z"],
            log.Observe(Table("123m 456p 789s 1122z", state: 15)));
        log.Observe(Table("123m 456p 789s 1122z 5z", drawn: true));
        Assert.Equal(["Player 1 discards 1z (from hand)"],
            log.Observe(Table("123m 456p 789s 122z 5z", state: 15, rivers: [River("1z"), [], [], []])));
    }

    [Fact]
    public void AnEndWithoutAReadableResultIsStillLoggedOnce()
    {
        var log = new GameLog();
        log.Observe(Table("123m 456p 789s 1122z", state: 15));
        Assert.Empty(log.Observe(Table("123m 456p 789s 1122z", state: 32)));
        Assert.Equal(["Hand ends: result not read"], log.Observe(Table("123m 456p 789s 1122z", state: 27)));
        Assert.Empty(log.Observe(Table("123m 456p 789s 1122z", state: 27)));
    }

    [Fact]
    public void EachOwnDecisionShowsTheHandTheCandidatesAndWhy()
    {
        var table = Table("123m 456p 789s 1122z 5z", drawn: true);
        var turn = Board.Read(table, out _, out _)!;
        var plan = Placement.Choose(turn);
        var look = new Look(plan, [new Tally(new Candidate(Call.Discard, 31), 512, 1200, 0.23, 0.04),
            new Tally(new Candidate(Call.Discard, 28), 512, 800, 0.20, 0.05)], 512, 7480, true, new Candidate(Call.Discard, 31));
        var lines = GameLog.Decision(turn, plan, plan, look, engine: null, 7512, "autoplay on");
        Assert.Equal("Player 1 decides (own turn, 0 discards so far): 123m 456p 789s 1122z + 5z drawn; autoplay on", lines[0]);
        Assert.Contains(lines, l => l.StartsWith("  engine: 5z ready, accepts ") && l.Contains("risk 0%"));
        Assert.Contains("  look-ahead (512 hands, 7480 ms): 5z win 23% deal-in 4% +1,200; 2z win 20% deal-in 5% +800", lines);
        Assert.Equal("  chooses discard 5z: the look-ahead's best; decided in 7512 ms", lines[^1]);
    }

    [Fact]
    public void TheMatchEndSaysTheFinalScoresAndHowTheLastHandMovedThem()
    {
        var log = new GameLog();
        log.Observe(Table("123m 456p 789s 1122z", state: 15, standing: new Standing([25000, 25000, 25000, 25000], Dealer: 0, Hand: 3, Honba: 0, Sticks: 0)));
        log.Observe(Table("123m 456p 789s 1122z", state: 27));
        Assert.Equal(["Match ends: scores 33000 / 25000 / 17000 / 25000 (Players 1-4), change +8000 / 0 / -8000 / 0 since the last hand started"],
            log.Finish([33000, 25000, 17000, 25000]));
        Assert.Equal(["Match ends: scores unread"], new GameLog().Finish([null, 25000, null, null]));
        // The results screen can go before all four scores are read: those last seen at the table are told as that.
        Assert.Equal(["Match ends: scores as last read at the table 33000 / 25000 / 17000 / 25000 (Players 1-4)"],
            new GameLog().Finish([null, 25000, null, null], atTable: [33000, 25000, 17000, 25000]));
    }

    [Fact]
    public void TheEnginesOwnChoiceSaysWhyNoLookAheadDecided()
    {
        var turn = Board.Read(Table("123m 456p 789s 1122z 5z", drawn: true), out _, out _)!;
        var lines = GameLog.Decision(turn, Placement.Choose(turn), Placement.Choose(turn), null, "the turn clock left no time", 3, "autoplay off");
        Assert.EndsWith("; autoplay off", lines[0]);
        Assert.DoesNotContain(lines, l => l.Contains("look-ahead ("));
        Assert.Equal("  chooses discard 5z: the engine's choice, the turn clock left no time; decided in 3 ms", lines[^1]);
    }

    [Fact]
    public void AnAnswerToAnotherPlayersDiscardNamesTheTileAndTheCallsOnOffer()
    {
        var turn = new Situation(Hand("123m 456p 789s 1122z"), [], [], [], [], [Call.Pon, Call.Pass], Offered: 27, Melds: []);
        var look = new Look(new(Call.Pass, 1, []), [new Tally(new Candidate(Call.Pon), 64, 900, 0.31, 0.06), new Tally(new Candidate(Call.Pass), 64, 850, 0.30, 0.05)],
            64, 900, true, new Candidate(Call.Pass));
        Assert.Equal([
            "Player 1 decides (answering 1z, 0 discards so far, offered Pon/Pass): 123m 456p 789s 1122z; autoplay on",
            "  engine: pass",
            "  look-ahead (64 hands, 900 ms): pon win 31% deal-in 6% +900; pass win 30% deal-in 5% +850",
            "  chooses pass: the engine's choice, the look-ahead saw nothing clearly better; decided in 950 ms",
        ], GameLog.Decision(turn, look.Choice, look.Choice, look, null, 950, "autoplay on"));
    }

    [Fact]
    public void AReadingIsOnlyToldOnceItHasStoodStill()
    {
        // A river slot can show an old face for a frame: a 3m that turns into the 9m really discarded is never told.
        var log = new GameLog();
        Assert.Empty(log.Watch(Table("123m 456p 789s 1122z", state: 15), 0));
        Assert.Single(log.Watch(Table("123m 456p 789s 1122z", state: 15), 150));
        Assert.Empty(log.Watch(Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("3m"), [], []]), 200));
        var landed = Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("9m"), [], []]);
        Assert.Empty(log.Watch(landed, 220));
        Assert.Equal(["Player 2 discards 9m"], log.Watch(landed, 370));
        Assert.Empty(log.Watch(landed, 5000));
    }

    [Fact]
    public void ADecisionIsToldAfterTheDrawItAnswers()
    {
        var log = new GameLog();
        log.Observe(Table("123m 456p 789s 1122z", state: 15));
        var turn = Table("123m 456p 789s 1122z 5z", drawn: true);
        Assert.Empty(log.Watch(turn, 0));
        log.Add(["  chooses"]);
        Assert.Empty(log.Watch(turn, 100));
        Assert.Equal(["Player 1 draws 5z", "  chooses"], log.Watch(turn, 150));
        // One that comes later, on a table already told, still comes once.
        log.Add(["  again"]);
        Assert.Equal(["  again"], log.Watch(turn, 9000));
        Assert.Empty(log.Watch(turn, 9001));
    }

    [Fact]
    public void AStandingReadAfterTheDealIsToldOnce()
    {
        // The scores and the honba banner can settle a second after the hand is readable.
        var log = new GameLog();
        log.Observe(Table("123m 456p 789s 1122z", state: 15));
        var known = Table("123m 456p 789s 1122z", state: 15, standing: new Standing([25000, 25000, 25000, 25000], Dealer: 1, Hand: 0));
        Assert.Equal(["Standing now read: East 1, honba 0, sticks ?, dealer Player 2; scores 25000 / 25000 / 25000 / 25000 (Players 1-4)"], log.Observe(known));
        Assert.Empty(log.Observe(known));
    }

    [Fact]
    public void AMatchJoinedUnderWayStillTellsTheScoresLastRead()
    {
        var log = new GameLog();
        const string Own = "123m 456p 789s 1122z";
        Assert.Contains("; scores 25000 / 24000 / 26000 / 25000 (Players 1-4, as last read); dora",
            log.Observe(Table(Own, state: 15) with { Scores = [25000, 24000, 26000, 25000] })[0]);
        log.Observe(Table(Own, state: EmjState.ScoreTransfer));
        Assert.Contains("; scores 33000 / 16000 / 26000 / 25000 (Players 1-4, as last read), change +8000 / -8000 / 0 / 0; dora",
            log.Observe(Table(Own, state: 15) with { Scores = [33000, 16000, 26000, 25000] })[0]);
        Assert.Contains("; scores unknown; dora", new GameLog().Observe(Table(Own, state: 15))[0]);
    }

    [Fact]
    public void AMatchThatKeepsFindingSomethingNewIsCutOnceAndTheNextOneStartsAfresh()
    {
        var cap = new LineCap(3);
        Assert.Equal(["a", "b"], cap.Take(["a", "b"]));
        Assert.False(cap.Reached);
        Assert.Equal(["c", "The game log is cut here: it has reached 3 lines for one match"], cap.Take(["c", "d"]));
        Assert.True(cap.Reached);
        Assert.Empty(cap.Take(["e"]));
        cap.Start();
        Assert.False(cap.Reached);
        Assert.Equal(["f"], cap.Take(["f"]));
    }

    [Fact]
    public void TheMarkingOfADrawnTileIsLearntFromTheOwnDiscards()
    {
        var marks = new RiverMarks();
        marks.Learn("dark", drawn: true);
        marks.Learn("plain", drawn: false);
        marks.Learn("dark", drawn: true);
        Assert.Null(marks.Drawn("dark"));
        marks.Learn("plain", drawn: false);
        Assert.True(marks.Drawn("dark"));
        Assert.False(marks.Drawn("plain"));
        Assert.Null(marks.Drawn("red"));
        // Seen once, such as a tile still fading in: that says nothing yet.
        Assert.False(marks.Learn("fading", drawn: true));
        Assert.Null(marks.Drawn("fading"));
        // One look for both ways: it is no marking, and stays none. That is worth a line too.
        Assert.True(marks.Learn("plain", drawn: true));
        Assert.Equal("The table's marking can't be told apart: dark or fading or plain for a drawn tile, plain for one from the hand", marks.ToString());
        marks.Learn("dark", drawn: true);
        Assert.Null(marks.Drawn("dark"));
    }

    [Fact]
    public void OthersThrowingTheTileTheyDrewIsToldOnceTheMarkingIsKnown()
    {
        const string First = "123m 456p 789s 1122z", Then = "123m 456p 789s 1126z", Last = "123m 456p 789s 1127z";
        // Player 1 throws the drawn 5z, 2z from the hand, the drawn 7z, 6z from the hand.
        string[] own = ["dark", "plain", "dark", "plain"];
        var log = Dealt();
        string[] Read(string hand, bool drawn, int mine, int theirs) => log.Observe(
            Table(hand, drawn, state: drawn ? 6 : 15, rivers: [River("5z 2z 7z 6z")[..mine], River("9m 8m 7m 6m")[..theirs], [], []])
                with { Look = (seat, slot) => seat == 0 ? own[slot] : "dark" });
        Read(First, false, 0, 0);
        Read(First + " 5z", true, 0, 0);
        Read(First, false, 1, 0);
        Assert.Equal(["Player 2 discards 9m"], Read(First, false, 1, 1));
        Read(First + " 6z", true, 1, 1);
        Read(Then, false, 2, 1);
        Read(Then, false, 2, 2);
        Read(Then + " 7z", true, 2, 2);
        Read(Then, false, 3, 2);
        Read(Then, false, 3, 3);
        Read(Then + " 7z", true, 3, 3);
        Assert.Equal(["Player 1 discards 6z (from hand)", "The table's marking is recognised: dark for a drawn tile, plain for one from the hand"], Read(Last, false, 4, 3));
        Assert.Equal(["Player 2 discards 6m (drawn tile)"], Read(Last, false, 4, 4));
    }

    [Fact]
    public void AHandJoinedUnderWayListsWhatLiesOnTheTableInsteadOfInventingItsOrder()
    {
        var log = new GameLog();
        var lines = log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [River("5z 1m"), River("9m 2p"), River("1s"), []],
            melds: [[], [HandTests.Hand("345s")], [], []], riichi: [false, false, true, false]));
        Assert.Single(lines);
        Assert.StartsWith("Hand joined under way: ", lines[0]);
        Assert.EndsWith("; already on the table: Player 1 river 5z 1m; Player 2 river 9m 2p, sets 345s; Player 3 river 1s, riichi; Player 4 river none", lines[0]);
    }

    [Fact]
    public void KansAreToldApartAndAnOwnOneDrawsAReplacement()
    {
        var log = Dealt();
        log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("9m"), [], []]));
        // Player 2 pons Player 4's tile, then adds the fourth; Player 3 shows a closed quad as two faces.
        Assert.Equal(["Player 4 discards 5p", "Player 2 calls pon 555p from Player 4"],
            log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("9m"), [], River("5p")], melds: [[], [HandTests.Hand("555p")], [], []])));
        Assert.Equal(["Player 2 adds the fourth tile to its pon: kan 5555p"],
            log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("9m"), [], River("5p")], melds: [[], [HandTests.Hand("5555p")], [], []])));
        int[][][] melds = [[], [HandTests.Hand("5555p")], [HandTests.Hand("77z")], []];
        Assert.Equal(["Player 3 declares a closed kan 7777z"],
            log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("9m"), [], River("5p")], melds: melds)));

        // The own quad: its fourth tile drawn, then the replacement.
        var own = new GameLog();
        own.Observe(Table("111m 456p 789s 1122z", state: 15));
        Assert.Equal(["Player 1 draws 1m"], own.Observe(Table("111m 456p 789s 1122z 1m", drawn: true)));
        var replaced = Table("456p 789s 1122z 9p", melds: [[HandTests.Hand("11m")], [], [], []]);
        replaced = replaced with { Slots = replaced.Slots.Select((s, i) => i == 10 ? s with { Number = 13 } : s).ToArray(), Dora = HandTests.Hand("3p 5s") };
        Assert.Equal(["Player 1 declares a closed kan 1111m", "Dora shown: 3p 5s", "Player 1 draws 9p"], own.Observe(replaced));
    }

    [Fact]
    public void AfterAnOwnPonTheDiscardComesFromTheHandAndNothingWasDrawn()
    {
        var log = new GameLog();
        log.Observe(Table("123m 456p 789s 1122z", state: 15));
        // The discard and the call that takes it can show in one reading, its river slot without a face.
        Assert.Equal(["Player 4 discards a tile that was called before it was read", "Player 1 calls pon 111z from Player 4"],
            log.Observe(Table("123m 456p 789s 22z", state: 28, rivers: [[], [], [], [[]]], melds: [[HandTests.Hand("111z")], [], [], []])));
        Assert.Equal(["Player 1 discards 2z (from hand)"],
            log.Observe(Table("123m 456p 789s 2z", state: 15, rivers: [River("2z"), [], [], [[]]], melds: [[HandTests.Hand("111z")], [], [], []])));
    }

    [Fact]
    public void TheTileOfAWinOrAHandStillShowingItsDiscardIsNoDraw()
    {
        var log = new GameLog();
        log.Observe(Table("123m 456p 789s 1122z", state: 15));
        log.Observe(Table("123m 456p 789s 1122z 5z", drawn: true));
        // The discard has landed while the hand still shows fourteen tiles.
        Assert.Equal(["Player 1 discards 5z (drawn tile)"],
            log.Observe(Table("123m 456p 789s 1122z 5z", drawn: true, state: 30, rivers: [River("5z"), [], [], []])));
        Assert.Equal(["Player 2 discards 1z", "Hand ends: Called Ron"],
            log.Observe(Table("123m 456p 789s 1122z 1z", drawn: true, state: 29, rivers: [River("5z"), River("1z"), [], []]), "Called Ron"));
    }

    [Fact]
    public void ANewDealWithoutAnEndSeenClosesTheHandAndOpensTheNext()
    {
        var log = new GameLog();
        log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("9m"), [], []]));
        var next = log.Observe(Table("456m 456p 789s 1122z", state: 15));
        Assert.Equal(2, next.Length);
        Assert.Equal("Hand ends: result not read", next[0]);
        Assert.StartsWith("Hand starts: ", next[1]);
    }

    [Theory]
    [InlineData(true, true, false, false, null, "autoplay on")]
    [InlineData(false, false, false, false, "a scene is running", "autoplay off")]
    [InlineData(false, true, true, false, "a scene is running", "autoplay on, the turn is the player's")]
    [InlineData(false, true, false, true, "a scene is running", "autoplay starts once the table has been open for six seconds")]
    [InlineData(false, true, false, false, "a scene is running", "autoplay on, but a scene is running")]
    [InlineData(false, true, false, false, null, "autoplay on, but paused")]
    public void ADecisionSaysWhetherAutoplayPlaysItAndWhatIsInTheWay(bool play, bool autoplay, bool manual, bool settling, string? gate, string told) =>
        Assert.Equal(told, GameLog.Input(play, autoplay, manual, settling, gate));

    [Fact]
    public void ALookAheadThatOverrulesTheEngineShowsBothChoices()
    {
        var turn = Board.Read(Table("123m 456p 789s 1122z 5z", drawn: true), out _, out _)!;
        var prior = Placement.Choose(turn);
        // The look-ahead's pick comes first in its own decision; the engine's line keeps the engine's order.
        var second = prior.Moves[1];
        string engines = turn.Slots[prior.Moves[0].Index].Tile.ToString(), looks = turn.Slots[second.Index].Tile.ToString();
        var pick = new Candidate(Call.Discard, turn.Slots[second.Index].Tile.Kind);
        var plan = prior with { Moves = [second, prior.Moves[0], .. prior.Moves[2..]] };
        var look = new Look(plan, [new Tally(pick, 512, 1200, 0.23, 0.04), new Tally(new Candidate(Call.Discard, turn.Slots[prior.Moves[0].Index].Tile.Kind), 512, 800, 0.20, 0.05)],
            512, 7480, true, pick);
        var lines = GameLog.Decision(turn, prior, plan, look, null, 7512, "autoplay on");
        Assert.Contains(lines, l => l.StartsWith($"  engine: {engines} "));
        Assert.Equal($"  chooses discard {looks}: the look-ahead's best, over the engine's discard {engines}; decided in 7512 ms", lines[^1]);
    }

    [Fact]
    public void AnAnswerWithoutALookAheadSaysWhatEveryCallWasWorth()
    {
        var asked = Board.Read(Table("123m 789p 45s 22z 55z 7z", state: 15) with { Popup = true, Options = [Call.Pon, Call.Pass], Offered = 31 }, out _, out _)!;
        string? Weighed(Situation turn, Look? look = null)
        {
            var plan = Placement.Choose(turn);
            return GameLog.Decision(turn, plan, plan, look, null, 20, "autoplay on").SingleOrDefault(l => l.StartsWith("  calls weighed: "));
        }
        // The white dragons: ready on eight tiles (3s and 6s) that pay 1,000 each.
        Assert.Equal("  calls weighed: pon ready, value 8,000", Weighed(asked));
        Assert.Equal("  calls weighed: none is worth more than a pass", Weighed(asked with { Offered = 28 }));
        Assert.Equal("  calls weighed: none, a riichi is on the table", Weighed(asked with { Threats = [[1]] }));
        Assert.Equal("  calls weighed: none, the tile on offer was not read", Weighed(asked with { Offered = -1 }));
        // Compared by the look-ahead, or no question about a call at all.
        var pon = new Candidate(Call.Pon, 31);
        Assert.Null(Weighed(asked, new Look(Placement.Choose(asked), [new Tally(pon, 64, 1000, 0.3, 0.1), new Tally(new Candidate(Call.Pass, -1), 64, 500, 0.2, 0.1)], 64, 900, true, pon)));
        Assert.Null(Weighed(Board.Read(Table("123m 456p 789s 1122z 5z", drawn: true), out _, out _)!));
    }

    [Fact]
    public void ACompleteHandThatIsPlayedOnSaysThatItCannotWin()
    {
        var turn = Board.Read(Table("567p 678s 55p 23s 1s", state: 28, melds: [[HandTests.Hand("234m")], [], [], []]), out _, out _)! with { NoWin = true };
        var plan = Placement.Choose(turn);
        Assert.EndsWith("; complete, but no win can come; autoplay on", GameLog.Decision(turn, plan, plan, null, null, 20, "autoplay on")[0]);
        turn = turn with { NoWin = false };
        Assert.DoesNotContain("no win", GameLog.Decision(turn, plan, plan, null, null, 20, "autoplay on")[0]);
    }

    [Fact]
    public void ALookAheadThatPlayedNoHandIsNoReason()
    {
        var turn = Board.Read(Table("123m 456p 789s 1122z 5z", drawn: true), out _, out _)!;
        var plan = Placement.Choose(turn);
        var look = new Look(plan, [new Tally(new Candidate(Call.Discard, 31), 0, 0, 0, 0), new Tally(new Candidate(Call.Discard, 28), 0, 0, 0, 0)],
            0, 12, true, new Candidate(Call.Discard, 31));
        var lines = GameLog.Decision(turn, plan, plan, look, null, 20, "autoplay on");
        Assert.DoesNotContain(lines, l => l.Contains("look-ahead ("));
        Assert.Equal("  chooses discard 5z: the engine's choice, the look-ahead had no time; decided in 20 ms", lines[^1]);
    }

    [Fact]
    public void ARiverThatReadsShorterForAMomentTellsNothingTwice()
    {
        var log = new GameLog();
        log.Observe(Table("123m 456p 789s 1122z", state: 15));
        log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("9m"), [], []]));
        log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("9m"), River("1p"), []]));
        Assert.Empty(log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [[], [], River("1p"), []])));
        Assert.Empty(log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("9m"), River("1p"), []])));
    }

    [Fact]
    public void PlayMissedBetweenTwoReadingsIsToldWithoutAnInventedOrder()
    {
        var log = new GameLog();
        log.Observe(Table("123m 456p 789s 1122z", state: 15));
        log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("9m"), [], []]));
        // The table was hidden for a whole go-around: who took whose tile is not known.
        Assert.Equal(["Play missed while the table could not be read: Player 1 discarded 5z; Player 2 discarded 1m 2m; Player 3 discarded 7s", "Player 4 calls pon 777s"],
            log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [River("5z"), River("9m 1m 2m"), River("7s"), []],
                melds: [[], [], [], [HandTests.Hand("777s")]])));
        Assert.Equal(["Player 3 discards 8s"], log.Observe(Table("123m 456p 789s 1122z", state: 15,
            rivers: [River("5z"), River("9m 1m 2m"), River("7s 8s"), []], melds: [[], [], [], [HandTests.Hand("777s")]])));
    }

    [Fact]
    public void AGoAroundMissedWithACallInItNamesNoSource()
    {
        var log = new GameLog();
        const string Own = "123m 456p 789s 1122z";
        log.Observe(Table(Own, state: 15));
        log.Observe(Table(Own, state: 15, rivers: [River("5z"), [], [], []]));
        // Every river is one tile longer; the newest of Player 1 was called.
        Assert.Equal(["Play missed while the table could not be read: Player 1 discarded (not read); Player 2 discarded 9m; Player 3 discarded 7s; Player 4 discarded 1p",
                "Player 3 calls pon 222p"],
            log.Observe(Table(Own, state: 15, rivers: [[.. River("5z"), []], River("9m"), River("7s"), River("1p")], melds: [[], [], [HandTests.Hand("222p")], []])));
    }

    [Fact]
    public void ACallAndTheCallersDiscardInOneReadingKeepTheirOrder()
    {
        const string Own = "123m 456p 789s 1122z";
        // As the next player after a discard, and as the hand's first one.
        foreach (int first in new[] { 0, -1 })
        {
            var log = new GameLog();
            log.Observe(Table(Own, state: 15));
            if (first == 0) log.Observe(Table(Own, state: 15, rivers: [River("5z"), [], [], []]));
            int[][] own = first == 0 ? River("5z") : [];
            Assert.Equal(["Player 4 discards a tile that was called before it was read", "Player 2 calls pon 222p from Player 4", "Player 2 discards 7s"],
                log.Observe(Table(Own, state: 15, rivers: [own, River("7s"), [], [[]]], melds: [[], [HandTests.Hand("222p")], [], []])));
        }
    }

    [Fact]
    public void AHandFirstSeenInItsFirstGoAroundIsJoinedUnlessItsDealWasSeen()
    {
        var first = Table("123m 456p 789s 1122z", state: 15, rivers: [[], River("9m"), River("1s"), []]);
        Assert.StartsWith("Hand joined under way: ", Assert.Single(new GameLog().Observe(first)));
        var lines = Dealt().Observe(first);
        Assert.StartsWith("Hand starts: ", lines[0]);
        Assert.Equal(["Player 2 discards 9m", "Player 3 discards 1s"], lines[1..]);
    }

    [Fact]
    public void ATileWithItsEqualInTheHandIsNotSaidToBeTheDrawnOne()
    {
        var log = new GameLog();
        log.Observe(Table("123m 456p 789s 1122z", state: 15));
        log.Observe(Table("123m 456p 789s 1122z 2z", drawn: true));
        Assert.Equal(["Player 1 discards 2z (drawn tile or its equal in hand)"],
            log.Observe(Table("123m 456p 789s 1122z", state: 15, rivers: [River("2z"), [], [], []])));
    }

    [Fact]
    public void AnUnreadHonbaIsAQuestionMarkUntilItIsRead()
    {
        var log = new GameLog();
        var unread = new Standing([25000, 25000, 25000, 25000], Dealer: 1, Hand: 1, Sticks: 0, HonbaRead: false);
        Assert.StartsWith("Hand starts: East 2, honba ?, sticks 0", log.Observe(Table("123m 456p 789s 1122z", state: 15, standing: unread))[0]);
        Assert.Equal(["Honba now read: 2"], log.Observe(Table("123m 456p 789s 1122z", state: 15, standing: unread with { Honba = 2, HonbaRead = true })));
        Assert.Empty(log.Observe(Table("123m 456p 789s 1122z", state: 15, standing: unread with { Honba = 2, HonbaRead = true })));
    }

    [Fact]
    public void ASecondWinnersResultIsToldToo()
    {
        var log = new GameLog();
        var over = Table("123m 456p 789s 1122z", state: 29);
        log.Observe(over with { State = 15 });
        Assert.Equal(["Hand ends: Called Ron 1"], log.Observe(over, "Called Ron 1"));
        Assert.Empty(log.Observe(over, "Called Ron 1"));
        Assert.Equal(["Also: Called Ron 2"], log.Observe(over, "Called Ron 2"));
        Assert.Empty(log.Observe(over, "Called Ron 1"));
        Assert.Empty(log.Observe(over with { State = 27 }, "Called Ron 2"));
    }

    [Fact]
    public void AMatchThatClosesInTheMiddleOfAHandSaysSo()
    {
        var log = new GameLog();
        log.Observe(Table("123m 456p 789s 1122z", state: 15));
        log.Add(["  chooses"]);
        Assert.Equal(["  chooses", "Hand ends: the table closed", "Match ends: scores unread"], log.Finish([null, null, null, null]));
    }
}
