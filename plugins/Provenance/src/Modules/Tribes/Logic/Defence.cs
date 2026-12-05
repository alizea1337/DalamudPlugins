using System;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>What the run does about what attacks it outside a quest's steps.</summary>
public enum DefenceStep
{
    /// <summary>Nothing to answer (or a class that doesn't fight, on the ground): the run goes on.</summary>
    CarryOn,
    /// <summary>On one's own mount, on a trip on the ground, past what attacks (<see cref="StepRules.RidesOn"/>): the trip goes on.</summary>
    RideOn,
    /// <summary>Fight <see cref="DefencePlan.Enemy"/>; the run's own work waits.</summary>
    Fight,
    /// <summary>In combat with nothing the run can fight just now: the run's own work waits.</summary>
    Wait,
    /// <summary>Held back for too long: the player's.</summary>
    Ask,
}

/// <summary>A decision of <see cref="Defence"/>, with the reason in plain words.</summary>
public sealed record DefencePlan(DefenceStep Step, string What, StepEnemy? Enemy = null);

/// <summary>
/// The run's own work outside a quest's steps (a trip to a giver, the visit there, between visits) has no quest's step
/// to fight from: what attacks the character or the chocobo on a combat job is fought here, by the same filter and
/// order as a quest's fight (with no quest, only what attacks is fought), and the work goes on once nothing does. On a
/// trip on the ground, on one's own mount, it rides on for a while first; a trip that must teleport, and the work at
/// the giver, can't go on in combat at all. Something that can't be hit holds the run for
/// <see cref="BlockWatch.Limit"/> from its start; so does a wait in combat for nothing the run can fight (and, where
/// the run can't go on in combat, a class that doesn't fight); then the player is asked. Both clocks are kept until
/// the character has been out of combat for <see cref="StepRules.CalmFor"/>. No game calls.
/// </summary>
public static class Defence
{
    private static readonly QuestScript None = new();

    /// <param name="rodeOnSince">When the trip began riding on past what attacks (default: it hasn't).</param>
    /// <param name="groundTrip">
    /// A trip on the ground in this zone: it may go on in combat (riding on; a class that doesn't fight walks on).
    /// </param>
    public static DefencePlan Decide(StepSnapshot s, StepMemory m, DateTime rodeOnSince, DateTime now, bool groundTrip)
    {
        if (StepRules.Settle(s, m, now))
        {
            m.CantHit.Clear();
            m.GivenUp.Clear();
            m.Fought.Clear();
        }
        var attacked = s.Hostiles.Any(e => e.Attacking);
        if (!attacked && !s.InCombat) return new DefencePlan(DefenceStep.CarryOn, L("nothing attacks"));
        if (s.Flying) return new DefencePlan(DefenceStep.CarryOn, L("in the air: nothing follows there"));
        if (!s.Fighter)
            return groundTrip ? new DefencePlan(DefenceStep.CarryOn, L("a class that doesn't fight walks on")) : CombatWait(m, now);
        if (attacked && groundTrip && StepRules.RidesOn(None, s, rodeOnSince, now))
        {
            m.CombatWaitSince = default;
            return new DefencePlan(DefenceStep.RideOn, L("riding on past what attacks"));
        }
        if (EnemyRules.Next(None, s, m) is { } enemy)
        {
            m.CombatWaitSince = default;
            return new DefencePlan(DefenceStep.Fight, L($"fight back: {EnemyRules.Judge(None, s, enemy, m).Why}"), enemy);
        }
        if (EnemyRules.AttackedBeyondReach(s, m))
            return StepRules.Held(m, now) is { } ask ? new DefencePlan(DefenceStep.Ask, ask.What) : new DefencePlan(DefenceStep.Wait, StepRules.HeldByAttacker);
        return CombatWait(m, now);
    }

    /// <summary>A wait in combat for nothing the run can fight, from its start: past <see cref="BlockWatch.Limit"/> the player is asked.</summary>
    private static DefencePlan CombatWait(StepMemory m, DateTime now)
    {
        if (m.CombatWaitSince == default) m.CombatWaitSince = now;
        return now - m.CombatWaitSince > BlockWatch.Limit
            ? new DefencePlan(DefenceStep.Ask, StepRules.CombatTooLong)
            : new DefencePlan(DefenceStep.Wait, L("in combat: waiting until that's over"));
    }
}
