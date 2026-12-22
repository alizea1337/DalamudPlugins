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
    // o15=4: Tenpai's own highlight of slot 4 went out just before; o11: its answer to the call list. "win" is planned on the drawn
    // tile, "quad" on none.
    private static readonly Slot[] Twins = [new(3, 76004), new(4, 76005), new(5, 76005), new(6, 76006), new(7, 76007), new(13, 76068)];

    private static string Answer(string readings, string plan, long at)
    {
        var watch = new RaiseWatch();
        var steps = readings.Split("; ").Select(s => s.Split(' ')).ToArray();
        for (int i = 0; i < steps.Length; i++)
        {
            long from = long.Parse(steps[i][0]), to = i + 1 < steps.Length ? long.Parse(steps[i + 1][0]) : at + 1;
            int state = int.Parse(steps[i][1]);
            int[] raised = steps[i][2] == "-" ? [] : steps[i][2].Split(',').Select(int.Parse).ToArray();
            foreach (var input in steps[i].Where(p => p[0] == 'o'))
                if (input == "o11") watch.Restart(); else watch.Own(Twins.First(s => $"o15={s.Number}" == input), Twins);
            for (long now = from; now < to; now += 90) watch.Observe(8, state, raised, now, list: steps[i].Contains("L"));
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
