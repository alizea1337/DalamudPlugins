using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

public class EngineTests
{
    private static int[] C(string hand) => Kind.Counts(HandTests.Hand(hand));
    private static int T(string tile) => HandTests.Hand(tile)[0];

    [Theory]
    [InlineData("123456m 789p 45s 22z", 0)]
    [InlineData("123456m 789p 345s 22z", -1)]
    [InlineData("1122m 3344p 5566s 77z", -1)]
    [InlineData("1111m 3344p 5566s 77z", 1)]
    [InlineData("19m 19p 19s 1234567z", 0)]
    [InlineData("19m 19p 19s 11234567z", -1)]
    [InlineData("123m 789p 345s 22z", -1)]
    [InlineData("89m 1p 789p 345s 22z", 0)]
    [InlineData("1m 2468p 35s 224567z", 4)]
    [InlineData("147m 258p 369s 1234z", 6)]
    public void DistanceToReadyHand(string hand, int expected)
        => Assert.Equal(expected, Shanten.OfTiles(HandTests.Hand(hand)));

    [Fact]
    public void CalledSetsCountAsFinishedBlocks()
    {
        Assert.Equal(0, Shanten.Of(C("123m 5p"), 3));
        Assert.Equal(-1, Shanten.Of(C("123m 55p"), 3));
        Assert.Equal(Shanten.Complete, Shanten.Of(C("55p"), 4));
    }

    [Fact]
    public void ClassifiesCalledSetsIncludingAConcealedQuadShownWithTwoFaces()
    {
        Assert.Equal(new Meld(MeldKind.Chi, 2), Meld.Classify(HandTests.Hand("534m")));
        Assert.Equal(new Meld(MeldKind.Pon, 31), Meld.Classify(HandTests.Hand("555z")));
        Assert.Equal(new Meld(MeldKind.Kan, 31, false), Meld.Classify(HandTests.Hand("55z")));
        Assert.Equal(new Meld(MeldKind.Kan, 0), Meld.Classify(HandTests.Hand("1111m")));
        Assert.Null(Meld.Classify(HandTests.Hand("891m")));
        Assert.Null(Meld.Classify(HandTests.Hand("123z")));
    }

    [Fact]
    public void BonusTileWrapsInsideEachGroup()
    {
        Assert.Equal(T("1m"), Kind.After(T("9m")));
        Assert.Equal(T("1z"), Kind.After(T("4z")));
        Assert.Equal(T("5z"), Kind.After(T("7z")));
        Assert.Equal(T("6p"), Kind.After(T("5p")));
    }

    private static Win? Score(string hand, string win, bool tsumo = false, Meld[]? melds = null, int seat = 0, int round = 0, bool riichi = false)
        => Yakus.Score(C(hand), melds ?? [], new WinContext { WinTile = T(win), Tsumo = tsumo, SeatWind = seat, RoundWind = round, Riichi = riichi });

    [Fact]
    public void PinfuTanyaoAndSelfDrawStack()
    {
        var win = Score("234567m 345p 66s 678s", "6s", tsumo: true)!;
        Assert.Contains(Yaku.Pinfu, win.Yaku);
        Assert.Contains(Yaku.Tanyao, win.Yaku);
        Assert.Contains(Yaku.Tsumo, win.Yaku);
        Assert.Equal(3, win.YakuHan);
    }

    [Fact]
    public void AnEdgeWaitByDiscardWithoutOtherYakuCannotWin()
    {
        var win = Score("123m 456p 789p 99s 123s", "3s")!;
        Assert.DoesNotContain(Yaku.Pinfu, win.Yaku);
        Assert.False(win.Valid);
        Assert.True(Score("123m 456p 789p 99s 123s", "3s", tsumo: true)!.Valid);
        Assert.True(Score("123m 456p 789p 99s 123s", "3s", riichi: true)!.Valid);
    }

    [Fact]
    public void WindsDragonsAndFlushesScoreTheirHan()
    {
        Assert.Equal(2, Score("111z 234m 567m 789p 55p", "5p")!.YakuHan);
        Assert.Contains(Yaku.White, Score("234m 567m 789p 55p", "5p", melds: [new(MeldKind.Pon, 31)])!.Yaku);
        var half = Score("123p 456p 789p 11z", "1z", melds: [new(MeldKind.Pon, 13)])!;
        Assert.Equal([Yaku.Straight, Yaku.HalfFlush], half.Yaku);
        Assert.Equal(3, half.YakuHan);
        Assert.Contains(Yaku.SevenPairs, Score("1155m 3399p 22s 6677z", "7z")!.Yaku);
        Assert.Contains(Yaku.TwicePure, Score("112233m 445566p 99s", "9s")!.Yaku);
        Assert.True(Score("19m 19p 19s 1234567z 1m", "1m")!.Yakuman);
        Assert.Null(Score("123456m 789p 2345s 9s", "5s"));
    }

    [Fact]
    public void ARonFinishedTripletIsNotConcealed()
    {
        var win = Score("111m 222p 333s 444z 55z", "4z", seat: 1)!;
        Assert.Contains(Yaku.AllTriplets, win.Yaku);
        Assert.Contains(Yaku.ThreeConcealed, win.Yaku);
        Assert.False(win.Yakuman);
        Assert.True(Score("111m 222p 333s 444z 55z", "4z", tsumo: true)!.Yakuman);
    }

    [Fact]
    public void BonusTilesAndRedFivesAddHanButNoYaku()
    {
        var win = Yakus.Score(C("123m 555m 789p 22s 678s"), [], new WinContext { WinTile = T("8s"), Red = 1, Dora = [T("5m")] })!;
        Assert.Equal(4, win.BonusHan);
        Assert.False(win.Valid);
        Assert.Equal(0, Scoring.Points(win, false));
    }

    [Fact]
    public void DomanTablePaysByHanAndDealersHalfAgain()
    {
        Assert.Equal(1000, Scoring.Points(1, false));
        Assert.Equal(8000, Scoring.Points(4, false));
        Assert.Equal(12000, Scoring.Points(6, false));
        Assert.Equal(32000, Scoring.Points(13, false));
        Assert.Equal(1500, Scoring.Points(1, true));
    }
}
