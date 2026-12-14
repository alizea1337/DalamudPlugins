using System;

namespace Provenance.Core.Logic.Combat;

internal readonly record struct HuntCombatant(bool Combatant, bool Alive, bool Targetable)
{
    public bool Live => Combatant && Alive && Targetable;
    public bool Farm(bool offensiveTarget) => Live && offensiveTarget;
}

internal enum HuntEnemy { Excluded, Other, Mark }
internal enum HuntContact { Fight, Wait, Leave }
internal enum HuntMove { None, Closer, Stop }

internal sealed class HuntEngagement
{
    /// <summary>How long one fight may run before it is left (or, against an attacker, counted as one that can't be fought off).</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    public ulong Target { get; private set; }
    private DateTime started;
    private DateTime? lostTarget;
    public bool LogTarget { get; private set; }

    public bool Defending { get; set; }
    public HuntStep AfterFight { get; private set; } = HuntStep.Search;

    // Eligibility belongs to the selected enemy. An unrelated attacker, a lost target or a monster
    // someone else killed before our first strike tells us nothing about Hunting Log credit.
    public bool CountLogFight(bool struck, bool deathSeen) => LogTarget && struck && deathSeen;

    // Called on a lost or dead enemy. A delayed hit can kill the mark while we close the gap again.
    public bool WaitForLoot(HuntStep step, bool struck, bool deathSeen)
        => step == HuntStep.Fight || step == HuntStep.Approach && CountLogFight(struck, deathSeen);

    public static bool MovingWhenStunned(HuntStep step) => step is HuntStep.Travel or HuntStep.Approach or HuntStep.Fight;

    // Keep checking for adds even after the mark fights back. Once we switch to one,
    // finish that fight before considering the others, regardless of who is closer.
    public bool LookForAttacker(HuntStep step, bool huntingLog, bool postDrop) => step switch
    {
        HuntStep.Search or HuntStep.Travel or HuntStep.Calm => true,
        HuntStep.Approach or HuntStep.Fight => !Defending || huntingLog && LogTarget,
        HuntStep.Gear => postDrop || huntingLog,
        _ => false
    };

    /// <summary>Only for confirmed attackers. Break ties by distance.</summary>
    public int? DefenceRank(ulong id, HuntEnemy enemy) => enemy switch
    {
        HuntEnemy.Other => 0,
        HuntEnemy.Mark => id == Target ? 1 : 2,
        _ => null
    };

    public HuntContact Contact(HuntEnemy enemy, bool fighting, bool attackingUs, bool noTarget, bool struck, DateTime now)
    {
        if (enemy == HuntEnemy.Excluded) return HuntContact.Leave;
        if (attackingUs)
        {
            Defending = true;
            lostTarget = null;
            return HuntContact.Fight;
        }
        // Briefly losing a target during a cast is different from switching to another player.
        if (fighting && noTarget && (Defending || struck))
        {
            lostTarget ??= now;
            return now - lostTarget.Value < TimeSpan.FromSeconds(2) ? HuntContact.Wait : HuntContact.Leave;
        }
        lostTarget = null;
        return !Defending && !fighting && enemy == HuntEnemy.Mark ? HuntContact.Fight : HuntContact.Leave;
    }

    public bool Select(ulong target, bool defend, DateTime now, bool eligible = false, HuntStep? interrupted = null)
    {
        Defending = defend;
        if (target == Target) return false;
        // A fight on the way out cancels travel. Restart the trip after the last attacker,
        // even if we changed defenders before the interrupted fight ended.
        if (interrupted is HuntStep.Gear or HuntStep.Travel) AfterFight = HuntStep.Gear;
        lostTarget = null;
        Target = target;
        LogTarget = eligible;
        started = now;
        return true;
    }

    /// <summary>
    /// A fight against an attacker is under way: the engaged target is one, or another attacker is about. Never for a character
    /// that is knocked out, whose engagement is left as it was (the hunter doesn't tick then), so a stop waits for nothing.
    /// </summary>
    public bool UnderWay(bool alive, Func<bool> attackerAbout) => alive && (Defending || attackerAbout());

    public void Clear()
    {
        Target = 0;
        AfterFight = HuntStep.Search;
        lostTarget = null;
        LogTarget = false;
        Defending = false;
    }

    public void Resume(DateTime since, DateTime now)
    {
        if (Target == 0 || now <= since) return;
        started += now - since;
        lostTarget += now - since;
    }

    public HuntLimit CheckLimit(DateTime now, bool pause, bool postDrop)
    {
        if (Target == 0 || postDrop && Defending || now - started < Limit) return HuntLimit.Continue;
        return pause && !postDrop ? HuntLimit.Pause : HuntLimit.Leave;
    }

    public static bool MayStrike(bool needed, bool fighting, bool defending) => defending || needed && !fighting;

    public static HuntMove Movement(uint next, uint placement, bool closingIn, bool huntingLog)
    {
        // A log hunt also checks reach without the recast timer when no combo step is ready.
        if (next == 0 && !huntingLog) return HuntMove.None;
        if (ComboChain.OutOfReach(placement, includeActionStatus: huntingLog)) return HuntMove.Closer;
        return closingIn && placement == 0 ? HuntMove.Stop : HuntMove.None;
    }

    public static bool NoTarget(ulong target) => target is 0 or 0xE000_0000;

    public static bool Defends(bool live, bool fighting, ulong target, ulong player, ulong buddy, ulong castTarget = 0)
    {
        if (!live || !fighting) return false;
        if (NoTarget(target)) target = castTarget;
        return !NoTarget(target) && (target == player || target == buddy);
    }
}

internal enum HuntLimit { Continue, Leave, Pause }
internal enum HuntStep { Idle, Gear, Travel, Search, Approach, Fight, Loot, Calm, Done, Failed, NoOrders }
internal enum AfterHuntDrop { Calm, Pause, Gear, Travel }

internal readonly record struct HuntGoal(int Start, int Amount)
{
    public static HuntStep FirstStep(int orders) => orders == 0 ? HuntStep.NoOrders : HuntStep.Gear;

    public static AfterHuntDrop AfterCredit(int remainingOrders, bool pausing, bool preparingGear)
    {
        if (remainingOrders == 0) return AfterHuntDrop.Calm;
        if (pausing) return AfterHuntDrop.Pause;
        return preparingGear ? AfterHuntDrop.Gear : AfterHuntDrop.Travel;
    }

    public int Target => Start + Amount;
    public bool Met(int bags) => bags >= Target;
}

internal enum CompanionAction { Continue, Summon, Stance }
internal enum MountAction { Continue, Dismount, GiveUp }

internal sealed class HuntAttempts
{
    private int used;

    public CompanionAction Companion(bool summoned, bool canSummon, bool stanceSet)
    {
        // Only a chocobo that is out with its stance set counts as a success and renews the attempts, so one that keeps
        // vanishing before its stance is confirmed still runs out of them.
        if (summoned && stanceSet) used = 0;
        if (!summoned) return canSummon && Take() ? CompanionAction.Summon : CompanionAction.Continue;
        return !stanceSet && Take() ? CompanionAction.Stance : CompanionAction.Continue;
    }

    public MountAction Mount(bool mounted)
        => !mounted ? MountAction.Continue : Take() ? MountAction.Dismount : MountAction.GiveUp;

    private bool Take()
    {
        if (used >= 4) return false;
        used++;
        return true;
    }
}
