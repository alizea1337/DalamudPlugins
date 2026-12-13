using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Quests;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public class TribeMountTargetTests
{
    [Theory]
    [InlineData(true, 24u, false, true)]
    [InlineData(true, 24u, true, false)]
    [InlineData(true, 99u, false, false)]
    [InlineData(false, 24u, false, false)]
    public void OnlyTheMountedGroundQuestMountForcesGroundTravel(bool mounted, uint mount, bool canFly, bool forceGround)
    {
        var script = new QuestScript { Mount = new(24, 0, 0, 0, false, canFly) };
        var snapshot = new StepSnapshot { Mounted = mounted, Mount = mount };
        Assert.Equal(forceGround, StepRules.RidingGroundQuestMount(script, snapshot));
    }

    [Theory]
    [InlineData(66797u, 1, 1, 2)]
    [InlineData(66797u, 2, 1, 3)]
    [InlineData(66797u, 3, 0, 2)] // Recorded journal 100001300080 after credit at the first Destination.
    [InlineData(66797u, 4, 0, 4)]
    [InlineData(66797u, 5, 3, 4)]
    [InlineData(66807u, 1, 3, 4)]
    [InlineData(66807u, 2, 1, 2)]
    [InlineData(66807u, 3, 0, 2)]
    [InlineData(66807u, 4, 1, 3)]
    [InlineData(66807u, 5, 0, 4)]
    public void GoobbueVisitsOnlyTheTwoAssignedSitesAndLeavesEachAfterCredit(uint quest, byte assignment, int first, int second)
    {
        uint[] rows = quest == 66797 ? [4544034, 4544035, 4544036, 4544037, 4544038] : [4546744, 4546746, 4546748, 4546750, 4546752];
        uint baseId = quest == 66797 ? 2003237u : 2003249u;
        var spots = rows.Select((row, i) => new ScriptSpot(row, 152, new(40 + i * 10, 0, 0), baseId + (uint)i, false)).ToList();
        var args = spots.Select((spot, i) => ($"EOBJECT{i}", spot.Object)).ToDictionary();
        var listeners = spots.Select(p => new ListenerRow(p.Object, 0, 0, 18, 2)).ToList();
        var script = new QuestScript { Quest = quest, Mount = new(24, 1765, 0, 6, true, false)
        {
            Targets = MountFact.ReadTargets(quest, listeners, name => args.GetValueOrDefault(name), level => spots.Find(p => p.Level == level)),
        } };
        var wrong = spots.First(s => s != spots[first] && s != spots[second]);
        var decoy = new StepObject(9, wrong.Object, StepObjectKind.Object, "another site", Vector3.Zero, 71223, true, true);
        StepSnapshot View(byte flags, params StepObject[] objects) => new()
        {
            Quest = quest, Sequence = 2, Accepted = true, Territory = 152, Mounted = true, Mount = 24,
            Variables = [0x10, 0, 1, (byte)(assignment << 4), 0, flags], Objects = objects,
        };
        var memory = new StepMemory();
        var go = StepRules.Decide(script, View(0, decoy), memory, DateTime.UtcNow);
        Assert.Equal(StepKind.Go, go.Kind);
        Assert.True(go.NoFly);
        Assert.Equal(rows[first], go.Level);
        memory.Looked.Add(go.Level);
        var other = StepRules.Decide(script, View(0, decoy), memory, DateTime.UtcNow);
        Assert.Equal(rows[second], other.Level);
        var oneDone = (byte)(0x80 >> first);
        var credited = decoy with { Id = 10, BaseId = spots[first].Object };
        var next = decoy with { Id = 11, BaseId = spots[second].Object };
        var step = StepRules.Decide(script, View(oneDone, decoy, credited, next), new(), DateTime.UtcNow);
        Assert.Equal(next, step.Target);
        Assert.Equal(rows[second], StepRules.Decide(script, View(oneDone, decoy, credited), new(), DateTime.UtcNow).Level);
        var bothDone = (byte)(oneDone | (0x80 >> second));
        Assert.Equal(StepKind.Wait, StepRules.Decide(script, View(bothDone, decoy, credited, next), new(), DateTime.UtcNow).Kind);
    }

    [Theory]
    [InlineData(66797u, 2003237u)] // Giddy for Goobbues
    [InlineData(66807u, 2003249u)] // Something to Sneeze At
    public void BigSneezeUsesTheNextActiveUncreditedObjectAndRechecksItAfterFacing(uint quest, uint first)
    {
        var args = Enumerable.Range(0, 5).ToDictionary(i => $"EOBJECT{i}", i => first + (uint)i);
        var listeners = args.Values.Reverse().Select(id => new ListenerRow(id, 0, 0, 18, 2))
            .Append(new(1008334, 0, 0, 1, 2)).ToList();
        var script = new QuestScript { Quest = quest, Mount = new(24, 1765, 0, 6, true, false)
        {
            Targets = MountFact.ReadTargets(quest, listeners, name => args.TryGetValue(name, out var id) ? id : null, _ => null),
        } };
        var spent = new StepObject(1, first, StepObjectKind.Object, "credited", Vector3.Zero, 0, true, true);
        var inactive = spent with { Id = 2, BaseId = first + 1, Active = false, Icon = 71223 };
        var bomb = spent with { Id = 3, BaseId = first + 2, Position = new(4, 0, 0) };
        var bystander = spent with { Id = 4, BaseId = 1008334, Kind = StepObjectKind.Npc, Icon = 71223 };
        StepSnapshot View(byte sequence, byte bits, StepObject? visible, bool remembered = false) => new()
        {
            Quest = quest, Sequence = sequence, Territory = 152, Accepted = true, Mounted = true, Mount = 24,
            Variables = [0, 0, 0, 0, 0, bits], Remembered = remembered,
            Objects = visible == null ? [spent, inactive, bystander] : [spent, inactive, bystander, visible],
        };
        var memory = new StepMemory();
        var before = View(2, 0x80, bomb);
        var plan = StepRules.Decide(script, before, memory, DateTime.UtcNow);
        Assert.Equal(StepKind.MountAction, plan.Kind);
        Assert.Equal(bomb, plan.Target);
        Assert.True(StepRules.MountTargetStillValid(script, before, memory, plan, 2));
        Assert.Equal(4f, plan.Within);
        Assert.False(StepPlan.WithinTravelRange(Vector3.Zero, new(4.2f, 0, 0), plan.Within, plan.Kind, exactTarget: true));
        Assert.True(StepPlan.WithinTravelRange(Vector3.Zero, new(4, 3, 0), plan.Within, plan.Kind, exactTarget: true));
        Assert.True(StepRules.MountTargetStillValid(script, View(2, 0x80, bomb with { Position = new(4, 3, 0) }), memory, plan, 2));
        Assert.False(StepRules.MountTargetStillValid(script, View(2, 0x80, bomb with { Position = new(4.2f, 0, 0) }), memory, plan, 2));
        Assert.False(StepRules.MountTargetStillValid(script, View(2, 0xA0, bomb), memory, plan, 2));
        Assert.False(StepRules.MountTargetStillValid(script, View(2, 0x80, null), memory, plan, 2));
        Assert.False(StepRules.MountTargetStillValid(script, View(2, 0x80, bomb with { Targetable = false }), memory, plan, 2));
        Assert.False(StepRules.MountTargetStillValid(script, View(2, 0x80, bomb with { Position = new(50, 0, 0) }), memory, plan, 2));
        Assert.False(StepRules.MountTargetStillValid(script, View(2, 0x80, bomb, remembered: true), memory, plan, 2));
        var report = View(255, 0, bomb);
        Assert.False(StepRules.MountTargetStillValid(script, report, memory, plan, 2));
        Assert.Equal(StepKind.Dismount, StepRules.Decide(script, report, memory, DateTime.UtcNow).Kind);
        Assert.NotEqual(StepKind.MountAction, StepRules.Decide(script, View(2, 0xA0, bomb), memory, DateTime.UtcNow).Kind);
    }

    [Fact]
    public void TheRiderWaitsForAFreshTargetWhenAnUnrelatedFightInterruptsBigSneeze()
    {
        var bomb = new StepObject(3, 2003249, StepObjectKind.Object, "bomb", Vector3.Zero, 0, true, true);
        var quest = new QuestScript { Quest = 66807, Mount = new(24, 1765, 0, 6, true, false)
        {
            Targets = [new(bomb.BaseId, 2, 0, null)],
        } };
        StepSnapshot View(bool inCombat) => new()
        {
            Quest = quest.Quest, Sequence = 2, Territory = 152, Accepted = true, Mounted = true, Mount = 24,
            InCombat = inCombat, Remembered = inCombat, Variables = [0, 0, 0, 0x30, 0, 0], Objects = [bomb],
        };
        var memory = new StepMemory();
        var now = DateTime.UtcNow;
        var plan = StepRules.Decide(quest, View(false), memory, now);
        Assert.Equal(StepKind.MountAction, plan.Kind);

        var underAttack = View(true);
        Assert.False(StepRules.MountTargetStillValid(quest, underAttack, memory, plan, 2));
        Assert.Equal(StepKind.Wait, StepRules.Decide(quest, underAttack, memory, now.AddSeconds(1)).Kind);
        var calm = View(false);
        var next = StepRules.Decide(quest, calm, memory, now.AddSeconds(2));
        Assert.Equal(bomb, next.Target);
        Assert.True(StepRules.MountTargetStillValid(quest, calm, memory, next, 2));
    }
}
