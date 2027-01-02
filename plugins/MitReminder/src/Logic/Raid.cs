namespace MitReminder.Logic;

internal sealed class Raid
{
    public RaidLog Log { get; } = new();
    private Timeline? clock;
    private ReminderQueue? queue;
    private enum Pull { Joining, Ready, Active, AfterWipe }
    private Pull pull;
    private long lastIdle;

    public Visit Visit { get; } = new();
    public string? Job { get; private set; }
    public int Level { get; private set; }
    public Guid? ProfileId { get; private set; }
    public EncounterData? Data { get; private set; }
    public Position? Position { get; private set; }
    public bool WatchTimeline { get; set; }
    public string? LastSignal => clock?.LastSignal;
    public bool FromAct => clock?.FromAct == true;
    public ActState ActStatus
    {
        get;
        set
        {
            if (field != value)
                Log.Connection(value);
            field = value;
        }
    }
    public bool Tracking => queue != null && (queue.HasNext || WatchTimeline) && pull != Pull.AfterWipe;

    public bool MatchesActor(uint actor, uint dataId) => Position?.ActorId == actor &&
        dataId != 0 && clock?.ActorBase == dataId;

    // Ignore unrelated helpers before they can exhaust the framework scan's fixed buffer.
    public bool TryCollectCast(BossCast cast, Span<BossCast> buffer, ref int count)
    {
        if (clock == null || !clock.Relevant(cast))
            return true;
        if (count >= buffer.Length)
            return false;
        buffer[count++] = cast;
        return true;
    }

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
            {
                Log.Leave();
                Leave();
            }
            return false;
        }

        Clear();
        Data = EncounterData.For(Visit.Fight!.Code);
        clock = new Timeline(Data.Phases, Data.Hits);
        Log.Enter(Visit.Fight, job, level);
        return true;
    }

    public void Confirm(Saved profile, string slot, bool fakeMelee, int leadMs)
    {
        if (profile.Plan.Fight != Visit.Fight?.Code || Job == null)
            throw new InvalidDataException("Choose a profile for this duty.");
        var planned = Planner.Check(profile.Plan, slot, Job, Level);
        foreach (var row in planned)
            if (row.Use.Slot == slot && row.Active && !Data!.HasTarget(row))
                row.Failure = new(PlanIssue.Source, "The source of the damage is uncertain.");
        var next = new ReminderQueue(planned, slot, leadMs, Log);
        Visit.Confirm(slot, fakeMelee || Actions.IsRanged(Job));
        ProfileId = profile.Id;
        queue = next;
        Log.Confirm(profile.Plan, planned, slot, Job, Level, leadMs, pull == Pull.Active);
        Position = null;
        clock!.Stop();
        if (pull == Pull.Active)
            clock.Begin(0, late: true);
    }

    public void Suspend(Pause cause = Pause.GameState)
    {
        if (Visit.Fight != null)
            Log.Paused(cause);
        // The pull may start while the player or duty is unavailable. Require a fresh idle
        // observation before treating the next combat frame as pull zero.
        if (pull == Pull.Ready)
            pull = Pull.Joining;
        Position = null;
        clock?.LoseSync();
        queue?.Next(null);
    }

    public void Skip()
    {
        Log.Skip();
        Visit.Skip();
        ProfileId = null;
        Position = null;
        queue = null;
        clock?.Stop();
    }

    public void Wipe()
    {
        if (Visit.Fight != null)
            Log.Wipe();
        clock?.Stop();
        queue?.Reset();
        Position = null;
        pull = Pull.AfterWipe;
    }

    public void Leave()
    {
        if (Visit.Fight != null)
            Log.Leave();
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
        pull = Pull.Joining;
    }

    public Notice? Update(long now, bool inCombat, bool alive, ReadOnlySpan<BossCast> casts,
        ReadOnlySpan<ActSignal> log = default, Func<Notice, Availability>? check = null, bool overflow = false)
    {
        Position = null;
        // A player can drop combat (including on death) while the party is still fighting.
        // Only a duty wipe or recommence may rearm the queue for another pull in this visit.
        if (!inCombat && pull != Pull.Active)
        {
            if (alive)
            {
                lastIdle = now;
                pull = Pull.Ready;
            }
            else if (pull == Pull.Ready)
                pull = Pull.Joining;
            return null;
        }
        if (pull == Pull.AfterWipe)
            return null;
        if (pull != Pull.Active)
        {
            // A stall can span the start of combat without an explicit suspension.
            bool late = pull != Pull.Ready || now - lastIdle is < 0 or > Timeline.Tolerance;
            clock?.Begin(now, late);
            pull = Pull.Active;
            if (Visit.Fight != null)
                Log.Begin(late);
        }
        if (!inCombat || !alive || overflow)
        {
            Suspend(overflow ? Pause.Overflow : !alive ? Pause.Dead : Pause.OutOfCombat);
            return null;
        }
        if (queue == null || clock == null)
            return null;
        Log.Paused(!queue.HasNext ? Pause.NoPendingUses : Pause.None);
        if (!Tracking)
        {
            if (clock.ActorBase != 0)
                clock.LoseSync();
            return null;
        }
        Position = clock.Update(now, casts, log);
        Log.Sync(clock, Position);
        return queue.Next(Position, check);
    }
}
