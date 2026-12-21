using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public class DefenceTests
{
    private static int T(string tile) => HandTests.Hand(tile)[0];
    private static readonly int[] Nothing = new int[34];

    [Fact]
    public void RiichiIsReadyAndOpenHandsLateInTheHandAreLikelierThanEarlyClosedOnes()
    {
        Assert.Equal(1, Defence.Ready(new Opponent(HandTests.Hand("19m"), 0, true)));
        double early = Defence.Ready(new Opponent(HandTests.Hand("19m 1z"), 0, false));
        double late = Defence.Ready(new Opponent(HandTests.Hand("19m 1z 9p 2z 1s 9s 3z 4z 8m 5p 4s"), 0, false));
        double open = Defence.Ready(new Opponent(HandTests.Hand("19m 1z 9p 2z 1s 9s 3z 4z 8m 5p 4s"), 2, false));
        double threeSets = Defence.Ready(new Opponent(HandTests.Hand("19m 1z 9p 2z 1s 9s 3z 4z 8m 5p 4s"), 3, false));
        Assert.True(early < 0.05);
        Assert.True(late >= early);
        Assert.True(open > late);
        Assert.True(threeSets > open);
        Assert.True(threeSets < 1);
    }

    [Fact]
    public void SafetyFollowsGenbutsuSujiAndHonoursSeen()
    {
        var riichi = new Opponent(HandTests.Hand("4m 1z"), 0, true);
        Assert.Equal(0, Defence.Danger(T("4m"), riichi, Nothing));
        // 1m and 7m are suji of a discarded 4m; a live middle tile is the most dangerous.
        Assert.True(Defence.Danger(T("1m"), riichi, Nothing) < Defence.Danger(T("1p"), riichi, Nothing));
        Assert.True(Defence.Danger(T("7m"), riichi, Nothing) < Defence.Danger(T("7p"), riichi, Nothing));
        Assert.True(Defence.Danger(T("5p"), riichi, Nothing) > Defence.Danger(T("1p"), riichi, Nothing));
        int[] seen = new int[34];
        seen[T("2z")] = 3;
        Assert.True(Defence.Danger(T("2z"), riichi, seen) < Defence.Danger(T("3z"), riichi, Nothing));
        // No chance: all four 4p are visible, so no two-sided wait 4p-5p can be waiting on 3p... or 6p via 4p-5p.
        int[] wall = new int[34];
        wall[T("4p")] = 4;
        Assert.True(Defence.Danger(T("3p"), riichi, wall) < Defence.Danger(T("3p"), riichi, Nothing));
    }

    [Fact]
    public void RiskCombinesEveryOpponentByHowLikelyTheyAreReady()
    {
        Opponent[] table = [new(HandTests.Hand("4m"), 0, true), new([], 0, false)];
        Assert.Equal(0, Defence.Risk(T("4m"), table, Nothing), 3);
        Assert.True(Defence.Risk(T("5p"), table, Nothing) > Defence.Risk(T("1m"), table, Nothing));
        Assert.Equal(0, Defence.Risk(T("5p"), [new([], 0, false)], Nothing), 3);
    }

    [Fact]
    public void FoldsWhenFarAwayButPushesAReadyHand()
    {
        var far = HandTests.Hand("12479m 1368p 238s 17z").Select(i => new Tile(i)).ToArray();
        Opponent[] riichi = [new(HandTests.Hand("2m"), 0, true)];
        var fold = Adviser.Rank(far, [1], opponents: riichi);
        Assert.True(fold[0].Defensive);
        Assert.Equal(1, fold[0].Index);
        var ready = HandTests.Hand("123456m 789p 45s 22z 7z").Select(i => new Tile(i)).ToArray();
        var push = Adviser.Rank(ready, [T("2m")], opponents: [new(HandTests.Hand("2m"), 0, true)]);
        Assert.Equal(0, push[0].Distance);
        Assert.False(push[0].Defensive);
    }

    [Theory]
    // riichi.wiki averages against a riichi: suji, half-suji and non-suji number tiles by rank.
    [InlineData("4m", "1m", 0.019)]
    [InlineData("4m", "7m", 0.056)]
    [InlineData("5m", "2m", 0.040)]
    [InlineData("1m 7m", "4m", 0.024)]
    [InlineData("1m", "4m", 0.081)]
    [InlineData("4m", "1p", 0.080)]
    [InlineData("4m", "2p", 0.092)]
    [InlineData("4m", "3p", 0.101)]
    [InlineData("4m", "5p", 0.139)]
    public void NumberTilesFollowTheRiichiWikiTable(string river, string tile, double expected)
    {
        var riichi = new Opponent(HandTests.Hand(river), 0, true);
        Assert.Equal(expected, Defence.Danger(T(tile), riichi, Nothing), 3);
    }

    [Theory]
    // An honour is live until a copy shows; the copy in hand counts, so seen 1 is a live honour held once.
    [InlineData(0, 0.049)]
    [InlineData(1, 0.049)]
    [InlineData(2, 0.022)]
    [InlineData(3, 0.003)]
    [InlineData(4, 0.0)]
    public void HonoursGetSaferWithEveryCopySeen(int copies, double expected)
    {
        int[] seen = new int[34];
        seen[T("3z")] = copies;
        Assert.Equal(expected, Defence.Danger(T("3z"), new Opponent(HandTests.Hand("4m"), 0, true), seen), 3);
    }

    [Fact]
    public void ATilePassedByAnyoneSinceTheRiichiIsSafeAgainstIt()
    {
        var riichi = new Opponent(HandTests.Hand("4m 1z"), 0, true, Passed: HandTests.Hand("6p"));
        Assert.Equal(0, Defence.Danger(T("6p"), riichi, Nothing));
        // The passed 6p is also suji: 3p and 9p lose their two-sided waits.
        Assert.Equal(0.056, Defence.Danger(T("3p"), riichi, Nothing), 3);
        Assert.Equal(0.019, Defence.Danger(T("9p"), riichi, Nothing), 3);
        // Before a riichi nothing is furiten for the others' discards.
        var quiet = new Opponent(HandTests.Hand("4m 1z"), 2, false, Passed: HandTests.Hand("6p"));
        Assert.True(Defence.Danger(T("6p"), quiet, Nothing) > 0);
    }

    [Fact]
    public void NoChanceWallsReachTwoTilesOutwardAndFourFivesOnlyCoverTheThreeAndSeven()
    {
        var riichi = new Opponent(HandTests.Hand("1z"), 0, true);
        int[] fours = new int[34];
        fours[T("4p")] = 4;
        Assert.Equal(0.025, Defence.Danger(T("3p"), riichi, fours), 3);
        Assert.Equal(0.020, Defence.Danger(T("2p"), riichi, fours), 3);
        Assert.Equal(0.080, Defence.Danger(T("1p"), riichi, fours), 3);
        int[] fives = new int[34];
        fives[T("5p")] = 4;
        Assert.Equal(0.025, Defence.Danger(T("3p"), riichi, fives), 3);
        Assert.Equal(0.025, Defence.Danger(T("7p"), riichi, fives), 3);
        Assert.Equal(0.081, Defence.Danger(T("4p"), riichi, fives), 3);
    }

    [Fact]
    public void OneChanceHelpsEarlyAndFadesLate()
    {
        int[] three = new int[34];
        three[T("4p")] = 3;
        var early = new Opponent(HandTests.Hand("1z 2z 3z"), 0, true);
        var late = new Opponent(HandTests.Hand("1z 2z 3z 4z 1z 2z 3z 4z 1z 2z 3z 4z 1z 2z 3z"), 0, true);
        Assert.True(Defence.Danger(T("3p"), early, three) < 0.8 * Defence.Danger(T("3p"), early, Nothing));
        Assert.Equal(Defence.Danger(T("3p"), late, Nothing), Defence.Danger(T("3p"), late, three), 3);
    }

    [Fact]
    public void AnEarlyDiscardMakesTheTilesOutsideItSaferButAnEarlyFiveDoesNot()
    {
        var plain = new Opponent(HandTests.Hand("1z"), 0, true);
        var early4 = new Opponent(HandTests.Hand("4p 1z"), 0, true);
        Assert.True(Defence.Danger(T("2p"), early4, Nothing) < 0.7 * Defence.Danger(T("2p"), plain, Nothing));
        Assert.True(Defence.Danger(T("3p"), early4, Nothing) < 0.7 * Defence.Danger(T("3p"), plain, Nothing));
        var late4 = new Opponent(HandTests.Hand("1z 2z 3z 5z 6z 7z 4p"), 0, true);
        Assert.Equal(Defence.Danger(T("3p"), plain, Nothing), Defence.Danger(T("3p"), late4, Nothing), 3);
        var early5 = new Opponent(HandTests.Hand("5p 1z"), 0, true);
        Assert.Equal(Defence.Danger(T("3p"), plain, Nothing), Defence.Danger(T("3p"), early5, Nothing), 3);
    }

    [Fact]
    public void TheRiichiTilesNeighboursAndBonusTilesAreMoreDangerous()
    {
        var known = new Opponent(HandTests.Hand("1z 5s"), 0, true, RiichiAt: 1);
        var unknown = new Opponent(HandTests.Hand("1z 5s"), 0, true);
        Assert.True(Defence.Danger(T("4s"), known, Nothing) > Defence.Danger(T("4s"), unknown, Nothing));
        Assert.True(Defence.Danger(T("7s"), known, Nothing) > Defence.Danger(T("7s"), unknown, Nothing));
        Assert.Equal(Defence.Danger(T("4m"), unknown, Nothing), Defence.Danger(T("4m"), known, Nothing), 3);
        Assert.Equal(1.5 * Defence.Danger(T("4m"), unknown, Nothing),
            Defence.Danger(T("4m"), unknown, Nothing, dora: [T("4m")]), 3);
    }

    [Fact]
    public void DangerGrowsLateInTheHand()
    {
        var early = new Opponent(HandTests.Hand("1z 2z 3z"), 0, true);
        var late = new Opponent(HandTests.Hand("1z 2z 3z 4z 1z 2z 3z 4z 1z 2z 3z 4z 1z 2z 3z"), 0, true);
        Assert.True(Defence.Danger(T("5p"), late, Nothing) > Defence.Danger(T("5p"), early, Nothing));
    }

    [Theory]
    // Houou tenpai rates by calls at turns 6, 9, 12 and 15, straight lines between and flat after.
    [InlineData(1, 6, 0.08)]
    [InlineData(1, 12, 0.35)]
    [InlineData(2, 9, 0.40)]
    [InlineData(2, 15, 0.65)]
    [InlineData(3, 6, 0.45)]
    [InlineData(3, 15, 0.85)]
    [InlineData(3, 18, 0.85)]
    [InlineData(2, 3, 0.10)]
    [InlineData(1, 0, 0.0)]
    public void ReadinessFollowsCallsAndTurn(int sets, int turn, double expected)
    {
        var who = new Opponent(Enumerable.Repeat(T("1z"), turn).ToArray(), sets, false);
        Assert.Equal(expected, Defence.Ready(who), 3);
    }

    [Fact]
    public void LossGrowsForTheDealerTheIppatsuTurnAndBonusTilesInCalls()
    {
        Assert.Equal(6000, Defence.Loss(new Opponent(HandTests.Hand("1z 2z"), 0, true)));
        Assert.Equal(9000, Defence.Loss(new Opponent(HandTests.Hand("1z 2z"), 0, true, Dealer: true)));
        Assert.Equal(7800, Defence.Loss(new Opponent(HandTests.Hand("1z 2z"), 0, true, RiichiAt: 1)));
        Assert.Equal(6000, Defence.Loss(new Opponent(HandTests.Hand("1z 2z 3z"), 0, true, RiichiAt: 1)));
        Assert.Equal(2000, Defence.Loss(new Opponent(HandTests.Hand("1z"), 1, false)));
        Assert.Equal(3900, Defence.Loss(new Opponent(HandTests.Hand("1z"), 3, false)));
        Assert.Equal(5000, Defence.Loss(new Opponent(HandTests.Hand("1z"), 1, false, Dora: 2, ValueSets: 1)));
        Assert.Equal(3000, Defence.Loss(new Opponent(HandTests.Hand("1z"), 1, false, Dealer: true)));
    }
}
