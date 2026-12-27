namespace MitReminder.Logic;

internal sealed class Raid
{
    private Timeline? clock;
    private ReminderQueue? queue;
    private bool combat;
    private bool sawIdle;
    private bool waitForReset;

    public Visit Visit { get; } = new();
    public string? Job { get; private set; }
    public int Level { get; private set; }
    public Guid? ProfileId { get; private set; }
    public EncounterData? Data { get; private set; }
    public Position? Position { get; private set; }
    public bool WatchTimeline { get; set; }
    public string? LastSignal => clock?.LastSignal;
    public bool FromAct => clock?.FromAct == true;
    public ActState ActStatus { get; set; }
    public bool Tracking => queue != null && (queue.HasNext || WatchTimeline) && !waitForReset;

    public bool MatchesActor(uint actor, uint dataId) => Position?.ActorId == actor &&
        dataId != 0 && clock?.ActorBase == dataId;

    public bool Observe(int territory, int duty, string job, int level)
    {
        if (Visit.Fight != null && Visit.Fight.Territory == territory && Visit.Fight.Duty == duty &&
            (Job != job || Level != level))
            Leave();

        Job = job;
        Level = level;
        if (!Visit.Enter(territory, duty))
        {
            if (Visit.Fight == null && Data != null)
                Leave();
            return false;
        }

        Clear();
        Data = EncounterData.For(Visit.Fight!.Code);
        clock = new Timeline(Data.Phases, Data.Hits);
        return true;
    }

    public void Confirm(Saved profile, string slot, bool fakeMelee, int leadMs)
    {
        if (profile.Plan.Fight != Visit.Fight?.Code || Job == null)
            throw new InvalidDataException("Choose a profile for this duty.");
        var planned = Planner.Check(profile.Plan, slot, Job, Level);
        foreach (var row in planned)
            if (row.Use.Slot == slot && row.Active && !Data!.HasTarget(row))
                row.Problem = "The source of the damage is uncertain.";
        var next = new ReminderQueue(planned, slot, leadMs);
        Visit.Confirm(slot, fakeMelee || Actions.IsRanged(Job));
        ProfileId = profile.Id;
        queue = next;
        Position = null;
        clock!.Stop();
        if (combat && !waitForReset)
            clock.Begin(0, late: true);
    }

    public void Used(uint action) => queue?.Used(action);

    public void Suspend()
    {
        Position = null;
        clock?.LoseSync();
        queue?.Next(null);
    }

    public void Skip()
    {
        Visit.Skip();
        ProfileId = null;
        Position = null;
        queue = null;
        clock?.Stop();
    }

    public void Wipe()
    {
        clock?.Stop();
        queue?.Reset();
        Position = null;
        waitForReset = true;
    }

    public void Leave()
    {
        Visit.Leave();
        Clear();
        Job = null;
        Level = 0;
    }

    private void Clear()
    {
        clock = null;
        queue = null;
        Data = null;
        ProfileId = null;
        Position = null;
        waitForReset = sawIdle = combat = false;
    }

    public Notice? Update(long now, bool inCombat, bool alive, ReadOnlySpan<BossCast> casts,
        ReadOnlySpan<ActSignal> log = default)
    {
        Position = null;
        if (!inCombat)
        {
            if (combat)
                Wipe();
            sawIdle = true;
            combat = waitForReset = false;
            return null;
        }
        if (!combat && !waitForReset)
            clock?.Begin(now, late: !sawIdle);
        combat = true;
        if (queue == null || clock == null || waitForReset)
            return null;
        if (!Tracking)
        {
            if (clock.ActorBase != 0)
                clock.LoseSync();
            return null;
        }
        if (!alive)
            clock.LoseSync();
        else
            Position = clock.Update(now, casts, log);
        return queue.Next(Position);
    }
}
