using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Combat;

/// <summary>One step of a job's basic combo as the game has it now.</summary>
/// <param name="Base">The action id in the kit (Split Shot).</param>
/// <param name="Adjusted">What the game turns it into at the character's level (Heated Split Shot).</param>
/// <param name="ComboFrom">The action the adjusted one continues (the Action sheet's ActionCombo); 0 for an opener.</param>
/// <param name="Ready">It can be used on the target right now.</param>
public readonly record struct ComboStep(uint Base, uint Adjusted, uint ComboFrom, bool Ready);

/// <summary>What the fighter does after a refusal for its place: wait, turn to the enemy, walk, or give the fight up (nothing nearer to try).</summary>
public enum RefusalMove { Wait, Face, Walk, GiveUp }

/// <summary>
/// Picks the next weaponskill of a basic 1-2-3 combo from the game's own combo data, so upgraded actions (Heated Slug
/// Shot continues Heated Split Shot) keep the chain going.
/// </summary>
public static class ComboChain
{
    /// <summary>LogMessage rows for a blocked view (562, 599) or a target out of reach (565–566, 597–598).</summary>
    public static bool OutOfReach(uint status, bool includeActionStatus = true)
        => status is 562 or 565 or 566 || includeActionStatus && status is 597 or 598 or 599;

    /// <summary>Refusals in a row before <see cref="OnRefusal"/> moves (the hunter and the quest fighter both wait this long).</summary>
    public const int CloseInAfter = 3;

    /// <summary>
    /// The refusal count a walk leaves standing (twice <see cref="CloseInAfter"/>): refusals while walking in don't add up
    /// to <see cref="OnRefusal"/> giving the fight up.
    /// </summary>
    public const int RefusalsAfterWalk = 2 * CloseInAfter;

    /// <summary>
    /// Where to stand after an action was refused for the character's place (<see cref="OutOfReach"/>), the
    /// <paramref name="refused"/>-th time in a row. Before <paramref name="closeInAfter"/> refusals: wait. A blocked view
    /// closes in to melee distance; beyond the kit's reach the walk goes to just inside it (a ranged job stays at range).
    /// Inside reach the game gives "not in range" (565) for a target behind the character too: a ranged job turns to face
    /// it, and walks in only if the refusals go on (twice <paramref name="closeInAfter"/>), so a real range refusal can't
    /// stall. A melee job closes in at once, as before. Still refused right beside it after four times
    /// <paramref name="closeInAfter"/>, nothing nearer is left to try: the fight is given up rather than waited out.
    /// </summary>
    /// <param name="reach">The kit's reach plus the enemy's hitbox.</param>
    /// <param name="close">Melee distance plus the enemy's hitbox.</param>
    public static (RefusalMove Move, float To) OnRefusal(uint status, float distance, float reach, float close, bool melee,
        int refused, int closeInAfter = CloseInAfter)
    {
        if (refused < closeInAfter) return (RefusalMove.Wait, 0);
        var meleeSpot = Math.Max(1f, close - 0.5f);
        var blockedView = status is 562 or 599;
        if (!blockedView && distance > reach) return (RefusalMove.Walk, melee ? meleeSpot : Math.Max(1f, reach - 1f));
        if ((blockedView || melee || refused >= 2 * closeInAfter) && distance > close + 0.5f) return (RefusalMove.Walk, meleeSpot);
        if (refused >= 4 * closeInAfter && distance <= close + 0.5f) return (RefusalMove.GiveUp, 0);
        return (RefusalMove.Face, 0);
    }

    /// <summary>
    /// More than this to run (yalms) and the hunter mounts up (<see cref="MountToHunt"/>). Mount, take-off, landing and dismount take
    /// 7 to 8 s of an approach whatever its length, in which it runs about 40.
    /// </summary>
    public const float HuntMountFrom = 40f;

    /// <summary>A run to an enemy that is still far off after this long leads round something: 40 yalms take 7 s.</summary>
    private static readonly TimeSpan RunAtMost = TimeSpan.FromSeconds(12);

    /// <summary>
    /// The same for one that has come near by then: a winding way still gets there, so it has twice the time. The limit on foot
    /// (<see cref="ApproachLeast"/>) comes later still.
    /// </summary>
    private static readonly TimeSpan RunNearAtMost = 2 * RunAtMost;

    /// <summary>
    /// Whether the hunter mounts up to go for an enemy (riding or flying, as the trip finds quicker; a flight lands beside it):
    /// only a far one, only when the character can mount now, and not while something attacks the character or its chocobo
    /// or it is in a fight (no mount then), when it goes straight at it on foot.
    /// </summary>
    /// <param name="reach">From where the job strikes: a run ends there, a mounted approach beside the enemy.</param>
    /// <param name="mounted">In the saddle already: staying there costs nothing, so the whole distance counts.</param>
    public static bool MountToHunt(float distance, float reach, bool mounted, bool canMount, bool defending, bool inCombat)
        => (mounted ? distance : distance - reach) > HuntMountFrom && (mounted || canMount) && !defending && !inCombat;

    /// <summary>
    /// The approach on foot leads nowhere (<paramref name="noWay"/>, or <paramref name="onFoot"/> for a while and still out of reach): the
    /// mount after all, whose flight gets to a ledge or over a wall. Only for an enemy that is far, or was as the run began.
    /// </summary>
    /// <param name="began">How far away the enemy was as the run began.</param>
    public static bool MountAfterAll(float distance, float began, bool noWay, TimeSpan onFoot, bool canMount, bool defending, bool inCombat)
        => (noWay || onFoot >= (distance > HuntMountFrom ? RunAtMost : RunNearAtMost))
           && MountToHunt(Math.Max(distance, began), reach: 0, mounted: false, canMount, defending, inCombat);

    /// <summary>The least time an approach may take (the limit on foot), and the most however far the ride or flight.</summary>
    public static readonly TimeSpan ApproachLeast = TimeSpan.FromSeconds(45), ApproachMost = TimeSpan.FromSeconds(90);

    /// <summary>Seconds a mounted approach's limit leaves over its time at riding speed (take-off and landing, a winding way, the enemy moving off).</summary>
    private const float ApproachSpare = 15f;

    /// <summary>
    /// How long the hunter's approach may take before it leaves the enemy: on foot <see cref="ApproachLeast"/>; mounted the
    /// mount plus the way at riding speed (a flight is quicker) plus <see cref="ApproachSpare"/>, between
    /// <see cref="ApproachLeast"/> and <see cref="ApproachMost"/>.
    /// </summary>
    public static TimeSpan ApproachLimit(float distance, bool mounted, float mountSeconds, float rideSpeed)
        => !mounted ? ApproachLeast
            : TimeSpan.FromSeconds(Math.Clamp(mountSeconds + distance / Math.Max(1f, rideSpeed) + ApproachSpare, ApproachLeast.TotalSeconds, ApproachMost.TotalSeconds));

    /// <summary>
    /// How close (yalms, across) the walk to an enemy ends so that it's within <paramref name="reach"/>: a yalm inside it, or half a yalm
    /// where the height decides. The reach is measured in a straight line and the walk's end across, so beside an enemy that stands higher or lower (a rock, a
    /// terrace edge) and is still out of reach, the walk goes on until the height is allowed for. Further off the usual distance
    /// stands: the height here says nothing about where the walk ends.
    /// </summary>
    /// <param name="reach">The kit's reach plus the enemy's hitbox.</param>
    public static float WalkWithin(float reach, Vector3 from, Vector3 enemy)
    {
        var usual = Math.Max(1f, reach - 1f);
        var up = MathF.Abs(enemy.Y - from.Y);
        if (up >= reach || Vector2.Distance(new(from.X, from.Z), new(enemy.X, enemy.Z)) > reach) return usual;
        return Math.Clamp(MathF.Sqrt(reach * reach - up * up) - 0.5f, 1f, usual);
    }

    /// <summary>How much further than melee distance a ranged job first closes in when its actions don't hurt the enemy.</summary>
    public const float NearRange = 6f;

    /// <summary>
    /// Where to close in to when actions go out and the enemy's health doesn't drop (they don't land from where the character
    /// stands): a ranged job first to near range (<see cref="NearRange"/> past melee distance), then, should that not help either,
    /// to melee distance; a melee job to melee distance. Only a spot nearer than both where the character stands and the last
    /// close-in (<paramref name="last"/>, null since the enemy was last hurt); null when none is left.
    /// </summary>
    /// <param name="close">Melee distance plus the enemy's hitbox.</param>
    public static float? UnhurtCloseIn(bool melee, float distance, float close, float? last)
    {
        foreach (var spot in melee ? new[] { close } : new[] { close + NearRange, close })
            if (spot < (last ?? float.MaxValue) && distance > spot + 0.5f) return spot;
        return null;
    }

    /// <summary>
    /// The action to use now: the step that continues <paramref name="last"/> (the combo action the game remembers, or
    /// the one this plugin used last while the combo window is open), else the opener. 0 while the step it should be
    /// isn't ready (the global cooldown): pressing the opener then would break the combo.
    /// </summary>
    /// <param name="steps">The kit's steps the character can use at its level, opener first.</param>
    /// <param name="giveUpWaiting">The continuation has stayed unusable longer than a cooldown lasts (an action the
    /// encounter doesn't allow): start over with the opener rather than wait for ever.</param>
    public static uint Next(IReadOnlyList<ComboStep> steps, uint last, bool giveUpWaiting = false)
    {
        if (steps.Count == 0) return 0;
        if (Continuation(steps, last) is { } step && !(giveUpWaiting && !step.Ready))
            return step.Ready ? step.Adjusted : 0;
        return steps[0].Ready ? steps[0].Adjusted : 0;
    }

    /// <summary>The step that continues <paramref name="last"/>, if any.</summary>
    public static ComboStep? Continuation(IReadOnlyList<ComboStep> steps, uint last)
    {
        if (last == 0) return null;
        foreach (var step in steps)
            if (step.ComboFrom != 0 && (step.ComboFrom == last || Continues(steps, step.ComboFrom, last))) return step;
        return null;
    }

    /// <summary>
    /// The combo action a step continues may be named by its base id while the game reports the upgraded one (or the
    /// other way round): the same kit step either way.
    /// </summary>
    private static bool Continues(IReadOnlyList<ComboStep> steps, uint comboFrom, uint last)
    {
        foreach (var s in steps)
            if ((s.Base == comboFrom || s.Adjusted == comboFrom) && (s.Base == last || s.Adjusted == last)) return true;
        return false;
    }

    /// <summary>
    /// The combo action to continue from: the game's while its combo timer runs; otherwise the weaponskill this plugin
    /// used last, while it is recent enough to still be in the combo window (should the game's combo memory not read).
    /// </summary>
    public static uint Last(uint gameCombo, bool gameTimerRunning, uint ownLast, TimeSpan sinceOwnLast, TimeSpan window)
        => gameTimerRunning && gameCombo != 0 ? gameCombo : ownLast != 0 && sinceOwnLast < window ? ownLast : 0;
}

internal sealed class ComboMemory
{
    private uint job, last;
    private DateTime used;
    private DateTime? waiting;

    public void Observe(uint currentJob, bool alive)
    {
        if (!alive || job != currentJob)
        {
            last = 0;
            waiting = null;
        }
        job = currentJob;
    }

    public void Used(uint action, DateTime now) { last = action; used = now; }

    public uint Last(uint game, bool timer, DateTime now)
        => ComboChain.Last(game, timer, last, now - used, TimeSpan.FromSeconds(30));

    public bool GiveUpWaiting(bool stuck, DateTime now)
    {
        if (!stuck) waiting = null;
        else waiting ??= now;
        return waiting is { } since && now - since > TimeSpan.FromSeconds(3);
    }
}

/// <summary>How the wait for calm after a hunt stands.</summary>
public enum CalmState { Waiting, Quiet, Paused, TimedOut }

public enum CalmInterruption { Combat, Duty, Knockout, Unobserved }

/// <summary>The minute runs until quiet is observed. A duty or raise suspends observation until the run returns.</summary>
public sealed class CombatCalm(TimeSpan calm, TimeSpan limit)
{
    private DateTime? since, deadline;
    private CalmInterruption interruption;
    private bool Suspended => interruption is CalmInterruption.Duty or CalmInterruption.Knockout;
    public bool Active { get; private set; }

    internal void ObserveDrops(bool allSatisfied, DateTime now)
    {
        if (allSatisfied == Active) return;
        if (allSatisfied) Begin(now);
        else Reset();
    }

    public void Begin(DateTime now)
    {
        if (Active && !Suspended) return;
        Active = true;
        deadline = now + limit;
        interruption = CalmInterruption.Combat;
    }

    /// <summary>
    /// One deadline check's classification: a knock-out or duty the hunter sees comes first, then what the caller reports
    /// (a busy scene, its own knock-out or duty), then the hunter's own "can't see" (loading screen, no character).
    /// Null means the frame is observable and combat can be watched.
    /// </summary>
    public static CalmInterruption? Classify(CalmInterruption? seen, CalmInterruption? reported)
        => seen is CalmInterruption.Knockout or CalmInterruption.Duty ? seen : reported ?? seen;

    /// <summary>
    /// The hunter could see this frame (no scene, loading screen, duty or knock-out in the way). Starts the clock if
    /// needed, and a fight still going on makes the eventual timeout a combat timeout again after a busy spell.
    /// </summary>
    public void Observe(bool inCombat, DateTime now)
    {
        Begin(now);
        if (inCombat) Interrupted(now);
    }

    public void Reset()
    {
        Active = false;
        deadline = since = null;
    }

    public void Interrupted(DateTime now, CalmInterruption why = CalmInterruption.Combat)
    {
        if (!Active) return;
        since = null;
        interruption = why;
        if (Suspended) deadline = null;
        else deadline ??= now + limit;
    }

    internal string UnconfirmedReason => interruption switch
    {
        CalmInterruption.Knockout => L("The character was knocked out before the hunt could confirm five quiet seconds after the last drop."),
        CalmInterruption.Duty => L("A duty interrupted the hunt before it could confirm five quiet seconds after the last drop."),
        CalmInterruption.Unobserved => L("Could not confirm five quiet seconds after the last drop while the game was busy."),
        _ => L("Could not confirm five quiet seconds after the last drop."),
    };

    public string TimeoutReason => interruption == CalmInterruption.Combat
        ? L("Still in combat a minute after the last drop came in. Deal with the fight, then start the order again.")
        : UnconfirmedReason;

    internal bool ObserveAttacker(uint currentJob, uint combatJob, bool hasKit, DateTime now)
    {
        Interrupted(now);
        return hasKit && currentJob == combatJob;
    }

    public bool Expired(DateTime now) => now >= deadline;

    internal void ResumeAfterStun(TimeSpan duration)
    {
        if (!Active || duration <= TimeSpan.Zero) return;
        deadline += duration;
        since = null; // Require five observed quiet seconds before the next entry.
    }

    public CalmState Check(bool inCombat, DateTime now, bool pauseRequested = false)
    {
        Begin(now);
        if (inCombat) Interrupted(now);
        if (Expired(now)) return CalmState.TimedOut;
        if (inCombat) return CalmState.Waiting;
        since ??= now;
        if (now - since < calm) return CalmState.Waiting;
        deadline = null;
        if (!pauseRequested) return CalmState.Quiet;
        Reset();
        return CalmState.Paused;
    }
}

/// <summary>A monster of the kind being farmed, as the hunter sees it while searching.</summary>
/// <param name="Attackable">A living, targetable combatant eligible for the offensive action.</param>
/// <param name="FromSpot">How far it is from the spawn area's centre (on the ground).</param>
/// <param name="FromMe">How far it is from the character.</param>
/// <param name="InFate">The monster belongs to a FATE: never farmed (owner, 2026-12-21).</param>
/// <param name="TooHigh">Its level is higher than the hunt takes (<see cref="MobPick.LevelAllows"/>).</param>
public readonly record struct MobSeen(bool Attackable, bool InCombat, bool GivenUp, float FromSpot, float FromMe, bool InFate = false, bool TooHigh = false);

/// <summary>Which monsters of the farmed kind the hunter goes for, and why it went for none.</summary>
public static class MobPick
{
    /// <summary>How far past the spawn area's edge a monster still counts.</summary>
    public const float AreaMargin = 60;
    /// <summary>A monster this close to the character counts wherever the saved spawn area is.</summary>
    public const float NearMe = 50;

    public static List<(T Npc, MobSeen Seen)> OfKind<T>(IEnumerable<T> loaded, uint kind,
        Func<T, uint> name, Func<T, MobSeen> observe)
        => loaded.Where(n => name(n) == kind).Select(n => (n, observe(n))).ToList();

    /// <summary>
    /// The level the monster itself has, against the character's: the same two levels above that a spawn area may have. An area's
    /// level is the lowest seen there, so higher ones can stand in it or in the next area.
    /// </summary>
    public static bool LevelAllows(int monster, int character) => monster <= character + 2;

    public static bool Takes(MobSeen m) => m.Attackable && !m.InCombat && !m.GivenUp && !m.InFate && !m.TooHigh;

    /// <summary>Local targets first; a valid monster in view is still worth taking if the saved spawn area was wrong.</summary>
    public static IEnumerable<T> Ranked<T>(IEnumerable<(T Npc, MobSeen Seen)> seen, float radius)
        => seen.Where(m => Takes(m.Seen))
            .OrderBy(m => m.Seen.FromSpot > radius + AreaMargin && m.Seen.FromMe > NearMe)
            .ThenBy(m => m.Seen.FromMe)
            .Select(m => m.Npc);

    /// <summary>The disposition of the matching monsters in view, for the debug log; empty when none are in view.</summary>
    public static string Why(IReadOnlyCollection<MobSeen> seen)
    {
        if (seen.Count == 0) return "";
        int fighting = 0, given = 0, not = 0, taken = 0, fate = 0, high = 0;
        foreach (var m in seen)
        {
            if (Takes(m)) taken++;
            else if (m.InFate) fate++;
            else if (m.TooHigh) high++;
            else if (!m.Attackable) not++;
            else if (m.InCombat) fighting++;
            else if (m.GivenUp) given++;
        }
        var parts = new List<string>();
        if (taken > 0) parts.Add($"{taken} to fight");
        if (fighting > 0) parts.Add($"{fighting} in a fight");
        if (given > 0) parts.Add($"{given} given up");
        if (not > 0) parts.Add($"{not} not attackable");
        if (high > 0) parts.Add($"{high} too high a level");
        if (fate > 0) parts.Add($"{fate} in a FATE");
        return $"{seen.Count} seen: {string.Join(", ", parts)}";
    }
}
