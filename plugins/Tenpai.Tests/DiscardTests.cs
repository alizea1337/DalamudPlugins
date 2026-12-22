using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public sealed class DiscardTests
{
    [Fact]
    public void ADiscardHighlightsTheTileByItsFaceThenCommitsItsSlotAsTheWindowDoes()
    {
        // The window's own discard, captured from manual play: [15, face] raises the tile (6 to 30), [7, slot] commits it;
        // the drawn tile is slot 13.
        Assert.Equal([15, 76004], DiscardInput.Highlight(new Slot(4, 76004)));
        Assert.Equal([7, 4], DiscardInput.Commit(new Slot(4, 76004)));
        Assert.Equal([15, 76068], DiscardInput.Highlight(new Slot(13, 76068)));
        Assert.Equal([7, 13], DiscardInput.Commit(new Slot(13, 76068)));
    }

    private static readonly Slot Planned = new(4, 76005);
    private static readonly Slot[] Hand = [new(3, 76004), Planned, new(5, 76006), new(13, 76068)];

    [Fact]
    public void TheCommitFollowsOnceTheGameShowsTheHighlight()
    {
        var steps = new DiscardSteps();
        Assert.Null(steps.Tile(8));
        steps.Highlighted(prompt: 8, Planned, now: 1000);
        Assert.Equal(Planned, steps.Tile(8));
        // The highlight belongs to its own prompt only.
        Assert.Null(steps.Tile(12));
        // The game has not taken the highlight yet: wait. State 30 says it has.
        Assert.Equal(Commit.Wait, steps.Next(6, Hand, 1090));
        Assert.Equal(Commit.Send, steps.Next(EmjState.Selecting, Hand, 1180));
        Assert.False(steps.Landing(8, 1180));
        steps.Committed(1180);
        Assert.True(steps.Landing(8, 2179));
        Assert.False(steps.Landing(8, 2180));
        Assert.False(steps.Landing(12, 1200));
        // Sent once: nothing more is sent for this prompt, whatever the table still shows.
        Assert.Equal(Commit.Sent, steps.Next(EmjState.Selecting, Hand, 1270));
        Assert.Equal(Commit.Sent, steps.Next(6, Hand, 9000));
    }

    [Fact]
    public void AHighlightTheGameNeverShowsIsCommittedAnywayAfterABound()
    {
        // The slot number alone names the tile, so a state that never reads 30 must not cost the turn; the log says so.
        var steps = new DiscardSteps();
        steps.Highlighted(8, Planned, 1000);
        Assert.Equal(Commit.Wait, steps.Next(6, Hand, 1599));
        Assert.Equal(Commit.Unseen, steps.Next(6, Hand, 1600));
    }

    [Fact]
    public void ASlotThatNoLongerShowsTheHighlightedTileIsNeverCommitted()
    {
        var steps = new DiscardSteps();
        steps.Highlighted(8, Planned, 1000);
        Slot[] moved = [new(3, 76004), new(4, 76006), new(13, 76068)];
        Assert.Equal(Commit.Wait, steps.Next(EmjState.Selecting, moved, 1200));
        Assert.Equal(Commit.Wait, steps.Next(EmjState.Selecting, [], 5000));
        // Another plan while the highlight stands changes nothing: the tile the game was told is the one committed.
        Assert.Equal(Commit.Send, steps.Next(EmjState.Selecting, Hand, 5100));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(30)]
    public void NoDiscardGoesOutBeforeTheCallListHadItsTimeToCome(int state)
    {
        Assert.True(DiscardInput.ListMayCome(state, options: 0, since: 0));
        Assert.True(DiscardInput.ListMayCome(state, 0, 799));
        // Bounded: an ordinary turn offers nothing and is played.
        Assert.False(DiscardInput.ListMayCome(state, 0, 800));
        // The list is there already, or the turn follows a call and has none.
        Assert.False(DiscardInput.ListMayCome(state, 2, 100));
        Assert.False(DiscardInput.ListMayCome(28, 0, 100));
    }

    [Fact]
    public void ATileThatIsAlreadyHighlightedIsNotHighlightedAgain()
    {
        // Asking for a highlighted tile again could lower it. The raise a turn opens with (state 6) is no highlight.
        Assert.True(DiscardInput.IsHighlighted(EmjState.Selecting, raised: [4], Planned));
        Assert.False(DiscardInput.IsHighlighted(6, [4], Planned));
        Assert.False(DiscardInput.IsHighlighted(EmjState.Selecting, [], Planned));
        Assert.False(DiscardInput.IsHighlighted(EmjState.Selecting, [13], Planned));
        // The player took it while the drawn tile still shows raised beside it.
        Assert.True(DiscardInput.IsHighlighted(EmjState.Selecting, [4, 13], Planned));
    }

    // Readings of one prompt, each held until the next; the last one is held for as long as told.
    private static RaiseWatch Watch(params (int State, int Selected, long Now)[] readings)
    {
        var watch = new RaiseWatch();
        foreach (var (state, selected, now) in readings) watch.Observe(8, state, Up(selected), now);
        return watch;
    }

    private static int[] Up(int slot) => slot < 0 ? [] : [slot];

    [Fact]
    public void TheRaiseTheTurnStartsWithIsTheGamesOwnAndNeverStopsAutoplay()
    {
        // 2026-12-21: the drawn tile (13) read as raised from the turn's first reading, in state 6, and autoplay handed every
        // turn over.
        Assert.False(Watch((6, 13, 0), (6, 13, 5000)).Blocked(Planned));
        // It settling down, or coming back, is no choice either.
        Assert.False(Watch((6, 13, 0), (6, -1, 100), (6, 13, 600), (6, 13, 5000)).Blocked(Planned));
        // A turn first seen with the game already selecting tells nothing about who raised the tile.
        Assert.False(Watch((30, 13, 0), (30, 13, 5000)).Blocked(Planned));
        // The game going on to selecting by itself as the turn opens is no choice.
        Assert.False(Watch((6, 13, 0), (30, 13, 500), (30, 13, 5000)).Blocked(Planned));
    }

    [Fact]
    public void ThePlayerTakingTheTileTheTurnOpenedWithIsAChoiceOnceTheGameIsSelecting()
    {
        // The drawn tile is raised from the start; the player taking it moves the game from 6 to 30.
        var watch = Watch((6, 13, 0), (6, 13, 2900), (30, 13, 3000));
        Assert.False(watch.Blocked(Planned));
        Assert.True(watch.Unsettled);
        watch.Observe(8, 30, [13], 3300);
        Assert.True(watch.Blocked(Planned));
        Assert.Equal(13, watch.Choice);
        // The drawn tile being the planned one, nothing is in the way.
        Assert.False(watch.Blocked(new Slot(13, 76068)));
    }

    [Fact]
    public void ATileTakenEarlyCountsOnceThePlayerLetsGoOfItAndTakesItAgain()
    {
        // Within the first second the game may have gone on to selecting by itself; back in 6 and in 30 again, it was an input.
        var watch = Watch((6, 13, 0), (30, 13, 700), (6, 13, 2000), (30, 13, 3000));
        Assert.True(watch.Unsettled);
        watch.Observe(8, 30, [13], 3300);
        Assert.True(watch.Blocked(Planned));
    }

    [Theory]
    [InlineData(28)]
    [InlineData(30)]
    public void ARaiseThatMovesToAnotherTileAndStaysIsThePlayerChoosing(int state)
    {
        // 28 is the own turn after a call: a tile can be taken there as well.
        var watch = Watch((state, -1, 0), (state, 6, 1000));
        // A raise that only flickers (an animation, a cursor passing over) is not held long enough; until it is, autoplay waits.
        Assert.False(watch.Blocked(Planned));
        Assert.True(watch.Unsettled);
        watch.Observe(8, state, [6], 1200);
        Assert.False(watch.Blocked(Planned));
        watch.Observe(8, state, [6], 1300);
        Assert.True(watch.Blocked(Planned));
        Assert.False(watch.Unsettled);
        Assert.Equal(6, watch.Choice);
        // The player raising the planned tile itself blocks nothing; with no tile planned (a win, a quad) any choice does.
        Assert.False(watch.Blocked(new Slot(6, 76007)));
        Assert.True(watch.Blocked(null));
        // Letting go of it gives the turn back to autoplay.
        watch.Observe(8, state, [], 1400);
        Assert.False(watch.Blocked(Planned));
        // Not at once: a tile the player has just discarded comes down as well, before the table shows it gone.
        Assert.True(watch.Unsettled);
        watch.Observe(8, state, [], 2399);
        Assert.True(watch.Unsettled);
        watch.Observe(8, state, [], 2400);
        Assert.False(watch.Unsettled);
        // A new prompt starts from what it first shows.
        watch.Observe(12, state, [6], 3000);
        Assert.False(watch.Blocked(Planned));
        Assert.False(watch.Blocked(null));
    }

    [Fact]
    public void ARaiseBeforeTheGameIsSelectingIsNoChoice()
    {
        // 6 is the turn before any tile is highlighted: a raise there (the drawn tile sliding in, a hover) is the game's.
        Assert.False(Watch((6, -1, 0), (6, 13, 100), (6, 13, 900)).Blocked(Planned));
    }

    [Fact]
    public void TheDrawnTileMayLiftOnlyAfterTheTurnsFirstReading()
    {
        // The first reading shows no tile up yet, the next one the drawn tile. It stays up beside the tile Tenpai then takes.
        Slot[] hand = [new(4, 76005), new(6, 76006), new(13, 76068)];
        var watch = Watch((6, -1, 0), (6, 13, 100), (6, 13, 1200));
        watch.Own(hand[0], hand);
        foreach (long now in new[] { 1300, 1500, 1800 })
        {
            watch.Observe(8, 30, [4, 13], now);
            Assert.False(watch.Unsettled);
            Assert.False(watch.Blocked(hand[0]));
        }
        // Another tile the player takes beside it still counts.
        watch.Observe(8, 30, [6, 13], 1900);
        watch.Observe(8, 30, [6, 13], 2200);
        Assert.True(watch.Blocked(hand[0]));
        // So does a quick pick after resting on the drawn tile, or on another one, as the turn opens.
        Assert.True(Watch((6, -1, 0), (6, 13, 100), (6, 7, 200), (30, 7, 300), (30, 7, 600)).Blocked(Planned));
    }

    [Fact]
    public void ADrawnWinIsNotHeldBackByTheDrawnTilesOwnRaise()
    {
        // The win's list comes late and the game goes on to selecting with it: the drawn tile, up all along, reads as taken.
        var watch = Watch((6, 13, 0), (6, 13, 1400), (30, 13, 1500), (30, 13, 1900));
        Assert.True(watch.Blocked(null));
        Assert.False(watch.Blocked(DiscardInput.Drawn([new(4, 76005), new(13, 76068)])));
        // Another tile the player took still comes before the win.
        Assert.True(Watch((6, 13, 0), (30, 6, 1500), (30, 6, 1900)).Blocked(DiscardInput.Drawn([new(4, 76005), new(13, 76068)])));
    }

    [Fact]
    public void AMovedRaiseThatGoesBackBeforeItHoldsStartsOver()
    {
        var watch = Watch((30, -1, 0), (30, 6, 100), (30, -1, 300), (30, 7, 350), (30, 7, 600));
        Assert.False(watch.Blocked(Planned));
        watch.Observe(8, 30, [7], 650);
        Assert.True(watch.Blocked(Planned));
    }

    [Fact]
    public void ARaiseThatNeverStopsMovingIsThePlayerAfterABound()
    {
        var watch = Watch((30, -1, 0));
        for (long now = 100; now < 2100; now += 200)
        {
            watch.Observe(8, 30, [(int)(now / 200) % 3], now);
            Assert.True(watch.Unsettled);
            Assert.False(watch.Blocked(Planned));
        }
        watch.Observe(8, 30, [9], 2100);
        Assert.False(watch.Unsettled);
        Assert.True(watch.Blocked(Planned));
    }

    [Fact]
    public void TheRaiseTenpaisOwnInputCausesIsNotThePlayers()
    {
        // The drawn tile is raised from the start; Tenpai highlights slot 4, whose twin sits in slot 5.
        Slot[] hand = [new(4, 76005), new(5, 76005), new(6, 76006), new(13, 76068)];
        RaiseWatch Told()
        {
            var watch = Watch((6, 13, 0), (6, 13, 4000));
            watch.Own(hand[0], hand);
            return watch;
        }
        // Its slot, its twin, the drawn tile still up beside it (two raised), or the drawn tile alone.
        foreach (int[] read in new int[][] { [4], [5], [4, 13], [5, 13], [13], [] })
        {
            var watch = Told();
            watch.Observe(8, 30, read, 4100);
            Assert.False(watch.Unsettled);
            watch.Observe(8, 30, read, 4900);
            Assert.False(watch.Blocked(hand[0]), $"read {string.Join(",", read)}");
        }
        // Another tile taken after it is the player's.
        var other = Told();
        other.Observe(8, 30, [6], 4100);
        other.Observe(8, 30, [6], 4400);
        Assert.True(other.Blocked(hand[0]));
        // The same while the drawn tile still shows raised beside it: Tenpai must not commit its own tile over that pick.
        var beside = Told();
        beside.Observe(8, 30, [6, 13], 4100);
        Assert.True(beside.Unsettled);
        beside.Observe(8, 30, [6, 13], 4400);
        Assert.Equal(6, beside.Choice);
        Assert.True(beside.Blocked(hand[0]));
    }

    [Fact]
    public void TenpaisOwnTileComingDownByItselfNeverHoldsTheTurn()
    {
        // The drawn tile is up from the start. Whatever the game does with the tile Tenpai took (for a riichi first, then for the
        // discard, then on its way to the river), that one alone says nothing about the player.
        var watch = Watch((6, 13, 0), (6, 13, 4000));
        watch.Own(Planned, Hand);
        watch.Observe(8, 30, [4, 13], 4100);
        watch.Observe(8, 30, [13], 4200);
        watch.Observe(8, 30, [13], 9000);
        Assert.False(watch.Blocked(Planned) || watch.Unsettled);
        // Any other tile taken meanwhile is the player's.
        watch.Observe(8, 30, [6, 13], 9100);
        watch.Observe(8, 30, [6, 13], 9400);
        Assert.True(watch.Blocked(Planned));
    }

    [Fact]
    public void ThePlannedTileTakenByThePlayerIsNoObstacleWhileTheDrawnOneIsStillUp()
    {
        var watch = new RaiseWatch();
        watch.Observe(8, 6, [13], 0);
        watch.Observe(8, 30, [4, 13], 3000);
        watch.Observe(8, 30, [4, 13], 3300);
        Assert.Equal(4, watch.Choice);
        Assert.False(watch.Blocked(Planned));
        // Two tiles taken at once cannot be told: the player's.
        watch.Observe(8, 30, [4, 6, 13], 3400);
        watch.Observe(8, 30, [4, 6, 13], 3700);
        Assert.True(watch.Blocked(Planned));
    }

    [Fact]
    public void WhatTheGameRaisesAfterTenpaisOwnCallIsNotThePlayers()
    {
        // Riichi pressed on the own turn: the game opens its tile selection (30) with the drawn tile still up.
        var watch = Watch((6, 13, 0), (6, 13, 5000));
        watch.Restart();
        // However long the game takes to get there.
        watch.Observe(8, 6, [13], 5016);
        watch.Observe(8, 30, [13], 6400);
        watch.Observe(8, 30, [13], 6500);
        Assert.False(watch.Unsettled);
        Assert.False(watch.Blocked(Planned));
        // The player taking another tile then still counts.
        watch.Observe(8, 30, [6], 6600);
        watch.Observe(8, 30, [6], 6900);
        Assert.True(watch.Blocked(Planned));
    }

    // One prompt as text: "ms state raised-slots", each reading repeated every 90 ms until the next. L: the call list is on screen.
    // o15=4: Tenpai's own highlight of slot 4 went out just before, k15=4: it was up already and none was sent; o11: Tenpai's answer
    // to the call list. p15=4: the window took the
    // player's highlight of slot 4 or its twin; p7: another input of theirs. "win" is planned on the drawn tile, "quad" on none.
    private static readonly Slot[] Twins = [new(3, 76004), new(4, 76005), new(5, 76005), new(6, 76006), new(7, 76007), new(13, 76068)];

    private static Heard Input(string input) => input.StartsWith("15=")
        ? new(15, Twins.Where(s => s.Icon == Twins.First(t => $"15={t.Number}" == input).Icon).Select(s => s.Number).ToArray())
        : new(int.Parse(input), []);

    private static string Answer(string readings, string plan, long at, bool taught = false, bool deaf = false)
    {
        var watch = new RaiseWatch();
        // A turn before it that nobody touched, with the tile in slot 7 taken as it opened: a cursor rests there.
        for (long now = -20000; taught && now < -8000; now += 90)
        {
            watch.Hear(4, now == -20000 ? [Input("15=7")] : [], now);
            watch.Observe(4, EmjState.Selecting, [7, 13], now);
        }
        var steps = readings.Split("; ").Select(s => s.Split(' ')).ToArray();
        for (int i = 0; i < steps.Length; i++)
        {
            long from = long.Parse(steps[i][0]), to = i + 1 < steps.Length ? long.Parse(steps[i + 1][0]) : at + 1;
            int state = int.Parse(steps[i][1]);
            int[] raised = steps[i][2] == "-" ? [] : steps[i][2].Split(',').Select(int.Parse).ToArray();
            foreach (var input in steps[i].Where(p => p[0] is 'o' or 'k'))
                if (input == "o11") watch.Restart(); else watch.Own(Twins.First(s => $"15={s.Number}" == input[1..]), Twins, sent: input[0] == 'o');
            watch.Hear(8, steps[i].Where(p => p[0] == 'p').Select(p => Input(p[1..])), from);
            for (long now = from; now < to; now += 90) watch.Observe(8, state, raised, now, list: steps[i].Contains("L"), deaf: deaf);
        }
        Slot? tile = plan switch { "win" => Twins[^1], "quad" => null, _ => Twins.First(s => $"{s.Number}" == plan) };
        return watch.Blocked(tile, win: plan == "win") ? $"held {watch.Choice}" : watch.Unsettled ? "wait" : "go";
    }

    [Theory]
    // The call list lifts the drawn tile and takes the game on to selecting: what is up as it comes is nobody's choice.
    [InlineData("0 6 7,13; 1500 30 7,13 L", "win", 6000, "go")]
    [InlineData("0 6 7; 1500 30 7 L", "win", 6000, "go")]
    [InlineData("0 6 13; 1500 30 13 L", "4", 6000, "go")]
    [InlineData("0 6 13; 1500 30 13 L", "quad", 6000, "go")]
    [InlineData("0 6 7,13; 1500 30 7,13 L", "4", 6000, "go")]
    // The state and the list need not show in the same reading.
    [InlineData("0 6 13; 1500 6 13 L; 1700 30 13 L", "4", 6000, "go")]
    [InlineData("0 6 13; 1500 30 13; 1700 30 13 L", "quad", 6000, "go")]
    // Tenpai's own tile stays its own when the list comes after it.
    [InlineData("0 6 13; 4000 6 13 o15=4; 4100 30 13 L; 4300 30 4,13 L", "4", 4900, "go")]
    // Another tile taken before the list still counts, except against the win, which it can't have been an answer to.
    [InlineData("0 6 13; 1000 30 6,13; 1200 30 6,13 L", "4", 4000, "held 6")]
    [InlineData("0 6 13; 1000 30 6,13; 1200 30 6,13 L", "win", 4000, "go")]
    // The drawn tile taken well before it counts too.
    [InlineData("0 6 13; 1500 30 13; 2500 30 13 L", "quad", 6000, "held 13")]
    // One taken once the list is up holds the win as well, also when the list can't be read for a moment.
    [InlineData("0 6 13; 1500 30 13 L; 2500 30 6,13 L", "win", 4000, "held 6")]
    [InlineData("0 6 13; 1500 30 13 L; 2500 30 6,13 L; 3000 30 6,13; 3100 30 6,13 L", "win", 4000, "held 6")]
    // Tenpai's riichi answered the list.
    [InlineData("0 6 13; 1500 30 13 L; 2500 30 13 o11; 3000 30 13", "4", 4000, "go")]
    [InlineData("0 6 13; 1500 30 13 L; 2500 30 13 o11; 3000 30 6,13", "4", 4000, "held 6")]
    public void WhatTheCallListBringsUpIsNoChoiceAndAWinWaitsOnlyForATileTakenAfterIt(string readings, string plan, long at, string answer) =>
        Assert.Equal(answer, Answer(readings, plan, at));

    [Theory]
    // At once, and wherever the table's own signs say nothing: within the turn's first second, on a turn that opens in 30,
    // before the game is selecting, and between Tenpai's highlight and its commit.
    [InlineData("0 6 -; 300 6 13; 900 30 13 p15=13", "4", 5000, "held 13")]
    [InlineData("0 6 13; 900 30 13 p15=13", "13", 5000, "go")]
    [InlineData("0 30 13; 700 30 13 p15=13", "4", 5000, "held 13")]
    [InlineData("0 6 13; 1000 6 6,13 p15=6", "4", 6000, "held 6")]
    [InlineData("0 28 -; 1000 28 6 p15=6", "4", 1000, "held 6")]
    [InlineData("0 6 13; 4000 6 13 o15=4; 4100 30 4,13; 4300 30 13 p15=13", "4", 4400, "held 13")]
    // The planned tile, or its twin: played on once the player's hands are off for a second.
    [InlineData("0 6 13; 1000 30 4,13 p15=4", "4", 1500, "wait")]
    [InlineData("0 6 13; 1000 30 4,13 p15=4", "4", 2100, "go")]
    [InlineData("0 6 13; 1000 30 5,13 p15=4", "4", 2100, "go")]
    // Another one the table shows taken after it counts too.
    [InlineData("0 6 13; 1000 30 4,13 p15=4; 3000 30 6,13", "4", 3500, "held 6")]
    // Put down again, the drawn tile included, which stays up by itself; or never shown at all.
    [InlineData("0 6 13; 1000 30 6 p15=6; 2000 6 13", "4", 2900, "wait")]
    [InlineData("0 6 13; 1000 30 6 p15=6; 2000 6 13", "4", 3200, "go")]
    [InlineData("0 6 13; 1000 30 13 p15=13; 2000 6 13", "4", 3200, "go")]
    [InlineData("0 6 13; 1000 6 13 p15=6", "4", 2800, "held 6")]
    [InlineData("0 6 13; 1000 6 13 p15=6", "4", 4200, "go")]
    // Any other input of the player's keeps Tenpai's hands off for a second; one the window sends by itself doesn't.
    [InlineData("0 6 13; 3000 6 13 p7", "4", 3800, "wait")]
    [InlineData("0 6 13; 3000 6 13 p7", "4", 4100, "go")]
    [InlineData("0 6 13; 3000 6 13 p8", "4", 3800, "go")]
    // A win waits only for a tile taken once its list is up, every other call for one taken before it as well.
    [InlineData("0 6 13; 900 30 6,13 p15=6; 1500 30 6,13 L", "win", 4000, "go")]
    [InlineData("0 6 7,13; 1500 30 7,13 L p15=7", "win", 4000, "go")]
    [InlineData("0 6 13; 900 30 6,13 p15=6; 1500 30 6,13 L", "4", 4000, "held 6")]
    [InlineData("0 6 13; 1500 30 13 L; 2500 30 6,13 L p15=6", "win", 2600, "held 6")]
    [InlineData("0 6 13; 1500 30 13 L; 2500 30 13 o11; 3000 30 6,13 p15=6", "4", 3100, "held 6")]
    // Nor for one taken faster after its list than anybody answers one, whether the tile was up already or not.
    [InlineData("0 6 7,13; 270 6 7,13 L; 360 30 7,13 L p15=7", "win", 1300, "wait")]
    [InlineData("0 6 7,13; 270 6 7,13 L; 360 30 7,13 L p15=7", "win", 6000, "go")]
    [InlineData("0 6 13; 270 6 13 L; 360 30 7,13 L p15=7", "win", 6000, "go")]
    [InlineData("0 6 7,13; 1500 6 7,13 L; 1590 30 7,13 L p15=7", "win", 6000, "go")]
    [InlineData("0 6 7,13; 1500 6 7,13 L; 1800 30 7,13 L p15=7", "win", 6000, "held 7")]
    // In the turn's first second the game itself may take a tile that is up: only one that goes up then, or later, is a hand's.
    [InlineData("0 6 7,13; 90 6 7,13 L; 900 30 7,13 L p15=7", "win", 6000, "go")]
    [InlineData("0 6 13; 90 6 13 L; 900 30 6,13 L p15=6", "win", 6000, "held 6")]
    [InlineData("0 6 7,13; 90 6 7,13 L; 1000 30 7,13 L p15=7", "win", 6000, "held 7")]
    // Clicked again to put it down: the drawn tile too, though it stays up by itself, and in one reading with the state.
    [InlineData("0 6 13; 1000 30 13 p15=13; 2000 6 13 p15=13", "4", 2900, "wait")]
    [InlineData("0 6 13; 1000 30 13 p15=13; 2000 6 13 p15=13", "4", 3100, "go")]
    [InlineData("0 6 13; 1000 30 6 p15=6; 2000 6 13 p15=6", "4", 3100, "go")]
    // Clicked again and still taken; another one clicked before the game shows it.
    [InlineData("0 6 13; 1000 30 6,13 p15=6; 2000 30 6,13 p15=6", "4", 9000, "held 6")]
    [InlineData("0 6 13; 1000 30 6,13 p15=6; 1500 30 6,13 L; 2500 30 6,13 L p15=6", "win", 9000, "held 6")]
    [InlineData("0 6 13; 1000 30 13 p15=13; 2000 6 6,13 p15=6", "4", 9000, "held 6")]
    // The drawn tile taken, which the game never went on to selecting with: its being up says nothing.
    [InlineData("0 6 13; 1000 6 13 p15=13", "4", 2800, "held 13")]
    [InlineData("0 6 13; 1000 6 13 p15=13", "4", 4200, "go")]
    public void ATileThePlayersInputTakesIsAChoiceWhateverTheTableShows(string readings, string plan, long at, string answer) =>
        Assert.Equal(answer, Answer(readings, plan, at));

    [Theory]
    // Slot 7 is under a cursor known to rest there, or not known to. After Tenpai's riichi or pass the game goes on to selecting
    // by itself and may take that tile with it, as when a turn opens; nobody answers within 300 ms.
    [InlineData("0 6 7,13; 450 6 7,13 L; 3000 6 7,13 o11; 3090 30 7,13 p15=7", "go", "go")]
    [InlineData("0 6 7,13; 450 6 7,13 L; 3000 6 7,13 o11; 3500 30 7,13 p15=7", "go", "held 7")]
    [InlineData("0 6 7,13; 450 6 7,13 L; 3000 6 7,13 o11; 4100 30 7,13 p15=7", "held 7", "held 7")]
    // Another tile than what was up is the player's.
    [InlineData("0 6 7,13; 450 6 7,13 L; 3000 6 7,13 o11; 3090 6 7,13; 3180 30 6,13 p15=6", "held 6", "held 6")]
    [InlineData("0 6 7,13; 450 6 7,13 L; 3090 30 6,13 o11 p15=6", "held 6", "held 6")]
    // The same as the call list comes late, but only for a cursor known to rest there, and no later than 300 ms.
    [InlineData("0 6 7,13; 1500 6 7,13 L; 1590 30 7,13 L p15=7", "go", "held 7")]
    [InlineData("0 6 7,13; 1500 6 7,13 L; 1800 30 7,13 L p15=7", "held 7", "held 7")]
    [InlineData("0 6 7,13; 1500 6 7,13 L; 1590 30 6,13 L p15=6", "held 6", "held 6")]
    [InlineData("0 6 7,13; 1500 30 6,13 L p15=6", "held 6", "held 6")]
    // Taken before the list it was not the list's doing.
    [InlineData("0 6 7,13; 1400 30 7,13 p15=7; 1500 30 7,13 L", "held 7", "held 7")]
    // Tenpai's own highlight takes the game on to selecting too.
    [InlineData("0 6 7,13; 2000 6 7,13 o15=4; 2090 30 4,7,13 p15=7", "go", "held 7")]
    [InlineData("0 6 7,13; 2000 6 7,13 o15=4; 2090 30 4,7,13; 2400 30 4,7,13 p15=7", "held 7", "held 7")]
    [InlineData("0 6 7,13; 2000 6 7,13 o15=4; 2090 30 4,6,13 p15=6", "held 6", "held 6")]
    // One that went up only after the turn's first reading is the cursor's all the same.
    [InlineData("0 6 13; 90 6 7,13; 2000 6 7,13 o15=4; 2090 30 4,7,13 p15=7", "go", "held 7")]
    // The drawn tile is up by itself: with another tile up beside it, the cursor doesn't rest there.
    [InlineData("0 6 7,13; 2000 6 7,13 o15=4; 2090 30 4,7,13 p15=13", "held 13", "held 13")]
    // Tenpai's own tile beside it says nothing about the cursor.
    [InlineData("0 6 13; 2000 6 13 o15=4; 2090 30 4,13; 2180 30 4,13 p15=13", "go", "held 13")]
    // The player had raised the planned tile, so nothing was sent for it.
    [InlineData("0 6 7,13; 1000 30 4,7,13 p15=4; 2100 30 4,7,13 k15=4; 2190 30 7,13 p15=7", "held 7", "held 7")]
    public void WhatTheGameTakesByItselfAfterTheListOrTenpaisAnswerIsNoChoice(string readings, string resting, string unknown)
    {
        Assert.Equal(resting, Answer(readings, "4", 9000, taught: true));
        Assert.Equal(unknown, Answer(readings, "4", 9000));
    }

    [Theory]
    // The drawn tile taken with the call list up shows only as the game goes on to selecting. The window's inputs would name it; where
    // they can't be heard, that alone counts, except right after the list, which can take the game on by itself.
    [InlineData("0 6 13; 450 6 13 L; 3000 30 13 L", "go", "held 13")]
    [InlineData("0 6 13; 1500 6 13 L; 2200 30 13 L", "go", "held 13")]
    [InlineData("0 6 13; 1500 6 13 L; 1700 30 13 L", "go", "go")]
    // Nor in the turn's first second.
    [InlineData("0 6 13 L; 700 30 13 L", "go", "go")]
    [InlineData("0 6 13; 90 6 13 L; 700 30 13 L", "go", "go")]
    public void WhereTheInputsCannotBeHeardWhatTheTableShowsDecides(string readings, string heard, string deaf)
    {
        Assert.Equal(heard, Answer(readings, "4", 9000));
        Assert.Equal(deaf, Answer(readings, "4", 9000, deaf: true));
    }

    [Theory]
    // Slots 4 and 5 show the same face, and so do 7 and 13 here. The player took one of them, which the game shows up in 30:
    // that one is committed as it is, since asking for its face again could lower it.
    [InlineData("1000 30 5,13 p15=4", 4, 5)]
    [InlineData("1000 30 4,13 p15=4", 5, 4)]
    [InlineData("1000 30 13 p15=7", 7, 13)]
    [InlineData("1000 30 7,13 p15=7", 13, 13)]
    // The planned tile itself is up, no twin is, or the game isn't selecting.
    [InlineData("1000 30 4,5,13 p15=4", 4, 4)]
    [InlineData("1000 30 5,13 p15=4", 6, 6)]
    [InlineData("1000 6 5,13 p15=4", 4, 4)]
    // Up without an input of the player's: the drawn tile stays up by itself.
    [InlineData("1000 30 13", 7, 7)]
    // Let go of again.
    [InlineData("1000 30 5,13 p15=4; 2000 6 13", 4, 4)]
    public void ATwinThePlayerRaisedIsDiscardedInPlaceOfThePlannedTile(string after, int planned, int discarded)
    {
        Slot[] hand = [new(4, 76005), new(5, 76005), new(6, 76006), new(7, 76068), new(13, 76068)];
        var watch = new RaiseWatch();
        foreach (var step in $"0 6 13; {after}".Split("; ").Select(s => s.Split(' ')))
        {
            long at = long.Parse(step[0]);
            int icon = step.Length > 3 ? hand.First(s => step[3] == $"p15={s.Number}").Icon : 0;
            if (icon != 0) watch.Hear(8, [new(15, hand.Where(s => s.Icon == icon).Select(s => s.Number).ToArray())], at);
            for (long now = at; now < at + 1000; now += 90) watch.Observe(8, int.Parse(step[1]), step[2].Split(',').Select(int.Parse).ToArray(), now);
        }
        Assert.Equal([7, discarded], DiscardInput.Commit(watch.Twin(hand.First(s => s.Number == planned), hand)));
    }

    [Fact]
    public void ARaisedTwinNeedsNoHighlight()
    {
        var watch = new RaiseWatch();
        watch.Observe(8, 6, [13], 0);
        watch.Hear(8, [Input("15=4")], 1000);
        for (long now = 1000; now < 2200; now += 90) watch.Observe(8, 30, [5, 13], now);
        Assert.False(watch.Blocked(Twins[1]) || watch.Unsettled);
        Assert.True(DiscardInput.IsHighlighted(30, [5, 13], watch.Twin(Twins[1], Twins)));
    }

    [Fact]
    public void AnInputHeardWhileTheTableCouldNotBeReadCountsForItsTurnOnly()
    {
        var watch = new RaiseWatch();
        watch.Observe(8, EmjState.Others, [], 0);
        watch.Hear(12, [Input("15=6")], 5000);
        // The first reading of the turn comes a little later.
        watch.Observe(12, EmjState.Selecting, [6, 13], 5300);
        Assert.True(watch.Blocked(Planned));
        watch.Observe(16, EmjState.OwnTurn, [13], 20000);
        Assert.False(watch.Blocked(Planned) || watch.Unsettled);
    }

    [Theory]
    // A cursor rests on slot 7 and the game highlights that tile by itself as each turn opens: a turn nobody plays shows it at once.
    [InlineData(false, "held 7", "go", "go")]
    // A player who takes a tile at once and discards it a little later is there: the next one counts too. Twice running is the cursor.
    [InlineData(true, "held 7", "held 7", "go")]
    public void ATileTakenAsTheTurnOpensAndNotTouchedForLongIsARestingCursor(bool discards, string one, string two, string three)
    {
        var watch = new RaiseWatch();
        string Turn(long prompt, long from)
        {
            string answer = "";
            for (long now = from; now < from + 9000; now += 90)
            {
                if (now == from + 90) watch.Hear(prompt, [Input("15=7")], now);
                watch.Observe(prompt, now < from + 180 ? EmjState.OwnTurn : EmjState.Selecting, [7, 13], now);
                if (now == from + 4950) answer = watch.Blocked(Planned) ? $"held {watch.Choice}" : watch.Unsettled ? "wait" : "go";
            }
            // The discard is heard with the next prompt already open.
            if (discards) watch.Hear(prompt + 4, [Input("7")], from + 9000);
            return answer;
        }
        Assert.Equal(one, Turn(8, 0));
        Assert.Equal(two, Turn(16, 20000));
        Assert.Equal(three, Turn(24, 40000));
    }

    // One own turn after another as "taken touched how": when the tile in slot 7 is taken and when the player does something
    // about it, in milliseconds into the turn, and what: 7 discards, 15=6 takes another tile, down puts it down. A fourth word is
    // when Tenpai highlights that tile itself. "-" is a turn with nothing taken.
    private static string AfterTurns(string turns, int state)
    {
        var watch = new RaiseWatch();
        long prompt = 8, start = 0;
        string answer = "";
        foreach (var turn in turns.Split("; ").Append("0 15000 7").Select(t => t.Split(' ')))
        {
            long taken = turn[0] == "-" ? -1 : long.Parse(turn[0]), touched = turn[0] == "-" ? 9000 : long.Parse(turn[1]);
            string how = turn[0] == "-" ? "7" : turn[2];
            for (long into = 0; into <= touched + 500; into += 100)
            {
                watch.Hear(prompt, into == taken ? [Input("15=7")] : into == touched && how != "down" ? [Input(how)] : [], start + into);
                if (turn.Length > 3 && into == long.Parse(turn[3])) watch.Own(Twins[4], Twins);
                bool down = into >= touched && how == "down";
                watch.Observe(prompt, down ? EmjState.OwnTurn : state, down ? [13] : [7, 13], start + into);
                if (into <= touched - 100) answer = watch.Blocked(Planned) ? $"held {watch.Choice}" : watch.Unsettled ? "wait" : "go";
            }
            // The other players' turns, one of them with a call on offer.
            for (int other = 1; other <= 3; other++)
            {
                watch.Hear(prompt + 4 * other, [], start + 16000 + 1000 * other);
                if (other == 2) watch.Observe(prompt + 4 * other, EmjState.Others, [], start + 16000 + 1000 * other, list: true);
            }
            prompt += 16;
            start += 60000;
        }
        return answer;
    }

    [Theory]
    // The turn is handed over and the player plays it, whichever way: known from the third turn on, and not before that.
    [InlineData("0 13500 7", "held 7")]
    [InlineData("0 13500 7; 0 13500 7", "go")]
    [InlineData("0 13500 15=6; 0 13500 15=6", "go")]
    [InlineData("0 13500 down; 0 13500 down", "go")]
    // Eight seconds untouched, counted from when the tile was taken, in each of the two.
    [InlineData("900 9000 7; 900 9000 7", "go")]
    [InlineData("900 8800 7; 900 9000 7", "held 7")]
    [InlineData("900 9000 7; 900 8800 7", "held 7")]
    // Tenpai's own tile, which it couldn't discard.
    [InlineData("0 13500 7 2000; 0 13500 7 2000", "held 7")]
    // Not as the turn opened.
    [InlineData("1000 13500 7; 1000 13500 7", "held 7")]
    // Not running: a turn between them was played soon, or nothing was taken in it.
    [InlineData("0 13500 7; 0 3000 7; 0 13500 7", "held 7")]
    [InlineData("0 13500 7; -; 0 13500 7", "held 7")]
    public void ATileLeftAloneForEightSecondsInTwoTurnsRunningIsARestingCursorWhateverThePlayerDoesThen(string turns, string next)
    {
        Assert.Equal(next, AfterTurns(turns, EmjState.Selecting));
        Assert.Equal(next, AfterTurns(turns, EmjState.OwnTurn));
    }

    [Theory]
    // The drawn tile is taken in two turns running, and no discard is heard. All in milliseconds into the turn: when the tile is
    // taken, when the call list comes (0: never), from when on the table can be read and when the turn is over; then the same of
    // the second turn. Only a tile taken as the turn itself opened can be a resting cursor's.
    [InlineData(500, 0, 0, 12000, 500, 0, "go")]
    [InlineData(999, 0, 0, 12000, 500, 0, "go")]
    [InlineData(1000, 0, 0, 12000, 500, 0, "held 13")]
    // Right after a call list that came late, it was taken well into the turn: a hand is at the table.
    [InlineData(3500, 3000, 0, 12000, 500, 0, "held 13")]
    [InlineData(3500, 3000, 3000, 12000, 500, 0, "held 13")]
    [InlineData(3500, 3000, 0, 12000, 3500, 3000, "held 13")]
    // The same with a cursor known to rest there.
    [InlineData(500, 0, 0, 12000, 3500, 3000, "held 13")]
    // No turn's time is up this soon: somebody discarded, heard or not.
    [InlineData(500, 0, 0, 6000, 500, 0, "held 13")]
    public void OnlyATileTakenAsAWholeTurnOpensTeachesThatACursorRests(long taken, long list, long readable, long over,
        long takenNext, long listNext, string next)
    {
        var watch = new RaiseWatch();
        string Turn(long prompt, long from, long taken, long list, long readable)
        {
            string answer = "";
            for (long into = 0; into < over; into++)
            {
                if (into % 90 != 0 && into != taken) continue;
                bool up = list != 0 && into >= list;
                watch.Hear(prompt, into == taken ? [Input("15=13")] : [], from + into);
                if (into >= readable) watch.Observe(prompt, into >= taken || up ? EmjState.Selecting : EmjState.OwnTurn, [13], from + into, up);
                if (into <= taken + 1800) answer = watch.Blocked(Planned) ? $"held {watch.Choice}" : watch.Unsettled ? "wait" : "go";
            }
            return answer;
        }
        Assert.Equal("held 13", Turn(8, 0, taken, list, readable));
        Assert.Equal(next, Turn(16, 20000, takenNext, listNext, 0));
    }

    [Fact]
    public void ATileTakenRightAfterTenpaisAnswerTeachesNothingAboutACursorEither()
    {
        // Tenpai passes a riichi three seconds into the turn, and the player takes the drawn tile at once.
        var watch = new RaiseWatch();
        for (long now = 0; now < 12000; now += 90)
        {
            if (now == 2970) watch.Restart();
            watch.Hear(8, now == 3510 ? [Input("15=13")] : [], now);
            watch.Observe(8, now < 2970 ? EmjState.OwnTurn : EmjState.Selecting, [13], now, list: now is >= 1980 and < 2970);
        }
        Assert.True(watch.Blocked(Planned));
        for (long now = 20000; now < 22000; now += 90)
        {
            watch.Hear(16, now == 20090 ? [Input("15=13")] : [], now);
            watch.Observe(16, now < 20090 ? EmjState.OwnTurn : EmjState.Selecting, [13], now);
        }
        Assert.True(watch.Blocked(Planned));
    }

    [Fact]
    public void OnceATileTakenAfterACallWentOnToSelectingARaiseThatStaysBeforeItIsOnlyAHover()
    {
        var watch = new RaiseWatch();
        void Hold(long prompt, int state, int[] raised, long from, long to) { for (long now = from; now <= to; now += 90) watch.Observe(prompt, state, raised, now); }
        // Not known yet: held, as a tile taken might stay in 28.
        Hold(8, EmjState.AfterCall, [], 0, 500);
        Hold(8, EmjState.AfterCall, [6], 590, 4000);
        Assert.True(watch.Blocked(Planned));
        // Tenpai's own highlight after a call goes on to 30: the player's, the same input, would as well.
        Hold(16, EmjState.AfterCall, [], 20000, 21000);
        watch.Own(Planned, Twins);
        Hold(16, EmjState.Selecting, [4], 21090, 21500);
        Hold(24, EmjState.AfterCall, [], 40000, 40500);
        Hold(24, EmjState.AfterCall, [6], 40590, 44000);
        Assert.False(watch.Blocked(Planned) || watch.Unsettled);
        // Shown in 30 it is the player's.
        Hold(24, EmjState.Selecting, [6], 44090, 44500);
        Assert.True(watch.Blocked(Planned));
    }

    [Fact]
    public void TheDiscardIsConfirmedByTheTileThatLandsInTheOwnRiver()
    {
        var check = new DiscardCheck();
        Assert.Equal(Landing.None, check.Observe([[3]], 0));
        check.Sent(kind: 9, riverSlots: 1, now: 100);
        Assert.Equal(Landing.Waiting, check.Observe([[3]], 300));
        Assert.Equal(Landing.Landed, check.Observe([[3], [9]], 600));
        Assert.Equal(Landing.None, check.Observe([[3], [9]], 700));
    }

    [Fact]
    public void ADifferentTileInTheRiverIsAWrongDiscardOnceTwoReadingsAgree()
    {
        var check = new DiscardCheck();
        check.Sent(kind: 9, riverSlots: 0, now: 0);
        Assert.True(check.Pending);
        Assert.Equal(Landing.Waiting, check.Observe([[10]], 400));
        Assert.Equal(Landing.Waiting, check.Observe([[10]], 500));
        Assert.Equal(Landing.Wrong, check.Observe([[10]], 600));
        Assert.Equal(10, check.LastSeen);
        Assert.False(check.Pending);
    }

    [Fact]
    public void AStaleFaceThatTurnsIntoThePlannedTileIsALanding()
    {
        var check = new DiscardCheck();
        check.Sent(kind: 9, riverSlots: 0, now: 0);
        Assert.Equal(Landing.Waiting, check.Observe([[10]], 400));
        Assert.Equal(Landing.Landed, check.Observe([[9]], 450));
    }

    [Fact]
    public void ARiverThatJumpsByMoreThanOneTileCannotBeJudged()
    {
        var check = new DiscardCheck();
        // One short reading at send time (a flickering node) must not make an old discard look wrong.
        check.Sent(kind: 9, riverSlots: 1, now: 0);
        Assert.Equal(Landing.Unseen, check.Observe([[3], [4], [9]], 400));
    }

    [Fact]
    public void AClaimedDiscardWithoutAFaceCannotBeCheckedAndANewHandEndsTheCheck()
    {
        var check = new DiscardCheck();
        check.Sent(kind: 9, riverSlots: 2, now: 0);
        Assert.Equal(Landing.Landed, check.Observe([[1], [2], []], 400));
        check.Sent(kind: 9, riverSlots: 2, now: 1000);
        // A new deal empties the river: nothing to compare.
        Assert.Equal(Landing.Unseen, check.Observe([], 1200));
    }

    [Fact]
    public void ADiscardThatNeverLandsIsReportedOnceAfterFiveSeconds()
    {
        var check = new DiscardCheck();
        check.Sent(kind: 9, riverSlots: 0, now: 0);
        Assert.Equal(Landing.Waiting, check.Observe([], 4999));
        Assert.Equal(Landing.Unseen, check.Observe([], 5000));
        Assert.Equal(Landing.None, check.Observe([], 5100));
    }
}

public sealed class AimTests
{
    [Fact]
    public void RiichiOutlinesItsLineWhileTheCallListShowsThenTheTile()
    {
        Assert.Equal(Aim.Option, Aiming.Of(Call.Riichi, options: 2));
        Assert.Equal(Aim.Tile, Aiming.Of(Call.Riichi, options: 0));
        Assert.Equal(Aim.Tile, Aiming.Of(Call.Discard, options: 0));
        Assert.Equal(Aim.Option, Aiming.Of(Call.Pon, options: 3));
        Assert.Equal(Aim.Option, Aiming.Of(Call.Pass, options: 2));
        Assert.Equal(Aim.None, Aiming.Of(Call.Next, options: 0));
    }
}
