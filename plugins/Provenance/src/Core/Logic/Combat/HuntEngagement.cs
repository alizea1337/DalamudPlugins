using System;

namespace Provenance.Core.Logic.Combat;

internal readonly record struct HuntCombatant(bool Combatant, bool Alive, bool Targetable)
{
    public bool Live => Combatant && Alive && Targetable;
    public bool Farm(bool offensiveTarget) => Live && offensiveTarget;
}

internal sealed class HuntEngagement
{
    /// <summary>How long one fight may run before it is left (or, against an attacker, counted as one that can't be fought off).</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    public ulong Target { get; private set; }
    private DateTime started;
    public bool LogTarget { get; private set; }

    public bool Defending { get; set; }

    // Eligibility belongs to the selected enemy. An unrelated attacker, a lost target or a monster
    // someone else killed before our first strike tells us nothing about Hunting Log credit.
    public bool CountLogFight(bool struck, bool deathSeen) => LogTarget && struck && deathSeen;

    public bool Select(ulong target, bool defend, DateTime now, bool eligible = false)
    {
        Defending = defend;
        if (target == Target) return false;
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
        LogTarget = false;
        Defending = false;
    }

    public void Resume(DateTime since, DateTime now)
    {
        if (Target != 0 && now > since) started += now - since;
    }

    public HuntLimit CheckLimit(DateTime now, bool pause, bool postDrop)
    {
        if (Target == 0 || postDrop && Defending || now - started < Limit) return HuntLimit.Continue;
        return pause && !postDrop ? HuntLimit.Pause : HuntLimit.Leave;
    }

    public static bool MayStrike(bool needed, bool fighting, bool defending) => defending || needed && !fighting;
    public static bool Defends(bool live, bool fighting, ulong target, ulong player, ulong buddy)
        => live && fighting && (target == player || buddy != 0 && target == buddy);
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
