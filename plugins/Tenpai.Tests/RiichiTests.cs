using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

/// <summary>When a ready closed hand declares riichi and when it stays quiet (dama).</summary>
public class RiichiTests
{
    [Fact]
    public void AGuaranteedHanemanStaysQuiet()
    {
        // A closed full flush pays six han by ron without riichi: riichi adds nothing worth the lost freedom.
        var turn = Turn("1234567m 345m 999m 3z", Call.Riichi, Call.Pass);
        var plan = Decision.Choose(turn);
        Assert.Equal(Call.Pass, plan.Action);
        Assert.Equal(13, plan.Moves[0].Index);
    }

    [Fact]
    public void AGuaranteedManganStaysQuietOnABadWaitOrLate()
    {
        // All simples with three bonus tiles: four han by ron without riichi.
        int[] bonus = HandTests.Hand("6s 3m");
        var kanchan = Turn("234m 567p 345s 66s 46m 9p", Call.Riichi, Call.Pass) with { Bonus = bonus };
        Assert.Equal(Call.Pass, Decision.Choose(kanchan).Action);
        var open = Turn("234m 567p 345s 66s 56m 9p", Call.Riichi, Call.Pass) with { Bonus = bonus };
        Assert.Equal(Call.Riichi, Decision.Choose(open).Action);
        Assert.Equal(Call.Pass, Decision.Choose(open with { OwnRiver = Discards(12) }).Action);
        Assert.Equal(Call.Pass, Decision.Choose(open with { Turn = 12 }).Action);
    }

    [Fact]
    public void ACheapRiichiOnlyBadWaitStaysQuietLateAgainstAThreat()
    {
        // An edge wait with no yaku of its own. Early, or with nobody ready, it declares.
        var turn = Turn("678m 345p 789s 11z 12m 9p", Call.Riichi, Call.Pass);
        Assert.Equal(Call.Riichi, Decision.Choose(turn).Action);
        Assert.Equal(Call.Riichi, Decision.Choose(turn with { OwnRiver = Discards(12) }).Action);
        // Whether to push at all is the defence's call; the riichi rule itself sees the threat.
        var hand = Without(turn.Hand(), HandTests.Hand("9p")[0]) with { Threat = true };
        var ready = Evaluator.Judge(hand, 17);
        Assert.True(Evaluator.Quiet(ready, hand, 12));
        Assert.False(Evaluator.Quiet(ready, hand, 5));
        Assert.False(Evaluator.Quiet(ready, hand with { Threat = false }, 12));
        // The discards are ranked by what the quiet hand pays: without a yaku, only its own draw wins.
        var late = Evaluator.Judge(hand with { Turn = 12 }, 17);
        Assert.Equal(late.Dama, late.Value);
        Assert.True(late.Dama < late.Riichi);
        // With three bonus tiles it is worth a mangan by riichi: declare anyway.
        var rich = hand with { Dora = HandTests.Hand("6m 7m 8m") };
        Assert.False(Evaluator.Quiet(Evaluator.Judge(rich, 17), rich, 12));
    }

    [Fact]
    public void AnEarlyBadWaitDeclares()
    {
        // A pair-pair wait on four live tiles with many draws that would improve it: riichi now beats waiting.
        var turn = Turn("123m 456p 789s 55s 77m 9p", Call.Riichi, Call.Pass);
        Assert.Equal(Call.Riichi, Decision.Choose(turn).Action);
    }

    // Own discards that are none of the test hands' waits.
    private static int[] Discards(int n) => Enumerable.Range(0, n).Select(i => 31 + i % 3).ToArray();

    private static Hand Without(Hand hand, int kind)
    {
        int[] counts = (int[])hand.Counts.Clone();
        counts[kind]--;
        return hand with { Counts = counts };
    }

    internal static Situation Turn(string hand, params Call[] calls) => new(
        HandTests.Hand(hand).Select((kind, i) => new Slot(i, 76041 + kind)).ToArray(),
        [], [], [], [], calls, SeatWind: 2);
}
