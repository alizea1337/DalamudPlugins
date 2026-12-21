using Tenpai.Logic;
using Xunit;

namespace Tenpai.Tests;

/// <summary>When a call is worth it: what opening the hand gives up, and opponents who are likely ready.</summary>
public class CallTests
{
    [Fact]
    public void AClosedHandKeepsRiichiOverACheapCall()
    {
        // The 5p chi would make a one-han all-simples hand ready on 2s-5s; closed, riichi doubles it.
        Assert.Equal(Call.Pass, Decision.Choose(Offer("234m 678p 34s 66s 46p 8s", 13, seat: 2)).Action);
        // With two bonus tiles to carry, the open hand is worth it.
        var bonus = Offer("234m 678p 34s 66s 46p 8s", 13, seat: 2) with { Bonus = HandTests.Hand("6s") };
        var plan = Decision.Choose(bonus);
        Assert.Equal(Call.Chi, plan.Action);
        Assert.Equal(12, plan.Low);
    }

    [Fact]
    public void ACheapOpenHandPassesWhenAnOpponentIsLikelyReady()
    {
        // Already open on 234p; the 5p chi makes a one-han all-simples hand ready on 7s.
        Meld[] called = [new(MeldKind.Chi, 10)];
        var turn = Offer("234m 46p 68s 55s 8m", 13, seat: 2) with { Melds = called };
        Assert.Equal(Call.Chi, Decision.Choose(turn).Action);
        Opponent[] ready = [new(HandTests.Hand("1z 9m 1p 9s 2z 3z 4z 1m 9p 8m"), 3, false), new([], 0, false), new([], 0, false)];
        Assert.Equal(Call.Pass, Decision.Choose(turn with { Opponents = ready }).Action);
        // Worth two han with a bonus tile, it still calls.
        Assert.Equal(Call.Chi, Decision.Choose(turn with { Opponents = ready, Bonus = HandTests.Hand("2m") }).Action);
    }

    // A hand of 13 offered a discard from the left; seat 0 is the dealer.
    internal static Situation Offer(string hand, int offered, int seat, Opponent[]? opponents = null) => new(
        HandTests.Hand(hand).Select((kind, i) => new Slot(i, 76041 + kind)).ToArray(),
        [], [], [], [], new[] { Call.Pon, Call.Chi, Call.Pass }.Where(c => c == Call.Pass || c == Call.Chi && offered < 27 ||
            c == Call.Pon && HandTests.Hand(hand).Count(k => k == offered) >= 2).ToArray(),
        Offered: offered, SeatWind: seat, Opponents: opponents);
}
