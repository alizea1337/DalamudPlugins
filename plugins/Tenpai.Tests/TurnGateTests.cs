using TableUI.Logic;
using Xunit;

public class TurnGateTests
{
    [Fact]
    public void HidingTheTableIsNotTheEndOfAMatch()
    {
        var gate = new TurnGate();
        Assert.False(gate.Detached(false, 0));
        Assert.False(gate.Detached(true, 50));
        Assert.False(gate.Detached(true, 4000));
        Assert.False(gate.Detached(false, 4100));
        Assert.False(gate.Detached(true, 4500));
        Assert.False(gate.Detached(false, 5000));
        Assert.False(gate.Detached(false, 6000));
        Assert.True(gate.Detached(false, 7100));
    }

    [Theory]
    [InlineData("ui/icon/076000/076001_hr1.tex", 76001)]
    [InlineData("ui/icon/087000/087024.tex", 87024)]
    [InlineData("ui/icon/087000/0870245.tex", 0)]
    [InlineData("ui/icon/087000/087024_back.tex", 0)]
    [InlineData("8774.tex", 0)]
    public void OnlyRecognisedIconFilesCanSupplyGameFaces(string path, int expected)
    {
        Assert.Equal(expected, IconFile.Number(path));
    }

    [Fact]
    public void NewAnalysisHasToSettleWithoutResettingTheTimeoutOrReplayingAnAction()
    {
        var gate = new TurnGate();
        Assert.False(gate.Take(1, 0, true, 10));
        Assert.False(gate.Take(1, 500, true, 11));
        Assert.True(gate.Take(1, 1000, true, 11));
        Assert.False(gate.Take(1, 1500, true, 12));
        Assert.False(gate.Take(1, 2000, true, 12));
        Assert.False(gate.Take(2, 2500, true, 20));
        Assert.False(gate.Take(2, 8400, true, 21));
        Assert.False(gate.Take(2, 8920, true, 21));
        Assert.True(gate.Stalled(8920));
    }

    [Fact]
    public void NeitherEarlierStagesNorManualTurnsCanResumeUntilProgress()
    {
        var gate = new TurnGate();
        Assert.True(gate.Begin(1));
        gate.Take(10, 0, true);
        Assert.True(gate.Take(10, 500, true));
        gate.Take(11, 600, true);
        Assert.True(gate.Take(11, 1100, true));
        gate.Take(10, 1200, true);
        Assert.False(gate.Take(10, 1700, true));
        gate.HandOver();
        Assert.False(gate.Begin(1));
        Assert.False(gate.Take(12, 2500, true));
        Assert.True(gate.Begin(2));
        Assert.False(gate.Take(10, 2600, true));
        Assert.True(gate.Take(10, 3100, true));
    }
    [Fact]
    public void BlockedPreviousWorkHasADeadlineEvenOnAnotherTurn()
    {
        var job = new Analysis<string>();
        var release = new TaskCompletionSource<string>();
        try
        {
            job.Get(1, 0, () => release.Task.GetAwaiter().GetResult());
            job.Invalidate();
            Assert.Null(job.Get(2, 4000, () => "new"));
            Assert.True(job.Expired);
        }
        finally { release.SetResult("done"); }
    }
    [Fact]
    public void BackgroundAnswerIsNeverAppliedToAnotherPosition()
    {
        var job = new Analysis<string>();
        Assert.Null(job.Get(10, 0, () => "old"));
        Assert.Null(job.Get(11, 100, () => "new"));
        // Real time: a busy build machine can keep the background task waiting for a thread for seconds.
        Assert.True(SpinWait.SpinUntil(() => job.Get(11, 200, () => "new") == "new", 30_000));
        Assert.Null(job.Get(12, 300, () => "third"));
        Assert.Null(job.Get(12, 5000, () => "third"));
        Assert.True(job.Expired);
    }
    [Fact]
    public void StalledTurnsNeedManualInputAndCannotBeReplayedByFlicker()
    {
        var gate = new TurnGate();
        gate.Take(1, 0, true);
        Assert.True(gate.Take(1, 500, true));
        gate.Take(2, 600, true);
        Assert.False(gate.Take(1, 1200, true));
        Assert.False(gate.Take(1, 1800, true));
        Assert.True(gate.Stalled(4000));
        Assert.False(gate.Take(2, 4100, false));
        Assert.False(gate.Take(2, 10400, true));
        Assert.True(gate.Stalled(10400));
    }

    [Fact]
    public void TimeThePlayerHeldTheInputBackDoesNotCountAsAStall()
    {
        var gate = new TurnGate();
        gate.Begin(1);
        Assert.False(gate.Take(2, 600, true));
        // The player holds a tile up from 800 to 7000 ms.
        for (long now = 800; now < 7000; now += 100) gate.Pause();
        Assert.False(gate.Take(2, 8000, true));
        Assert.False(gate.Stalled(8000));
        Assert.False(gate.Take(2, 8399, true));
        Assert.True(gate.Take(2, 8400, true));
        // An input the game ignored still ends the turn after its bound, held back or not, and is never sent twice.
        gate.Pause();
        Assert.False(gate.Take(2, 10800, true));
        Assert.False(gate.Stalled(10899));
        Assert.True(gate.Stalled(10900));
    }

    [Fact]
    public void AnInputTheWindowSwallowedGoesOutOnceMoreAndTheBoundStillCountsFromTheFirst()
    {
        var gate = new TurnGate();
        gate.Begin(2);
        gate.Take(8, 0, true);
        Assert.False(gate.Again(8, 100));
        Assert.True(gate.Take(8, 400, true));
        Assert.False(gate.Again(8, 1399));
        Assert.False(gate.Again(9, 1400));
        Assert.True(gate.Again(8, 1400));
        Assert.False(gate.Again(8, 2500));
        Assert.False(gate.Stalled(2899));
        Assert.True(gate.Stalled(2900));
        // Not for a turn that is the player's, nor for one whose time is over.
        gate.Begin(3);
        gate.Take(12, 3000, true);
        Assert.True(gate.Take(12, 3400, true));
        Assert.False(gate.Again(8, 4400));
        Assert.False(gate.Again(12, 5900));
        gate.HandOver();
        Assert.False(gate.Again(12, 4400));
    }

    [Fact]
    public void OnlyOneActionForAStableTurnAndNeverDuringAScene()
    {
        var gate = new TurnGate();
        Assert.False(gate.Take(1, 0, true));
        Assert.False(gate.Take(1, 500, false));
        Assert.True(gate.Take(1, 600, true));
        Assert.False(gate.Take(1, 1600, true));
        Assert.False(gate.Take(2, 1700, true));
        Assert.True(gate.Take(2, 2200, true));
    }
}
