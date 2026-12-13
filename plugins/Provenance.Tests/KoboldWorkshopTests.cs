using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Quests;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public class KoboldWorkshopTests
{
    private static readonly ScriptSpot Gate = new(4618992, 180, new(97.4f, 56.8f, -502), 1005960, false);
    private static readonly Vector3 Landing = new(151.1f, 26.4f, -551.6f);
    private static readonly ScriptSpot Golems = new(4621133, 180, new(223.5f, 20.9f, -612.3f), 0, true);
    private static readonly ScriptSpot Stone = new(4621094, 180, new(223.5f, 21.5f, -612.3f), 2003647, false);
    private const uint Bomb = 2001222;
    private const string Enter = "Enter the 13th Order workshop?";
    private static readonly ScriptSpot[] Ranges = [
        new(4621121, 180, new(231.8f, 26.1f, -625.1f), 5000000, false),
        new(4621122, 180, new(241.9f, 26.4f, -609.9f), 5000000, false),
        new(4621123, 180, new(230.4f, 21.4f, -600.7f), 5000000, false),
        new(4621124, 180, new(216.6f, 21.4f, -603.8f), 5000000, false),
        new(4621125, 180, new(205.8f, 26.3f, -610), 5000000, false),
        new(4621126, 180, new(214.2f, 22.4f, -620.5f), 5000000, false),
    ];
    private static readonly StepObject GaZi = new(11, Gate.Object, StepObjectKind.Npc, "Ga Zi", Gate.Position, 71223, true, true);
    private static readonly StepObject Swaystone = new(12, Stone.Object, StepObjectKind.Object, "Swaystone", Stone.Position, 71223, true, true);
    private static readonly StepEnemy Golem = new(23, 2849, 0, "Cobalt Golem", Ranges[3].Position) { Icon = 71223 };

    [Theory]
    [InlineData(1341, 2, 0x80, 2003885u, 2003886u, 4634820u, 2001274u, "00018")]
    [InlineData(1341, 3, 0, 2003882u, 2003888u, 4634822u, 2001275u, "00030")]
    [InlineData(1341, 4, 0x80, 2003889u, 2003890u, 4634824u, 0u, "00060")]
    [InlineData(1342, 1, 0x80, 2003729u, 2003730u, 4627327u, 0u, "00021")]
    public void WorkshopDailiesEnterWithGaZiThenActOnTheUnspentObject(int row, byte seq, byte flags,
        uint decoy, uint wanted, uint level, uint item, string scene)
    {
        var landing = new ScriptSpot(4622687, 180, Landing, 0, true);
        var place = new ScriptSpot(level, 180, Landing + Vector3.UnitX * 5, wanted, false);
        var wrongPlace = place with { Object = GaZi.BaseId, Level = level + 100 };
        var objects = row == 1341 ? new uint[] { 2003885, 2003886, 2003887, 2003882, 2003888, 2003889, 2003890, 2003891, 2003892, 2003893 }
            : [2003729, 2003730, 2003731, 2003732, 2003733];
        var args = objects.Select((id, i) => (Key: $"EOBJECT{i}", Id: id)).ToDictionary(x => x.Key, x => x.Id);
        args[row == 1341 ? "ACTOR2" : "ACTOR1"] = GaZi.BaseId;
        args["POPRANGE0"] = landing.Level;
        args["ITEM0"] = 2001274; args["ITEM1"] = 2001275;
        ScriptTodo[] todos = [new(0, seq, 1, [Gate], "workshop objective")];
        var quest = 65536u + (uint)row;
        var workshop = KoboldWorkshop.ReadDaily(quest, todos, k => args.GetValueOrDefault(k),
            l => l == landing.Level ? landing : l == level ? place : wrongPlace, k => k);
        var q = new QuestScript { Quest = quest, Todos = todos, Workshop = workshop,
            KeyItems = item == 0 ? [] : [new(item, "quest item", 1, false, false, 3, 0, [])] };
        var target = new StepObject(113, wanted, StepObjectKind.Object, "target", place.Position, 0, true, true);
        var nearby = new[] { GaZi, target with { Id = 114, BaseId = decoy, Position = Landing }, target };
        StepSnapshot View(Vector3 me, StepObject[] visible, byte? credited = null) => new() { Quest = quest, Sequence = seq, Accepted = true,
            Territory = 180, Player = me, Objects = visible, Variables = [0, 0, 0, 0, 0, credited ?? flags], Items = new Dictionary<uint, int> { [item] = 1 } };
        var outside = StepRules.Decide(q, View(Landing with { Y = Gate.Position.Y }, nearby), new(), DateTime.UtcNow);
        Assert.Equal(GaZi, outside.Target);
        var prompt = $"SCENE{scene}_EVENTAREA_WARP_YESNO_TITLE";
        Assert.True(StepRules.OwnQuestion(q, seq, outside, prompt));
        Assert.False(StepRules.OwnQuestion(q, seq, outside, prompt + "!"));
        Assert.False(StepRules.OwnQuestion(q, 255, outside, prompt));
        var inside = StepRules.Decide(q, View(Landing, nearby), new(), DateTime.UtcNow);
        Assert.Equal(item == 0 ? StepKind.Talk : StepKind.UseItem, inside.Kind);
        Assert.Equal(target, inside.Target);
        Assert.Equal(item, inside.Id);
        var unseen = StepRules.Decide(q, View(Landing, [GaZi]), new(), DateTime.UtcNow);
        Assert.Equal(StepKind.Go, unseen.Kind);
        Assert.Equal(level, unseen.Level);
        Assert.True(unseen.OnFoot);
        var credited = View(Landing, nearby, 0xff);
        var now = DateTime.UtcNow;
        var memory = new StepMemory();
        memory.Observe(credited.Signature(), now);
        Assert.Equal(StepKind.Wait, StepRules.Decide(q, credited, memory, now).Kind);
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, credited, memory, now.AddMinutes(1)).Kind);
    }

    private static QuestScript Salvages(string entryQuestion = Enter, ScriptSpot?[]? ranges = null) => new()
    {
        Quest = 66876, Giver = 1005929, TargetEnd = 1005929,
        Todos = [
            new(0, 1, 1, [Gate], "Speak with Ga Zi."),
            new(1, 2, 4, [Golems, Gate], "Dispatch cobalt golems near the swaystone in the 13th Order workshop."),
            new(2, 3, 1, [Stone, Gate], "Use the waymaker bomb on the swaystone."),
        ],
        KeyItems = [new(Bomb, "Waymaker Bomb", 1, false, false, 3, 0, ["waymaker bomb"])],
        ItemSequences = new HashSet<byte> { 3 }, ItemObjects = [(3, Stone.Object)],
        Workshop = new(Gate, new(4622687, 180, Landing, 0, true), Stone, Bomb, ranges ?? Ranges, entryQuestion),
        Enemies = [new(2849, 0, 2, false, EnemyTask.Defeat, new(4621111, 180, new(216.7f, 21.4f, -603.3f), 2849, false))],
    };

    private static StepSnapshot Snapshot(byte sequence, Vector3 player, StepObject[] objects,
        StepEnemy[]? enemies = null, uint territory = 180, int bombs = 1, byte[]? variables = null) => new()
    {
        Quest = 66876, Accepted = true, Sequence = sequence, Territory = territory, Player = player, Fighter = true,
        Objects = objects, Hostiles = enemies ?? [], Items = new Dictionary<uint, int> { [Bomb] = bombs }, Variables = variables ?? new byte[6],
        Markers = [new(180, Gate.Position, 0, 71223, 0, Gate.Object & 0xFFFF)],
    };

    [Fact]
    public void ResumingAtTheWorkshopLandingKeepsTheQuestInside()
    {
        var q = Salvages();
        var plan = StepRules.Decide(q, Snapshot(2, Landing, [GaZi]), new(), DateTime.UtcNow);
        Assert.Equal(StepKind.Go, plan.Kind);
        Assert.Equal(Ranges[4].Level, plan.Level);
        Assert.True(plan.OnFoot);
        Assert.InRange(plan.Within, 0.1f, 3f);
    }

    [Fact]
    public void WhenTheStoneIsNotLoadedTheBombStepGoesToItsLocation()
    {
        var plan = StepRules.Decide(Salvages(), Snapshot(3, Landing, [GaZi]), new(), DateTime.UtcNow);
        Assert.Equal(StepKind.Go, plan.Kind);
        Assert.Equal(Stone.Position, plan.Spot);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void OutsideEntersThroughGaZiEvenWithWorkshopTargetsLoaded(byte sequence)
    {
        var q = Salvages();
        foreach (var outside in new[] { Gate.Position, Landing with { Y = Gate.Position.Y } })
        {
            var plan = StepRules.Decide(q, Snapshot(sequence, outside, [GaZi, Swaystone], [Golem]), new(), DateTime.UtcNow);
            Assert.Equal(StepKind.Talk, plan.Kind);
            Assert.Equal(GaZi, plan.Target);
        }
        var fromAnotherZone = StepRules.Decide(q, Snapshot(sequence, Landing, [], territory: 129), new(), DateTime.UtcNow);
        Assert.Equal(Gate.Position, fromAnotherZone.Spot);
        Assert.Equal(Gate.Territory, fromAnotherZone.Territory);
    }

    [Fact]
    public void OnlyGaZisExactLocalisedEntryQuestionIsAnsweredOnTheWorkshopSteps()
    {
        const string localised = "Werkstatt betreten?";
        var q = Salvages(localised);
        var talk = StepRules.Decide(q, Snapshot(1, Gate.Position, [GaZi]), new(), DateTime.UtcNow);
        Assert.Equal(GaZi, talk.Target);
        Assert.True(StepRules.OwnQuestion(q, 2, talk, localised));
        Assert.True(StepRules.OwnQuestion(q, 3, talk, localised));
        Assert.False(StepRules.OwnQuestion(q, 1, talk, localised));
        Assert.False(StepRules.OwnQuestion(q, 255, talk, localised));
        Assert.False(StepRules.OwnQuestion(q, 2, talk, Enter));
        Assert.False(StepRules.OwnQuestion(q, 2, talk, "Leave the 13th Order workshop?"));
        Assert.False(StepRules.OwnQuestion(q, 2, talk, localised + " Extra"));
        Assert.False(StepRules.OwnQuestion(q, 2, talk, localised.ToUpperInvariant()));
        Assert.False(StepRules.OwnQuestion(q, 2, talk with { Target = GaZi with { BaseId = 1005929 } }, localised));
        Assert.False(StepRules.OwnQuestion(q, 2, talk with { Kind = StepKind.Go }, localised));
        Assert.False(StepRules.OwnQuestion(Salvages(""), 2, talk, ""));
        Assert.False(StepRules.OwnQuestion(new QuestScript { Quest = 66877, Todos = q.Todos }, 2, talk, localised));
    }

    [Fact]
    public void InsideFightsAQuestGolemAndStillDefendsOutside()
    {
        var q = Salvages();
        var inside = StepRules.Decide(q, Snapshot(2, new(204, 21, -568), [GaZi], [Golem]), new(), DateTime.UtcNow);
        Assert.Equal(StepKind.Fight, inside.Kind);
        Assert.Equal(Golem, inside.Enemy);
        var attacker = Golem with { BaseId = 327, InCombat = true, Target = EnemyTarget.You };
        var outside = StepRules.Decide(q, Snapshot(2, Gate.Position, [GaZi], [Golem, attacker]), new(), DateTime.UtcNow);
        Assert.Equal(attacker, outside.Enemy);
    }

    [Fact]
    public void EachGolemRangeIsVisitedOnceWhileNothingChanges()
    {
        var q = Salvages();
        var s = Snapshot(2, Landing, [GaZi]);
        var m = new StepMemory();
        for (int i = 0; i < Ranges.Length; i++)
        {
            var go = StepRules.Decide(q, s, m, DateTime.UtcNow);
            Assert.Equal(StepKind.Go, go.Kind);
            Assert.Contains(go.Level, Ranges.Select(r => r.Level));
            Assert.True(m.Looked.Add(go.Level));
        }
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, s, m, DateTime.UtcNow).Kind);
    }

    [Fact]
    public void AnUnreachableGolemRangeCanBeSkippedWithoutSkippingTheEntranceOrTheLastRange()
    {
        var q = Salvages();
        var s = Snapshot(2, Landing, [GaZi]);
        var m = new StepMemory();
        var first = StepRules.Decide(q, s, m, DateTime.UtcNow);
        Assert.False(q.Workshop!.TryAnotherRange(first, Snapshot(2, Gate.Position, []), m));
        Assert.False(q.Workshop.TryAnotherRange(first with { Level = Gate.Level }, s, m));
        Assert.False(q.Workshop.TryAnotherRange(first, Snapshot(3, Landing, []), m));
        Assert.True(q.Workshop.TryAnotherRange(first, s, m));
        var second = StepRules.Decide(q, s, m, DateTime.UtcNow);
        Assert.NotEqual(first.Level, second.Level);
        m.Looked.UnionWith(Ranges.Where(r => r.Level != second.Level).Select(r => r.Level));
        Assert.False(q.Workshop.TryAnotherRange(second, s, m));
    }

    [Fact]
    public void UsesTheBombOnlyOnTheSwaystoneInside()
    {
        var q = Salvages();
        var s = Snapshot(3, Landing, [GaZi, Swaystone]);
        var plan = StepRules.Decide(q, s, new(), DateTime.UtcNow);
        Assert.Equal(StepKind.UseItem, plan.Kind);
        Assert.Equal(Bomb, plan.Id);
        Assert.Equal(Swaystone, plan.Target);
        Assert.Equal(ItemUse.Target, plan.Use);
        var noBomb = Snapshot(3, Landing, [GaZi, Swaystone], bombs: 0);
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, noBomb, new(), DateTime.UtcNow).Kind);
    }

    [Fact]
    public void ResumingElsewhereInTheWorkshopStillGoesToTheObjective()
    {
        var q = Salvages();
        foreach (var indoor in new Vector3[] { new(142.6f, 24.5f, -536.1f), new(184.1f, 27.1f, -534.2f), new(217.5f, 27.1f, -534.6f) })
            Assert.Equal(Stone.Level, StepRules.Decide(q, Snapshot(3, indoor, [GaZi]), new(), DateTime.UtcNow).Level);
        Assert.False(q.Workshop!.Inside(180, new(178.4f, 24.4f, -648.2f)));
        Assert.False(q.Workshop.Inside(180, new(146, 26.2f, -628)));
        Assert.False(q.Workshop.Inside(180, new(142.6f, 65.8f, -536.1f)));
    }

    [Fact]
    public void TheJournalSkipsSpentRangesWithoutShiftingTheFlagsOfMissingLevelRows()
    {
        var q = Salvages(ranges: [Ranges[0], null, Ranges[2], Ranges[3], Ranges[4], Ranges[5]]);
        for (int i = 0; i < Ranges.Length; i++)
        {
            if (i == 1) continue;
            var flags = (byte)(0xfc ^ (0x80 >> i));
            var s = Snapshot(2, Landing, [GaZi], variables: [0x30, 0, 0, 0, 0, flags]);
            var go = StepRules.Decide(q, s, new(), DateTime.UtcNow);
            Assert.Equal(Ranges[i].Level, go.Level);
            Assert.False(q.Workshop!.TryAnotherRange(go, s, new()));
        }
        var shortJournal = Snapshot(2, Landing, [GaZi], variables: [0x30]);
        Assert.Equal(Ranges[4].Level, StepRules.Decide(q, shortJournal, new(), DateTime.UtcNow).Level);
    }

    [Fact]
    public void AJustTriggeredLastGolemGetsTimeToAppear()
    {
        var q = Salvages();
        var now = DateTime.UtcNow;
        var s = Snapshot(2, Landing, [GaZi], variables: [0x30, 0, 0, 0, 0, 0xfc]);
        var m = new StepMemory();
        m.Observe(s.Signature(), now);
        Assert.Equal(StepKind.Wait, StepRules.Decide(q, s, m, now).Kind);
        Assert.Equal(StepKind.AskUser, StepRules.Decide(q, s, m, now.AddMinutes(1)).Kind);
        var spawned = Snapshot(2, Landing, [GaZi], [Golem], variables: s.Variables);
        Assert.Equal(Golem, StepRules.Decide(q, spawned, m, now).Enemy);
    }

    [Fact]
    public void StandingBelowAGolemSiteDoesNotCountAsEnteringItsRange()
    {
        var site = Ranges[4];
        var q = Salvages();
        var go = StepRules.Decide(q, Snapshot(2, Landing, [GaZi]), new(), DateTime.UtcNow);
        Assert.True(q.Workshop!.IsGolemRange(go));
        Assert.True(KoboldWorkshop.AtGolemRange(go, site.Position + new Vector3(1, 0.3f, 1)));
        Assert.False(KoboldWorkshop.AtGolemRange(go, site.Position - new Vector3(0, 5, 0)));
        Assert.False(KoboldWorkshop.AtGolemRange(go, site.Position + new Vector3(4, 0, 0)));
    }

    [Fact]
    public void ArrivingThroughGaZiCompletesHisTalkEvenIfTheJournalIsUnchanged()
    {
        var q = Salvages();
        var m = new StepMemory();
        var outside = Snapshot(2, Gate.Position, [GaZi]);
        var talk = StepRules.Decide(q, outside, m, DateTime.UtcNow);
        for (int i = 0; i < StepRules.InteractTries; i++) m.Note(talk.Key, DateTime.UtcNow);
        m.Looked.Add(Gate.Level);
        m.Tried.Add(GaZi.Key);
        var inside = Snapshot(2, Landing, [GaZi]);
        Assert.False(q.Workshop!.CompleteEntry(talk, outside, m));
        Assert.True(q.Workshop.CompleteEntry(talk, inside, m));
        Assert.Equal(0, m.Count(talk.Key));
        Assert.DoesNotContain(Gate.Level, m.Looked);
        Assert.Equal(GaZi, StepRules.Decide(q, outside, m, DateTime.UtcNow).Target);
    }
}
