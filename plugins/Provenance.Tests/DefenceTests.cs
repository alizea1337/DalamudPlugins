using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Quests;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// What attacks the character while nothing fights it is answered: between quests (the run's own trips to a giver) by
/// <see cref="Defence"/>, and inside a quest the wait for something that can't be hit is bounded in total.
/// </summary>
public class DefenceTests
{
    private static readonly DateTime T0 = new(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc);
    private const uint Zone = 146, Pld = 19, Crp = 8;

    private static StepEnemy Mob(ulong id, uint baseId, float x, EnemyTarget target = EnemyTarget.You)
        => new(id, baseId, 1, $"mob {baseId}", new Vector3(x, 0, 0)) { Hostile = true, Target = target, InCombat = target != EnemyTarget.None };

    private static StepSnapshot Snap(IEnumerable<StepEnemy>? mobs = null, uint job = Pld, bool combat = true, bool mounted = false, bool flying = false, byte seq = 1,
        IEnumerable<StepMarker>? markers = null)
        => new()
        {
            Quest = 65536 + 1242, Accepted = true, Sequence = seq, AcceptJob = job, Job = job, Fighter = !StepRules.HandOrLand(job), Territory = Zone,
            Hostiles = mobs?.ToList() ?? new List<StepEnemy>(), InCombat = combat, ScriptRead = !combat, Mounted = mounted, Mount = mounted ? 1u : 0,
            Flying = flying, Markers = markers?.ToList() ?? new List<StepMarker>(),
        };

    // ------------------------------------------------------------------ between quests

    [Fact]
    public void OnACombatJobWhatAttacksOnTheWayToAGiverIsFoughtThenTheTripGoesOn()
    {
        var m = new StepMemory();
        var boar = Mob(1, 9999, 5);
        var fight = Defence.Decide(Snap(new[] { boar }), m, default, T0, true);
        Assert.Equal(DefenceStep.Fight, fight.Step);
        Assert.Equal(1ul, fight.Enemy!.Id);
        // Nothing attacks and the fight is over: on with the trip.
        Assert.Equal(DefenceStep.CarryOn, Defence.Decide(Snap(combat: false), m, default, T0, true).Step);
        // The tail of a fight (still in combat, nothing on the character): a short wait, no trip.
        Assert.Equal(DefenceStep.Wait, Defence.Decide(Snap(new[] { boar with { Target = EnemyTarget.None, InCombat = false } }), m, default, T0, true).Step);
    }

    [Fact]
    public void OnOnesOwnMountTheTripRidesOnForAWhileThenFights()
    {
        var m = new StepMemory();
        var mounted = Snap(new[] { Mob(1, 9999, 5) }, mounted: true);
        Assert.Equal(DefenceStep.RideOn, Defence.Decide(mounted, m, default, T0, true).Step);
        Assert.Equal(DefenceStep.RideOn, Defence.Decide(mounted, m, T0, T0 + StepRules.RideOnFor - TimeSpan.FromSeconds(1), true).Step);
        Assert.Equal(DefenceStep.Fight, Defence.Decide(mounted, m, T0, T0 + StepRules.RideOnFor + TimeSpan.FromSeconds(1), true).Step);
        // A trip that must teleport (or the visit's own work at the giver) doesn't ride on: the game teleports nobody in combat.
        Assert.Equal(DefenceStep.Fight, Defence.Decide(mounted, new StepMemory(), default, T0, false).Step);
    }

    [Fact]
    public void AClassThatDoesntFightWaitsForTheFightToEndWhereItMustTeleportOrStayThenAsks()
    {
        var m = new StepMemory();
        var s = Snap(new[] { Mob(1, 9999, 5) }, job: Crp);
        Assert.Equal(DefenceStep.Wait, Defence.Decide(s, m, default, T0, false).Step);
        Assert.Equal(DefenceStep.Wait, Defence.Decide(s, m, default, T0 + BlockWatch.Limit - TimeSpan.FromSeconds(1), false).Step);
        Assert.Equal(DefenceStep.Ask, Defence.Decide(s, m, default, T0 + BlockWatch.Limit + TimeSpan.FromSeconds(1), false).Step);
        // Out of combat: on (the giver isn't dropped).
        Assert.Equal(DefenceStep.CarryOn, Defence.Decide(Snap(job: Crp, combat: false), new StepMemory(), default, T0, false).Step);
    }

    [Fact]
    public void AShortWaitLateInALongFightDoesntAskAtOnce()
    {
        // The tail of one fight, then more fights, then something that can't be hit: its hold gets its full time.
        var m = new StepMemory();
        var boar = Mob(1, 9999, 5);
        Assert.Equal(DefenceStep.Wait, Defence.Decide(Snap(), m, default, T0, true).Step);
        Assert.Equal(DefenceStep.Fight, Defence.Decide(Snap(new[] { boar }), m, default, T0 + TimeSpan.FromSeconds(10), true).Step);
        m.CantHit.Add(1);
        Assert.Equal(DefenceStep.Wait, Defence.Decide(Snap(new[] { boar }), m, default, T0 + TimeSpan.FromSeconds(70), true).Step);
        Assert.Equal(DefenceStep.Wait, Defence.Decide(Snap(new[] { boar }), m, default, T0 + TimeSpan.FromSeconds(80), true).Step);
        Assert.Equal(DefenceStep.Wait, Defence.Decide(Snap(), m, default, T0 + TimeSpan.FromSeconds(90), true).Step);
    }

    [Fact]
    public void AMomentOutOfCombatDoesntStartTheHoldOver()
    {
        var m = new StepMemory();
        var ledge = Mob(1, 9999, 5);
        m.CantHit.Add(1);
        Assert.Equal(DefenceStep.Wait, Defence.Decide(Snap(new[] { ledge }), m, default, T0, true).Step);
        // Two seconds out of combat (the trip starts again meanwhile): the hold and what couldn't be hit are kept.
        Defence.Decide(Snap(combat: false), m, default, T0 + TimeSpan.FromSeconds(60), true);
        Defence.Decide(Snap(combat: false), m, default, T0 + TimeSpan.FromSeconds(62), true);
        Assert.Contains(1ul, m.CantHit);
        m.Fought.Add(2);
        Assert.Equal(DefenceStep.Ask, Defence.Decide(Snap(new[] { ledge }), m, default, T0 + BlockWatch.Limit + TimeSpan.FromSeconds(1), true).Step);
        // Out of combat for a few seconds: over, and the next one gets its full time.
        Defence.Decide(Snap(combat: false), m, default, T0 + TimeSpan.FromSeconds(100), true);
        Defence.Decide(Snap(combat: false), m, default, T0 + TimeSpan.FromSeconds(100) + StepRules.CalmFor, true);
        Assert.Empty(m.CantHit);
        // The mobs fought before are forgotten too: one of them later in combat without a target isn't the run's fight.
        Assert.Empty(m.Fought);
        Assert.Equal(DefenceStep.Fight, Defence.Decide(Snap(new[] { ledge }), m, default, T0 + TimeSpan.FromSeconds(110), true).Step);
    }

    [Fact]
    public void AClassThatDoesntFightCarriesOnAndNothingIsDoneFromTheAir()
    {
        var m = new StepMemory();
        Assert.Equal(DefenceStep.CarryOn, Defence.Decide(Snap(new[] { Mob(1, 9999, 5) }, job: Crp), m, default, T0, true).Step);
        Assert.Equal(DefenceStep.CarryOn, Defence.Decide(Snap(new[] { Mob(1, 9999, 5) }, mounted: true, flying: true), m, default, T0, true).Step);
    }

    [Fact]
    public void WhatCantBeHitIsWaitedForAtMostTheBusyWatchsTimeThenThePlayerIsAsked()
    {
        var m = new StepMemory();
        var ledge = Mob(1, 9999, 5);
        m.CantHit.Add(1);
        var s = Snap(new[] { ledge });
        Assert.Equal(DefenceStep.Wait, Defence.Decide(s, m, default, T0, true).Step);
        // Tried again in between (the run takes it out of CantHit): fought; the clock isn't started over by that.
        m.CantHit.Remove(1);
        Assert.Equal(DefenceStep.Fight, Defence.Decide(s, m, default, T0 + TimeSpan.FromSeconds(40), true).Step);
        m.CantHit.Add(1);
        Assert.Equal(DefenceStep.Wait, Defence.Decide(s, m, default, T0 + TimeSpan.FromSeconds(50), true).Step);
        Assert.Equal(DefenceStep.Ask, Defence.Decide(s, m, default, T0 + BlockWatch.Limit + TimeSpan.FromSeconds(1), true).Step);
        // Over (out of combat, nothing attacks, for a few seconds): the clock starts over.
        Assert.Equal(DefenceStep.CarryOn, Defence.Decide(Snap(combat: false), m, default, T0 + TimeSpan.FromSeconds(100), true).Step);
        Defence.Decide(Snap(combat: false), m, default, T0 + TimeSpan.FromSeconds(100) + StepRules.CalmFor, true);
        m.CantHit.Add(1);
        Assert.Equal(DefenceStep.Wait, Defence.Decide(s, m, default, T0 + TimeSpan.FromSeconds(110), true).Step);
    }

    // ------------------------------------------------------------------ inside a quest

    private static QuestScript Elite() => new()
    {
        Quest = 65536 + 1242, Name = "Elite Beating", Giver = 1005552, TargetEnd = 1005552,
        Enemies = EnemyRules.Read(new[] { ("ENEMY0", 739u) }, new[] { new ListenerRow(739, 1, 1837, 5, 1) }, _ => null),
        Todos = new[] { new ScriptTodo(0, 1, 0, new[] { new ScriptSpot(4505574, Zone, new Vector3(128.9f, -0.3f, -9.6f), 0, true) }, "Slay Zahar'ak lancers.") },
    };

    [Fact]
    public void TheWaitForSomethingThatCantBeHitIsBoundedInTotalNotPerTry()
    {
        // Each try at it is a fight of its own (the stepper's busy watch starts over then): the hold as a whole is bounded.
        var q = Elite();
        var m = new StepMemory();
        var s = Snap(new[] { Mob(1, 9999, 5) });
        m.CantHit.Add(1);
        Assert.Equal(StepRules.HeldByAttacker, StepRules.Decide(q, s, m, T0).What);
        m.CantHit.Remove(1);
        Assert.Equal(StepKind.Fight, StepRules.Decide(q, s, m, T0 + TimeSpan.FromSeconds(40)).Kind);
        m.CantHit.Add(1);
        Assert.Equal(StepKind.Wait, StepRules.Decide(q, s, m, T0 + TimeSpan.FromSeconds(50)).Kind);
        var ask = StepRules.Decide(q, s, m, T0 + BlockWatch.Limit + TimeSpan.FromSeconds(1));
        Assert.Equal(StepKind.AskUser, ask.Kind);
        Assert.Contains("can't reach or hurt", ask.What);
        // Out of combat with nothing attacking for a few seconds: the next one gets the full time again.
        StepRules.Decide(q, Snap(combat: false), m, T0 + TimeSpan.FromSeconds(100));
        StepRules.Decide(q, Snap(combat: false), m, T0 + TimeSpan.FromSeconds(100) + StepRules.CalmFor);
        Assert.Equal(StepKind.Wait, StepRules.Decide(q, s, m, T0 + TimeSpan.FromSeconds(110)).Kind);
    }
}
