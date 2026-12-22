using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>A teleport into the goal's zone that a stopped trip left behind, held back by the game's ticket question.</summary>
public class HeldTeleportTests
{
    private static HeldTeleportStep Step(HeldTeleport held, double now, bool asking = true, bool ready = true, bool noWay = true)
        => held.Step(now, asking, ready, () => noWay);

    [Fact]
    public void OneThatLeadsToTheGoalIsTakenOverAtOnce()
        => Assert.Equal(HeldTeleportStep.TakeOver, Step(new HeldTeleport(10), 10, noWay: false));

    [Fact]
    public void TheTableIsWaitedForASecondAndNoLonger()
    {
        var held = new HeldTeleport(10);
        Assert.Equal(HeldTeleportStep.LookUp, Step(held, 10, ready: false));
        Assert.Equal(HeldTeleportStep.LookUp, Step(held, 10.9, ready: false));
        // Not known by then: gone on with, as where there is no table.
        Assert.Equal(HeldTeleportStep.TakeOver, Step(held, 11, ready: false));
    }

    [Fact]
    public void OneWithoutAWayIsClearedByAnyAnswerBeforeTheTripChooses()
    {
        var held = new HeldTeleport(10);
        Assert.Equal(HeldTeleportStep.LookUp, Step(held, 10, ready: false));
        Assert.Equal(HeldTeleportStep.Answer, Step(held, 10.1));
        Assert.Equal(HeldTeleportStep.Answer, Step(held, 40));
        // Answered: the cast that follows is cancelled first, or the next teleport asked for would let it through.
        Assert.Equal(HeldTeleportStep.Settle, Step(held, 41, asking: false));
        Assert.Equal(HeldTeleportStep.Settle, Step(held, 44, asking: false));
        Assert.Equal(HeldTeleportStep.Choose, Step(held, 44.5, asking: false));
    }

    [Fact]
    public void AnAnswerGivenDuringTheLookUpIsClearedToo()
    {
        var held = new HeldTeleport(10);
        Assert.Equal(HeldTeleportStep.LookUp, Step(held, 10, ready: false));
        Assert.Equal(HeldTeleportStep.Settle, Step(held, 10.1, asking: false));
        Assert.Equal(HeldTeleportStep.Choose, Step(held, 13.6, asking: false));
    }

    [Fact]
    public void AQuestionNobodyAnswersEndsTheWaitAfterAMinute()
    {
        var held = new HeldTeleport(10);
        Assert.Equal(HeldTeleportStep.Answer, Step(held, 10));
        // The flag away for a frame is no answer, and buys no more time.
        Assert.Equal(HeldTeleportStep.Settle, Step(held, 50, asking: false));
        Assert.Equal(HeldTeleportStep.Answer, Step(held, 50.1));
        Assert.Equal(HeldTeleportStep.Answer, Step(held, 69.9));
        Assert.Equal(HeldTeleportStep.GiveUp, Step(held, 70));
    }

    [Fact]
    public void ASceneThatHeldTheTripIsNoTimeToAnswer()
    {
        var held = new HeldTeleport(10);
        Assert.Equal(HeldTeleportStep.Answer, Step(held, 20));
        held.Shift(100);
        Assert.Equal(HeldTeleportStep.Answer, Step(held, 169));
        Assert.Equal(HeldTeleportStep.GiveUp, Step(held, 170));
    }
}
