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

    [Fact]
    public void AMatchStartsByNamingThePlayersByTheirSeatsOnly()
    {
        var lines = new GameLog().Start();
        Assert.Contains(lines, l => l.Contains("Player 1 is this client's own seat") && l.Contains("turn order"));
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
        Assert.Equal(["Player 3 discards 1s", "Player 3 declares riichi"], riichi);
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
        Assert.Equal(["Hand starts: East ?, honba ?, sticks ?, dealer unknown; scores unknown; dora shown 3p; Player 1 holds 123m 456p 789s 1122z"],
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
        var lines = GameLog.Decision(turn, plan, look, engine: null, 7512, "autoplay on");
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
        Assert.Equal(["Match ends: scores 33000 / 25000 / 17000 / 25000 (Players 1-4), change +8000 / 0 / -8000 / 0 since the last hand started"],
            log.Finish([33000, 25000, 17000, 25000]));
        Assert.Equal(["Match ends: scores unread"], new GameLog().Finish([null, 25000, null, null]));
    }

    [Fact]
    public void TheEnginesOwnChoiceSaysWhyNoLookAheadDecided()
    {
        var turn = Board.Read(Table("123m 456p 789s 1122z 5z", drawn: true), out _, out _)!;
        var lines = GameLog.Decision(turn, Placement.Choose(turn), null, "the turn clock left no time", 3, "autoplay off");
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
            "  look-ahead (64 hands, 900 ms): pon win 31% deal-in 6% +900; pass win 30% deal-in 5% +850",
            "  chooses pass: the engine's choice, the look-ahead saw nothing clearly better; decided in 950 ms",
        ], GameLog.Decision(turn, look.Choice, look, null, 950, "autoplay on"));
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
        var log = new GameLog();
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
        Assert.Equal(["Dora shown: 3p 5s", "Player 1 declares a closed kan 1111m", "Player 1 draws 9p"], own.Observe(replaced));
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
}
