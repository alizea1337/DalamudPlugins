using System;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// Stands a seated character up before the activities act (<see cref="StandUpGate"/>): a run started while sitting
/// (/groundsit, a chair, a bed) would have its teleport, mount or cast refused by the game, and would wait for an arrival
/// that never comes. While it stands up the activities wait; if it stays seated, everything working stops with the reason.
/// </summary>
internal sealed class Posture
{
    private readonly CoreContext core;
    private readonly StandUpGate gate = new();
    private Seat.Pose? lastSeat;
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
        var seat = working ? Seat.Current() : null;
        if (seat != null) lastSeat = seat;
        var d = gate.Next(DateTime.UtcNow, working, seat != null, MayPress());
        switch (d.Step)
        {
            case StandStep.Press:
                var (emote, taken) = Seat.StandUp(seat!.Value, d.Attempt);
                DebugLog.Write("run", $"seated ({seat}) while {Who()} works: standing up, try {d.Attempt} of {StandUpGate.Tries}, emote {emote}, "
                                      + (taken ? "the game took it" : "the game refused it"));
                if (d.Attempt == 1) core.Activities.Note(L("Standing up first: the game doesn't teleport, ride or cast while the character sits."));
                return true;
            case StandStep.Wait:
                return true;
            case StandStep.GiveUp:
                DebugLog.Write("run", $"still seated ({lastSeat}) after {d.Attempt} stand-up tr{(d.Attempt == 1 ? "y" : "ies")}: stopping {Who()}");
                core.Activities.StopWorking(d.Reason);
                return true;
            default:
                if (d.Stood) DebugLog.Write("run", $"standing now ({lastSeat}); {Who()} goes on");
                return false;
        }
    }

    /// <summary>Not during a loading screen, a cutscene, a scene's event or a cast: the stand-up waits for those (bounded by the gate).</summary>
    private static bool MayPress()
    {
        var c = Services.Condition;
        return Services.Objects.LocalPlayer != null && !Scene.Busy
               && !c[ConditionFlag.BetweenAreas] && !c[ConditionFlag.BetweenAreas51] && !c[ConditionFlag.Casting]
               && !c[ConditionFlag.OccupiedInEvent] && !c[ConditionFlag.OccupiedInQuestEvent] && !c[ConditionFlag.OccupiedInCutSceneEvent]
               && !c[ConditionFlag.WatchingCutscene] && !c[ConditionFlag.WatchingCutscene78];
    }

    private string Who() => core.Activities.Current?.Name ?? "the activity";
}
