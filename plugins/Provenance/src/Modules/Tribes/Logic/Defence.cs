using System;
using System.Linq;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>What the run does about what attacks it between quests.</summary>
public enum DefenceStep
{
    /// <summary>Nothing to answer (or a class that doesn't fight): the trip goes on.</summary>
    CarryOn,
    /// <summary>On one's own mount, past what attacks (<see cref="StepRules.RidesOn"/>): the trip goes on.</summary>
    RideOn,
    /// <summary>Fight <see cref="DefencePlan.Enemy"/>; the trip waits.</summary>
    Fight,
    /// <summary>In combat with nothing the run can fight just now: the trip waits.</summary>
    Wait,
    /// <summary>Held back for too long: the player's.</summary>
    Ask,
}

/// <summary>A decision of <see cref="Defence"/>, with the reason in plain words.</summary>
public sealed record DefencePlan(DefenceStep Step, string What, StepEnemy? Enemy = null);

/// <summary>
/// The run's own trips (to a giver, between the batch's parts) have no quest's step to fight from: what attacks the
/// character or the chocobo on a combat job is fought here, by the same filter and order as a quest's fight (with no
/// quest, only what attacks is fought), and the trip goes on once nothing does. On one's own mount the trip rides on
/// for a while first. Something that can't be hit holds the trip for <see cref="BlockWatch.Limit"/> at most, then the
/// player is asked. A class that doesn't fight carries on. No game calls.
/// </summary>
public static class Defence
{
    private static readonly QuestScript None = new();

    /// <param name="rodeOnSince">When the trip began riding on past what attacks (default: it hasn't).</param>
    public static DefencePlan Decide(StepSnapshot s, StepMemory m, DateTime rodeOnSince, DateTime now)
    {
        if (!s.Fighter || s.Flying) return new DefencePlan(DefenceStep.CarryOn, s.Fighter ? "in the air: nothing follows there" : "a class that doesn't fight carries on");
        var attacked = s.Hostiles.Any(e => e.Attacking);
        if (!attacked && !s.InCombat)
        {
            m.HeldSince = default;
            return new DefencePlan(DefenceStep.CarryOn, "nothing attacks");
        }
        if (attacked && StepRules.RidesOn(None, s, rodeOnSince, now)) return new DefencePlan(DefenceStep.RideOn, "riding on past what attacks");
        if (EnemyRules.Next(None, s, m) is { } enemy)
            return new DefencePlan(DefenceStep.Fight, "fight back: " + EnemyRules.Judge(None, s, enemy, m).Why, enemy);
        if (StepRules.Held(m, now) is { } ask) return new DefencePlan(DefenceStep.Ask, ask.What);
        return new DefencePlan(DefenceStep.Wait, attacked ? StepRules.HeldByAttacker : "in combat: the trip waits until that's over");
    }
}
