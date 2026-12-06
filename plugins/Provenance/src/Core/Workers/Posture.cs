using System;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// Stands a seated character up when the run is about to act (<see cref="StandUpGate"/>, asked through
/// <see cref="Seat.StandFirst"/>) or starts or resumes while seated: the game refuses a teleport, mount or cast while seated,
/// and the run would wait for an arrival that never comes. A player who sits while the run only waits stays seated. While it
/// stands up the activities wait; if it stays seated, what works is paused (stopped only where it can't pause).
/// </summary>
internal sealed class Posture
{
    private readonly CoreContext core;
    private readonly StandUpGate gate = new();
    private Seat.Pose? lastSeat;
    private string lastAsk = "";
    private bool wasWorking;
    private DateTime lastFault;

    public Posture(CoreContext core) => this.core = core;

    /// <summary>
    /// True while the activities are to wait this frame. Its own faults are caught here and never hold the activities
    /// (logged once a minute).
    /// </summary>
    public bool HoldsActivities()
    {
        try { return Tick(); }
        catch (Exception e)
        {
            if (DateTime.UtcNow - lastFault > TimeSpan.FromMinutes(1)) Services.Log.Error(e, "Standing up before the run failed");
            lastFault = DateTime.UtcNow;
            return false;
        }
    }

    private bool Tick()
    {
        var working = core.Activities.AnyWorking;
        var started = working && !wasWorking;
        wasWorking = working;
        var ask = Seat.TakeAsk();
        if (!working)
        {
            gate.Next(DateTime.UtcNow, new StandView(Working: false, Seated: false));
            return false;
        }
        var seat = Seat.Current();
        if (seat != null) lastSeat = seat;
        if (ask != null) lastAsk = ask;
        else if (started) lastAsk = "the start";
        var c = Services.Condition;
        var view = new StandView(working, seat != null, Asked: ask != null, Started: started, CanStand: seat?.CanStand == true,
            MayPress: MayPress(c), Busy: Busy(c), OwnPose: Seat.OwnPose);
        var d = gate.Next(DateTime.UtcNow, view);
        switch (d.Step)
        {
            case StandStep.Press:
                var (emote, taken) = Seat.StandUp(seat!.Value, d.Attempt);
                DebugLog.Write("run", $"seated ({seat}) before {lastAsk} while {Who()} works: standing up, try {d.Attempt} of {StandUpGate.Tries}, emote {emote}, "
                                      + (taken ? "the game took it" : "the game refused it"));
                if (d.Attempt == 1) core.Activities.Note(L("Standing up first: the game doesn't teleport, ride or cast while the character sits."));
                return true;
            case StandStep.Wait:
                return true;
            case StandStep.GiveUp:
                DebugLog.Write("run", $"still seated ({lastSeat}) after {d.Attempt} stand-up tr{(d.Attempt == 1 ? "y" : "ies")}: pausing {Who()} (stopped where it can't pause)");
                core.Activities.PauseWorking(StandUpGate.PauseReason, StandUpGate.StopReason);
                return true;
            default:
                if (d.Stood) DebugLog.Write("run", $"standing now ({lastSeat}); {Who()} goes on");
                return false;
        }
    }

    /// <summary>The game would take the emote now: not mid-cast, fishing, gathering, crafting, mounted, in an event or a scene.</summary>
    private static bool MayPress(Dalamud.Plugin.Services.ICondition c)
        => Services.Objects.LocalPlayer != null && !Scene.Busy
           && !c[ConditionFlag.Casting] && !c[ConditionFlag.Fishing] && !c[ConditionFlag.Gathering] && !c[ConditionFlag.Crafting]
           && !c[ConditionFlag.Mounted] && !c[ConditionFlag.InFlight]
           && !c[ConditionFlag.OccupiedInEvent] && !c[ConditionFlag.OccupiedInQuestEvent];

    /// <summary>A loading screen or a cutscene: its time doesn't count towards the stand-up's limit.</summary>
    private static bool Busy(Dalamud.Plugin.Services.ICondition c)
        => c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51] || c[ConditionFlag.OccupiedInCutSceneEvent]
           || c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.WatchingCutscene78];

    private string Who() => core.Activities.Current?.Name ?? "the activity";
}
