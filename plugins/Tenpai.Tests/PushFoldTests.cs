using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

/// <summary>Push or fold against a ready opponent, and the order of safe tiles when folding.</summary>
public class PushFoldTests
{
    private static int T(string tile) => HandTests.Hand(tile)[0];
    private static Tile[] Tiles(string hand) => HandTests.Hand(hand).Select(i => new Tile(i)).ToArray();
    private static int At(Tile[] hand, string tile) => Array.FindIndex(hand, t => t.Kind == T(tile));

    [Fact]
    public void ACheapOneAwayHandKeepsGoingOnlyWithASujiLevelTile()
    {
        // Three sets and two closed waits: every tile of the waits keeps it one away, and only 1p is suji of the 4p.
        // The safe 4s would break a set, so folding outright is not needed.
        var hand = Tiles("123m 789m 345s 13p 79p 5m");
        var advice = Adviser.Rank(hand, HandTests.Hand("4p 4s"), opponents: [new(HandTests.Hand("4p 4s"), 0, true)]);
        Assert.Equal(At(hand, "1p"), advice[0].Index);
        Assert.Equal(1, advice[0].Distance);
    }

    [Fact]
    public void ACheapOneAwayHandFoldsToAConfirmedSafeTileWhenNothingSafeKeepsItsShape()
    {
        // 4s is safe but breaks a set; every tile that keeps the hand one away is a live 8% or worse.
        var hand = Tiles("123m 789m 345s 13p 79p 5m");
        var advice = Adviser.Rank(hand, HandTests.Hand("4s 1z 2z"), opponents: [new(HandTests.Hand("4s 1z 2z"), 0, true)]);
        Assert.Equal(At(hand, "4s"), advice[0].Index);
        Assert.True(advice[0].Defensive);
    }

    [Fact]
    public void AClosedWaitEarlyDoesNotPushALiveMiddleTile()
    {
        // Cutting the live 5s makes a 5p closed wait; against an early riichi the safe 4p is cut instead.
        var hand = Tiles("123m 456m 789s 22z 46p 5s");
        var advice = Adviser.Rank(hand, HandTests.Hand("4p 3z 1z"), opponents: [new(HandTests.Hand("4p 3z 1z"), 0, true)]);
        Assert.Equal(At(hand, "4p"), advice[0].Index);
        Assert.True(advice[0].Defensive);
    }

    [Fact]
    public void AGoodWaitPushesTheSameTileLate()
    {
        // 46p becomes 45p (3p and 6p), and the riichi is late: the live 5s is cut to stay ready.
        var hand = Tiles("123m 456m 789s 22z 45p 5s");
        var river = HandTests.Hand("1z 3z 9m 1s 9s 1m 9p 4z 5z 6z 7z 2s");
        var advice = Adviser.Rank(hand, river, opponents: [new(river, 0, true)]);
        Assert.Equal(At(hand, "5s"), advice[0].Index);
        Assert.Equal(0, advice[0].Distance);
    }

    [Fact]
    public void AgainstTwoRiichiTheTileSafeAgainstTheDealerGoesFirst()
    {
        // 1p is safe against the other riichi and suji against the dealer; 4p is safe against the dealer.
        var hand = Tiles("1258m 4p 1p 7p 369s 4z 67z 5z");
        Opponent[] table = [new(HandTests.Hand("4p 1z"), 0, true, Dealer: true), new(HandTests.Hand("1p 2z"), 0, true)];
        var advice = Adviser.Rank(hand, HandTests.Hand("4p 1z 1p 2z"), opponents: table);
        // By expected points alone 1p (suji against the dealer) would cost less.
        Assert.Equal(At(hand, "4p"), advice[0].Index);
    }

    [Fact]
    public void BetweenTwoTilesSafeAgainstTheRiichiTheOneSafeAgainstTheOthersIsKept()
    {
        var hand = Tiles("1258m 368p 369s 4z 7z 1z 2z");
        Opponent[] table = [new(HandTests.Hand("1z 2z"), 0, true), new(HandTests.Hand("2z"), 0, false), new([], 0, false)];
        var advice = Adviser.Rank(hand, HandTests.Hand("1z 2z 2z"), opponents: table);
        Assert.Equal(At(hand, "1z"), advice[0].Index);
    }

    [Fact]
    public void WithNoSafeTileAgainstARiichiTheHandKeepsAttacking()
    {
        // Two away, and every tile is a live number tile: folding would deal in just as often, so it keeps its shape.
        var hand = Tiles("12479m 1368p 23689s");
        var advice = Adviser.Rank(hand, HandTests.Hand("5z 6z"), opponents: [new(HandTests.Hand("5z 6z"), 0, true)]);
        var plain = Adviser.Rank(hand, HandTests.Hand("5z 6z"));
        Assert.Equal(plain[0].Distance, advice[0].Distance);
    }

    [Fact]
    public void WithoutAThreatEqualTilesKeepTheOneSafeAgainstSomeone()
    {
        // 1z and 5z are both lone honours with two copies left; 1z is safe against the first opponent, so 5z goes.
        var hand = Tiles("123m 456m 78p 24s 99s 1z 5z");
        Opponent[] table = [new(HandTests.Hand("1z"), 0, false), new([], 0, false), new([], 0, false)];
        var advice = Adviser.Rank(hand, HandTests.Hand("1z 5z"), opponents: table);
        Assert.Equal(At(hand, "5z"), advice[0].Index);
    }

    [Fact]
    public void AnEarlyCallerDoesNotOverrideTheHandsOwnOrder()
    {
        // One call at turn 6 is ready one time in twelve: the hand keeps its value order (the 9s bonus tile stays).
        var hand = Tiles("12m 45m 79m 3p 66p 9s 4s 7s 2z 6z");
        int[] river = HandTests.Hand("1z 3z 4z 5z 7z 9p");
        var quiet = Adviser.Rank(hand, river, bonus: [T("9s")], opponents: [new(river, 0, false)]);
        var caller = Adviser.Rank(hand, river, bonus: [T("9s")], opponents: [new(river, 1, false)]);
        Assert.Equal(quiet.Select(m => m.Index), caller.Select(m => m.Index));
    }
}
