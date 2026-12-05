using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Modules.Tribes.Game;
using Provenance.Modules.Tribes.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.Run;

/// <summary>
/// The run's own work outside a quest's steps (a trip, the visit at the giver, between visits) has no quest's step to
/// fight from: this fights what attacks the character or the chocobo on a combat job, with the stepper's fighter and
/// the same filter (<see cref="Defence"/>), while the work waits; on a trip on the ground, on one's own mount, it rides
/// on for a while first. Something that can't be hit is left for a while and tried again, for
/// <see cref="BlockWatch.Limit"/> in all, and a wait in combat is bounded the same; then <see cref="Ask"/> says what to
/// tell the player. What it learnt is kept across a trip's restarts until the calm has lasted
/// (<see cref="StepRules.CalmFor"/>). Ticked on the framework thread.
/// </summary>
internal sealed class Defender
{
    /// <summary>One that attacks but can't be reached or hurt is left this long, then tried again (as the stepper does).</summary>
    private static readonly TimeSpan CantHitFor = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(0.25);

    private readonly QuestFighter fighter;
    private StepMemory memory = new();
    private readonly Dictionary<ulong, DateTime> cantHitUntil = new();
    private DateTime rodeOnSince;
    private DateTime nextLook;
    private bool holding;

    public Defender(CoreContext core) => fighter = new QuestFighter(core);

    public string Status { get; private set; } = "";
    /// <summary>Held back too long by something that can't be hit: what to tell the player (null otherwise).</summary>
    public string? Ask { get; private set; }
    /// <summary>A fight is under way.</summary>
    public bool Fighting => fighter.Active;
    /// <summary>Something attacked the character or the chocobo at the last look.</summary>
    public bool Attacked { get; private set; }

    /// <summary>Forgets everything (a new trip, a resume, the run's end); a fight under way ends.</summary>
    public void Reset()
    {
        fighter.Reset();
        memory = new StepMemory();
        cantHitUntil.Clear();
        rodeOnSince = default;
        nextLook = default;
        holding = false;
        Attacked = false;
        Ask = null;
        Status = "";
    }

    /// <summary>True while the run's own work waits (a fight, or a wait in combat); false when it goes on.</summary>
    /// <param name="groundTrip">A trip on the ground in this zone is under way (it may ride on, or walk on for a class that doesn't fight).</param>
    public bool Tick(DateTime now, bool groundTrip)
    {
        if (fighter.Active) fighter.Tick();
        if (now < nextLook) return holding;
        nextLook = now + LookEvery;
        if (fighter.TakeNote() is { } said) Note(said);
        if (!fighter.Active) FightOver(now);
        foreach (var id in cantHitUntil.Where(kv => now >= kv.Value).Select(kv => kv.Key).ToList())
        {
            cantHitUntil.Remove(id);
            memory.CantHit.Remove(id);
        }
        if (QuestSteps.Loading || QuestSteps.Defence() is not { } s) return holding;
        Attacked = s.Hostiles.Any(e => e.Attacking);
        if (fighter.Active && s.Hostiles.FirstOrDefault(e => e.Id == fighter.Target) is { } mob && (mob.AttacksMe || fighter.HurtIt)) memory.Fought.Add(mob.Id);
        memory.Striking = fighter.Striking ? fighter.Target : 0;
        if (!s.InCombat) rodeOnSince = default;

        var plan = Defence.Decide(s, memory, rodeOnSince, now, groundTrip);
        if (memory.CantHit.Count == 0) cantHitUntil.Clear();
        switch (plan.Step)
        {
            case DefenceStep.RideOn:
                if (rodeOnSince == default)
                {
                    rodeOnSince = now;
                    Note("attacked on the way: riding on");
                }
                Stop();
                holding = false;
                return false;
            case DefenceStep.Fight:
                var enemy = plan.Enemy!;
                if (!fighter.Active || fighter.Target != enemy.Id)
                {
                    fighter.Engage(enemy);
                    Note($"fight {QuestSteps.EnemyLine(None, s, enemy, memory)}: {plan.What}");
                }
                Status = fighter.Active ? fighter.Status : L($"Fighting {enemy.Name}");
                holding = true;
                return true;
            case DefenceStep.Wait:
                Stop();
                Status = plan.What.Length > 0 ? char.ToUpperInvariant(plan.What[0]) + plan.What[1..] : L("In combat");
                holding = true;
                return true;
            case DefenceStep.Ask:
                Stop();
                Note("[!] " + plan.What);
                Ask = plan.What;
                holding = true;
                return true;
            default:
                Stop();
                if (holding) Note("nothing attacks any more: the trip goes on");
                holding = false;
                Status = "";
                return false;
        }
    }

    private static readonly QuestScript None = new();

    private void Stop()
    {
        if (fighter.Active) fighter.Stop();
    }

    /// <summary>How the last fight ended: one that can't be hit is left for a while, one given up on for good.</summary>
    private void FightOver(DateTime now)
    {
        var id = fighter.Target;
        switch (fighter.Outcome)
        {
            case QuestFighter.End.None:
                return;
            case QuestFighter.End.CantHit:
                memory.CantHit.Add(id);
                cantHitUntil[id] = now + CantHitFor;
                Note($"[!] {fighter.Name} attacks but couldn't be fought ({fighter.Why}); tried again in {CantHitFor.TotalSeconds:0} seconds");
                break;
            case QuestFighter.End.GaveUp:
            case QuestFighter.End.NotOurs:
                memory.GivenUp.Add(id);
                Note($"left {fighter.Name} alone: {fighter.Why}");
                break;
            default:
                Note($"{fighter.Name}: {fighter.Outcome}");
                break;
        }
        fighter.Stop();
    }

    private static void Note(string text) => DebugLog.Write("tribes", "defence: " + text);
}
