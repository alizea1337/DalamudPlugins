using TableUI.Logic;
using Xunit;

public class DutyQueueTests
{
    private static DutyFinderView View(bool clear = true, bool queued = false, bool window = false,
        Ticked selection = Ticked.None, bool join = false) => new(clear, queued, window, selection, join);

    [Fact]
    public void TheEntryIsJoinedOnceItIsTheOnlyOneSelectedAndTheQueueConfirmsIt()
    {
        var r = new Registration();
        r.Start(643, 0);
        Assert.Equal(QueueAction.None, r.Tick(100, View(clear: false)));
        Assert.Equal(QueueAction.Open, r.Tick(200, View()));
        Assert.Equal(QueueAction.None, r.Tick(300, View(window: true, selection: Ticked.Other)));
        Assert.Equal(QueueAction.None, r.Tick(400, View(window: true, selection: Ticked.Only, join: true)));
        Assert.Equal(QueueAction.Join, r.Tick(800, View(window: true, selection: Ticked.Only, join: true)));
        Assert.Equal(QueueAction.None, r.Tick(900, View(window: true, selection: Ticked.Only, join: true)));
        Assert.Equal(QueueAction.None, r.Tick(1500, View(queued: true)));
        Assert.Equal(QueueStep.Queued, r.Step);
    }

    [Fact]
    public void NothingIsOpenedWhileAlreadyInAQueue()
    {
        var r = new Registration();
        r.Start(195, 0);
        Assert.Equal(QueueAction.None, r.Tick(100, View(queued: true)));
        Assert.Equal(QueueStep.Failed, r.Step);
        Assert.Equal(QueueProblem.Queued, r.Problem);
    }

    [Fact]
    public void OtherTickedEntriesAreNeverJoinedAlongWithOurs()
    {
        var r = new Registration();
        r.Start(195, 0);
        Assert.Equal(QueueAction.Open, r.Tick(0, View()));
        for (long t = 100; t <= 6000; t += 100)
            Assert.Equal(QueueAction.None, r.Tick(t, View(window: true, selection: Ticked.Other, join: true)));
        Assert.Equal(QueueProblem.OtherEntries, r.Problem);
    }

    [Fact]
    public void ASelectionThatChangesBeforeTheClickStopsTheJoin()
    {
        var r = new Registration();
        r.Start(195, 0);
        r.Tick(0, View());
        r.Tick(100, View(window: true, selection: Ticked.Only, join: true));
        Assert.Equal(QueueAction.None, r.Tick(600, View(window: true, selection: Ticked.Other, join: true)));
        Assert.Equal(QueueStep.Failed, r.Step);
    }

    [Fact]
    public void ABusySceneDelaysTheClickAndADisabledJoinButtonEndsTheTry()
    {
        var r = new Registration();
        r.Start(644, 0);
        r.Tick(0, View());
        r.Tick(100, View(window: true, selection: Ticked.Only));
        Assert.Equal(QueueAction.None, r.Tick(600, View(clear: false, window: true, selection: Ticked.Only, join: true)));
        for (long t = 700; t <= 4000; t += 100)
            Assert.Equal(QueueAction.None, r.Tick(t, View(window: true, selection: Ticked.Only, join: false)));
        Assert.Equal(QueueProblem.JoinUnavailable, r.Problem);
    }

    [Fact]
    public void JoinIsPressedOnlyOnceEvenWhenTheQueueNeverStarts()
    {
        var r = new Registration();
        r.Start(643, 0);
        r.Tick(0, View());
        r.Tick(100, View(window: true, selection: Ticked.Only, join: true));
        int joins = 0;
        for (long t = 500; t <= 12000; t += 100)
            if (r.Tick(t, View(window: true, selection: Ticked.Only, join: true)) == QueueAction.Join) joins++;
        Assert.Equal(1, joins);
        Assert.Equal(QueueProblem.NotQueued, r.Problem);
    }

    [Fact]
    public void AWindowThatNeverOpensEndsTheTry()
    {
        var r = new Registration();
        r.Start(643, 0);
        r.Tick(0, View());
        for (long t = 100; t <= 6000; t += 100) r.Tick(t, View());
        Assert.Equal(QueueProblem.NoWindow, r.Problem);
    }

    [Fact]
    public void QueuesAgainOnceAfterAMatchThatFollowedOurQueue()
    {
        var q = new Requeue();
        q.Arm(643);
        Assert.False(q.Tick(0, true, inMatch: false, queued: true, ready: true));
        // Between accepting and arriving the queue may read empty for a moment.
        Assert.False(q.Tick(500, true, inMatch: false, queued: false, ready: false));
        Assert.False(q.Tick(1000, true, inMatch: true, queued: false, ready: true));
        Assert.False(q.Tick(60000, true, inMatch: false, queued: false, ready: true));
        Assert.False(q.Tick(62000, true, inMatch: false, queued: false, ready: true));
        Assert.True(q.Tick(63100, true, inMatch: false, queued: false, ready: true));
        Assert.False(q.Tick(64000, true, inMatch: false, queued: false, ready: true));
        Assert.Equal(643u, q.Row);
    }

    [Fact]
    public void LeavingTheQueueYourselfStopsQueueingAgain()
    {
        var q = new Requeue();
        q.Arm(195);
        Assert.False(q.Tick(0, true, inMatch: false, queued: true, ready: true));
        Assert.False(q.Tick(1000, true, inMatch: false, queued: false, ready: true));
        Assert.False(q.Tick(5000, true, inMatch: false, queued: false, ready: true));
        Assert.False(q.Armed);
    }

    [Fact]
    public void TurningTheSettingOffStopsQueueingAgain()
    {
        var q = new Requeue();
        q.Arm(195);
        q.Tick(0, true, inMatch: true, queued: false, ready: true);
        Assert.False(q.Tick(100, false, inMatch: false, queued: false, ready: true));
        Assert.False(q.Tick(9000, true, inMatch: false, queued: false, ready: true));
        Assert.False(q.Armed);
    }

    [Fact]
    public void ARequestLeftWaitingNeverOpensTheWindowOrJoinsLate()
    {
        var r = new Registration();
        r.Start(643, 0);
        Assert.Equal(QueueAction.None, r.Tick(60000, View()));
        Assert.Equal(QueueStep.Failed, r.Step);
        r.Start(643, 0);
        r.Tick(0, View());
        r.Tick(100, View(window: true, selection: Ticked.Only, join: true));
        Assert.Equal(QueueAction.None, r.Tick(60000, View(window: true, selection: Ticked.Only, join: true)));
        Assert.Equal(QueueStep.Failed, r.Step);
    }

    [Fact]
    public void AQueueThePlayerMakesAfterTheMatchStopsQueueingAgain()
    {
        var q = new Requeue();
        q.Arm(643);
        q.Tick(0, true, inMatch: false, queued: true, ready: true);
        q.Tick(1000, true, inMatch: true, queued: true, ready: true);
        // A duty state that lingers through the loading screen is not a new queue.
        Assert.False(q.Tick(2000, true, inMatch: false, queued: true, ready: true));
        Assert.True(q.Armed);
        Assert.False(q.Tick(4000, true, inMatch: false, queued: true, ready: true));
        Assert.False(q.Tick(5100, true, inMatch: false, queued: true, ready: true));
        Assert.False(q.Armed);
        Assert.False(q.Tick(20000, true, inMatch: false, queued: false, ready: true));
    }
}
