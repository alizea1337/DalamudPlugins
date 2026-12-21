using System;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Game;
using Provenance.Core.Logic.Combat;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: knock-outs and duties.
internal sealed partial class RunEngine
{
    /// <summary>
    /// Knocked out: accept a raise or return to the home point, then carry on where the run was. After
    /// three knock-outs the run stops.
    /// </summary>
    private unsafe bool HandleKnockOut(bool dead)
    {
        if (dead)
        {
            if (!knockedOut)
            {
                if (Stage == RunStage.Hunt) Hunt.InterruptQuiet(CalmInterruption.Knockout);
                knockedOut = true;
                knockedOutAt = DateTime.UtcNow;
                limits.KnockOut();
                Gather.Pause();
                if (Stage == RunStage.Gather) Fish.Pause();
                CancelNodeTrip();
                Navigator.Stop();
                if (limits.KnockOuts > MaxKnockOuts)
                {
                    Stop(L($"Knocked out {limits.KnockOuts} times; stopping."), true, now: true);
                    return true;
                }
                Headline = L("Knocked out");
                Add(L($"Knocked out ({limits.KnockOuts} of {MaxKnockOuts}); getting back up, then carrying on."), true);
            }
            // Give a party member a moment to raise, then take a raise or the home point: only the game's own questions
            // for those (a party invite or anything else is left alone), and never longer than the limit.
            var down = DateTime.UtcNow - knockedOutAt;
            if (down > Questions.KnockOutLimit)
            {
                Stop(L($"Knocked out for {Questions.KnockOutLimit.TotalMinutes:0} minutes without a raise or a way home; stopping."), true, now: true);
                return true;
            }
            if (down > TimeSpan.FromSeconds(4) && Questions.Answer(Questions.KnockOut) == QuestionAnswer.Unclickable)
                Stop(L($"Knocked out, and {Questions.UnclickableReason}; stopping."), true, now: true);
            return true;
        }
        if (!knockedOut) return false;
        if (revivedAt == default) revivedAt = DateTime.UtcNow;
        if (Services.Condition[ConditionFlag.BetweenAreas] || DateTime.UtcNow - revivedAt < TimeSpan.FromSeconds(4)) return true;
        knockedOut = false;
        revivedAt = default;
        Add(L("Back up; carrying on."), false);
        if (Phase == RunPhase.Running && Stage == RunStage.Gather && !craftingBetween) HandBackToGathering(log: false, interrupted: true);
        else if (Stage == RunStage.ToPlace) ResumeTripToPlace(); // up again: the trip starts over from here
        return false;
    }

    private static bool InDuty => GameState.InDuty;

    /// <summary>
    /// A duty pop takes over: pause gathering, fishing or crafting, carry on once the duty is over. A run the player paused
    /// stays paused through it, and says so.
    /// </summary>
    private bool HandleDuty()
    {
        var inDuty = InDuty;
        if (inDuty && !pausedForDuty)
        {
            if (Stage == RunStage.Hunt) Hunt.InterruptQuiet(CalmInterruption.Duty);
            pausedForDuty = true;
            Gather.Pause();
            if (Stage == RunStage.Gather) Fish.Pause();
            CancelNodeTrip();
            if (Phase != RunPhase.Paused) Headline = L("Paused for a duty");
            Add(L("Duty started; the run waits until it ends."), false);
            return true;
        }
        if (!pausedForDuty) return false;
        if (inDuty) return true;
        pausedForDuty = false;
        if (Phase != RunPhase.Paused) Add(L("Duty over; carrying on."), false);
        if (Phase == RunPhase.Running && Stage == RunStage.Gather && !craftingBetween) HandBackToGathering(log: false, interrupted: true);
        else if (Stage == RunStage.ToPlace) ResumeTripToPlace(); // back from the duty: the trip starts over from here
        return false;
    }
}
