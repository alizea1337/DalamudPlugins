using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Quests;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Several dailies accepted together: each one's objectives first, the stepper stopping where only the report is left
/// (<see cref="StepRules.ReadyToReport"/>), then the turn-ins together. The order of the objectives, the crafting
/// pooled into one go, and what's left to turn in are <see cref="TribeBatch"/>'s.
/// </summary>
public class BatchTurnInTests
{
    private static readonly DateTime T0 = new(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc);
    private const uint Zone = 813, Other = 814, Giver = 1033712, Crp = 8, Pld = 19;

    private static ScriptSpot Npc(uint id, float x) => new(id + 7, Zone, new Vector3(x, 0, 0), id, false);
    private static ScriptTodo Line(int index, byte seq, string text, params ScriptSpot[] spots) => new(index, seq, 1, spots, text);

    private static QuestScript CraftQuest(bool materialsGuessed = false) => new()
    {
        Quest = 65536 + 3902, Name = "Lakeland Neighbors", Giver = Giver, TargetEnd = Giver, Product = 31147, Materials = 31146,
        MaterialsGuessed = materialsGuessed,
        GiverSpot = Npc(Giver, 500),
        Todos = new[]
        {
            Line(0, 1, "Speak with the dwarven tinkerer.", Npc(1034103, 20)),
            Line(1, 2, "Synthesize .", Npc(1034104, 21), Npc(1034105, 22)),
            Line(2, 255, "Report to Regitt.", Npc(Giver, 500)),
        },
    };

    private static QuestScript TalkQuest() => new()
    {
        Quest = 65536 + 3903, Name = "Talking Shop", Giver = Giver, TargetEnd = Giver, GiverSpot = Npc(Giver, 500),
        Todos = new[] { Line(0, 1, "Speak with someone.", Npc(1034103, 20)), Line(1, 255, "Report to Regitt.", Npc(Giver, 500)) },
    };

    private static StepObject Obj(ulong id, uint baseId, float x, string name = "someone")
        => new(id, baseId, StepObjectKind.Npc, name, new Vector3(x, 0, 0), 71223, true, true);

    private static StepSnapshot Snap(QuestScript q, byte seq, IEnumerable<StepObject>? objects = null, IEnumerable<TodoProgress>? todos = null,
        Dictionary<uint, int>? items = null, uint job = Crp, bool combat = false, bool read = true, HashSet<uint>? statuses = null, bool mounted = false,
        uint mount = 0, IEnumerable<StepEnemy>? mobs = null)
        => new()
        {
            Quest = q.Quest, Accepted = true, Sequence = seq, AcceptJob = job, Job = job, Fighter = !StepRules.HandOrLand(job), Territory = Zone,
            Player = Vector3.Zero, Objects = objects?.ToList() ?? new List<StepObject>(), Todos = todos?.ToList() ?? new List<TodoProgress>(),
            Items = items ?? new Dictionary<uint, int>(), InCombat = combat, ScriptRead = read, Statuses = statuses ?? new HashSet<uint>(),
            Mounted = mounted, Mount = mount, Hostiles = mobs?.ToList() ?? new List<StepEnemy>(),
        };

    private static StepPlan Decide(QuestScript q, StepSnapshot s, bool stopAtReport = true)
    {
        var m = new StepMemory();
        if (s.ScriptRead) m.Observe(s.Signature(), T0);
        return StepRules.Decide(q, s, m, T0, stopAtReport: stopAtReport);
    }

    // ------------------------------------------------------------------ the report's NPC out of reach

    [Fact]
    public void ATurnInWhoseNpcCouldntBeReachedIsLeftWithThatReasonNotAGuess()
    {
        // The talks to Regitt were refused from a roof beside him, and his marked spot was looked at: nothing else to try.
        var q = TalkQuest();
        var regitt = Obj(1, Giver, 500, "Regitt");
        var s = Snap(q, 255, new[] { regitt });
        var m = new StepMemory();
        m.Observe(s.Signature(), T0);
        m.Tried.Add(regitt.Key);
        m.Looked.Add(Giver + 7);
        var guess = StepRules.Decide(q, s, m, T0, stopAtReport: false);
        Assert.True(guess.What.Contains("Can't tell"), guess.ToString());

        m.Unreached[regitt.Key] = "the game doesn't let the character do that from where it stands, and stepping nearer failed: No way there.";
        var ask = StepRules.Decide(q, s, m, T0, stopAtReport: false);
        Assert.Equal(StepKind.AskUser, ask.Kind);
        Assert.StartsWith("Couldn't reach Regitt: the game doesn't let", ask.What);
        Assert.DoesNotContain("Can't tell", ask.What);
    }

    // ------------------------------------------------------------------ the stepper stops before the report

    [Fact]
    public void AtTheReportWithNothingLeftToDoTheStepperStopsWhenAskedTo()
    {
        var q = TalkQuest();
        var s = Snap(q, 255, new[] { Obj(1, Giver, 500, "Regitt") });
        Assert.Equal(StepKind.ReportLater, Decide(q, s).Kind);
        // Not asked to: the report itself.
        Assert.Equal(StepKind.Talk, Decide(q, s, stopAtReport: false).Kind);
        // Before the report: the quest's own step.
        Assert.Equal(StepKind.Talk, Decide(q, Snap(q, 1, new[] { Obj(2, 1034103, 20) })).Kind);
    }

    [Fact]
    public void WithNoLineNamingTheProductOnlyTheScriptsOwnMaterialsAreCraftedUp()
    {
        // No to-do line carries the product (older quests): one product per material held, when the script names them.
        var named = CraftQuest();
        var s = Snap(named, 2, new[] { Obj(1, 1034104, 21) }, items: new() { [31146] = 5 });
        Assert.Equal(5, StepRules.Craft(named, s)?.Count);
        // Materials only guessed from the recipe (an ordinary ingredient): the player's own stock isn't crafted up.
        Assert.Null(StepRules.Craft(CraftQuest(materialsGuessed: true), s));
    }

    [Fact]
    public void ACraftingDailyStopsOnlyOnceItsItemsAreMade()
    {
        var q = CraftQuest();
        // At the crafting line, with materials: the craft (not the report).
        var crafting = Snap(q, 2, new[] { Obj(1, 1034104, 21) }, new[] { new TodoProgress(1, false, 1, 3, 31147) }, new() { [31147] = 1, [31146] = 2 });
        Assert.Equal(StepKind.Craft, Decide(q, crafting).Kind);
        // Handed in, at the report: stop.
        Assert.Equal(StepKind.ReportLater, Decide(q, Snap(q, 255, new[] { Obj(1, Giver, 500) })).Kind);
    }

    [Fact]
    public void AGatheringDailyWhoseGatheringIsAtTheReportStopsOnlyOnceItsGathered()
    {
        // 41 gatherer dailies have all their lines at sequence 255: the gathering is still to do there.
        var q = new QuestScript
        {
            Quest = 65536 + 3806, Giver = Giver, TargetEnd = Giver, GiverSpot = Npc(Giver, 500),
            GatherItems = new Dictionary<uint, uint> { [16] = 5000 },
            Todos = new[] { Line(0, 255, "Deliver ore.", Npc(Giver, 500)) },
        };
        var s = Snap(q, 255, new[] { Obj(1, Giver, 500) }, new[] { new TodoProgress(0, false, 1, 3, 5000) }, new() { [5000] = 1 }, job: 16);
        Assert.Equal(StepKind.Gather, Decide(q, s).Kind);
        var gathered = Snap(q, 255, new[] { Obj(1, Giver, 500) }, new[] { new TodoProgress(0, false, 3, 3, 5000) }, new() { [5000] = 3 }, job: 16);
        Assert.Equal(StepKind.ReportLater, Decide(q, gathered).Kind);
    }

    [Fact]
    public void TheStepperDoesntStopWhileAttackedOnTheQuestMountOrCarrying()
    {
        var q = TalkQuest();
        var giver = Obj(1, Giver, 500);
        // Something attacks: fought first (the run doesn't move on to another quest with it on the character).
        var mob = new StepEnemy(9, 9999, 1, "mob", new Vector3(3, 0, 0)) { Hostile = true, Targetable = true, InCombat = true, Target = EnemyTarget.You };
        Assert.Equal(StepKind.Fight, Decide(q, Snap(q, 255, new[] { giver }, job: Pld, combat: true, read: false, mobs: new[] { mob })).Kind);
        // In combat with nothing to fight (the tail of it): wait, no stop yet.
        Assert.Equal(StepKind.Wait, Decide(q, Snap(q, 255, new[] { giver }, job: Pld, combat: true, read: false)).Kind);
        // Carrying what the report hands over: on to the report (another quest's trip would lose it).
        var carry = new QuestScript { Quest = q.Quest, Giver = Giver, TargetEnd = Giver, GiverSpot = q.GiverSpot, Todos = q.Todos, CarryStatus = 1234 };
        Assert.Equal(StepKind.Talk, Decide(carry, Snap(carry, 255, new[] { giver }, statuses: new HashSet<uint> { 1234 })).Kind);
    }

    // ------------------------------------------------------------------ the order of the objectives

    private static Func<uint, BatchSpot?> Spots(params (uint Quest, uint Zone, float X)[] spots)
        => q => spots.Where(s => s.Quest == q).Select(s => new BatchSpot(s.Zone, new Vector3(s.X, 0, 0))).Cast<BatchSpot?>().FirstOrDefault();

    [Fact]
    public void TheObjectivesGoNearestNextFromWhereTheCharacterIs()
    {
        var batch = new TribeBatch(new uint[] { 1, 2, 3, 4 });
        var spots = Spots((1, Zone, 300), (2, Zone, 50), (3, Other, 0), (4, Zone, 120));
        Assert.Equal(2u, batch.NextObjective(Zone, Vector3.Zero, spots));
        batch.AtReport(2);
        // From quest 2's place, 4 is nearer than 1; the one in another zone comes last.
        Assert.Equal(4u, batch.NextObjective(Zone, new Vector3(50, 0, 0), spots));
        batch.AtReport(4);
        Assert.Equal(1u, batch.NextObjective(Zone, new Vector3(120, 0, 0), spots));
        batch.AtReport(1);
        Assert.Equal(3u, batch.NextObjective(Zone, new Vector3(300, 0, 0), spots));
        batch.AtReport(3);
        Assert.Null(batch.NextObjective(Zone, Vector3.Zero, spots));
    }

    [Fact]
    public void AQuestWithoutAKnownPlaceComesAfterThoseNearbyInTheBatchsOrder()
    {
        var batch = new TribeBatch(new uint[] { 7, 8, 9 });
        var spots = Spots((9, Zone, 40));
        Assert.Equal(9u, batch.NextObjective(Zone, Vector3.Zero, spots));
        batch.AtReport(9);
        Assert.Equal(7u, batch.NextObjective(Zone, Vector3.Zero, spots));
    }

    // ------------------------------------------------------------------ crafting in one go

    [Fact]
    public void ParkedCraftsAreDoneInOneGoPerClassThenTheirQuestsGoOn()
    {
        var batch = new TribeBatch(new uint[] { 1, 2, 3 });
        Assert.True(batch.MayPark(1));
        batch.Park(new BatchCraft(1, 500, 3, Crp, false));
        batch.Park(new BatchCraft(2, 600, 2, Crp, true));
        batch.Park(new BatchCraft(3, 500, 1, Crp, false));
        // Parked quests aren't picked for objectives until the crafting is done.
        Assert.Null(batch.NextObjective(Zone, Vector3.Zero, _ => null));
        var groups = batch.Crafts();
        var group = Assert.Single(groups);
        Assert.Equal(2, group.Count);
        Assert.Equal(4, group.Single(c => c.Product == 500).Remaining);
        Assert.True(group.Single(c => c.Product == 600).Hq);

        batch.Crafted();
        Assert.Empty(batch.Crafts());
        // Back to their objectives (the hand-over), once each; a second ask for crafting is done on the spot.
        Assert.Equal(1u, batch.NextObjective(Zone, Vector3.Zero, _ => null));
        Assert.False(batch.MayPark(1));
    }

    [Fact]
    public void CraftsOfTwoClassesAreTwoGoes()
    {
        var batch = new TribeBatch(new uint[] { 1, 2 });
        batch.Park(new BatchCraft(1, 500, 3, Crp, false));
        batch.Park(new BatchCraft(2, 700, 3, 9, false));
        Assert.Equal(2, batch.Crafts().Count);
    }

    // ------------------------------------------------------------------ the turn-ins

    [Fact]
    public void TurnInsAtTheSameNpcComeTogetherNearestFirst()
    {
        var batch = new TribeBatch(new uint[] { 1, 2, 3, 4 });
        foreach (var q in new uint[] { 1, 2, 3, 4 }) batch.AtReport(q);
        // 1 and 3 go to a giver 400 yalms off, 2 and 4 to one 100 yalms off.
        Func<uint, BatchTurnIn> turnIn = q => q is 1 or 3 ? new BatchTurnIn(10, new BatchSpot(Zone, new Vector3(400, 0, 0))) : new BatchTurnIn(20, new BatchSpot(Zone, new Vector3(100, 0, 0)));
        Assert.Equal(2u, batch.NextReport(Zone, Vector3.Zero, turnIn));
        // Asking again changes nothing until a turn-in starts.
        Assert.Equal(2u, batch.NextReport(Zone, Vector3.Zero, turnIn));
        batch.TurningIn(20);
        batch.Done(2);
        // At that giver: the other quest for the same one, before anything else (even from further off).
        Assert.Equal(4u, batch.NextReport(Zone, new Vector3(400, 0, 0), turnIn));
        batch.Done(4);
        Assert.Equal(1u, batch.NextReport(Zone, new Vector3(100, 0, 0), turnIn));
        batch.TurningIn(10);
        batch.Done(1);
        Assert.Equal(3u, batch.NextReport(Zone, new Vector3(400, 0, 0), turnIn));
        batch.Done(3);
        Assert.Null(batch.NextReport(Zone, Vector3.Zero, turnIn));
        Assert.True(batch.Finished);
    }

    [Fact]
    public void ADailyThatFailsOrIsLeftToThePlayerSkipsOnlyItsOwnTurnIn()
    {
        var batch = new TribeBatch(new uint[] { 1, 2, 3 });
        batch.Skip(2, "Couldn't find the quest's enemies");
        batch.AtReport(1);
        batch.AtReport(3);
        Assert.Null(batch.NextObjective(Zone, Vector3.Zero, _ => null));
        Func<uint, BatchTurnIn> turnIn = _ => new BatchTurnIn(10, null);
        Assert.Equal(1u, batch.NextReport(Zone, Vector3.Zero, turnIn));
        batch.Done(1);
        Assert.Equal(3u, batch.NextReport(Zone, Vector3.Zero, turnIn));
        batch.Done(3);
        Assert.Null(batch.NextReport(Zone, Vector3.Zero, turnIn));
        var skipped = Assert.Single(batch.Skipped);
        Assert.Equal(2u, skipped.Quest);
        Assert.Equal("Couldn't find the quest's enemies", skipped.Why);
        Assert.True(batch.Finished);
    }

    [Fact]
    public void ReportsWaitForEveryObjectiveAndTheCrafting()
    {
        var batch = new TribeBatch(new uint[] { 1, 2 });
        batch.AtReport(1);
        Func<uint, BatchTurnIn> turnIn = _ => new BatchTurnIn(10, null);
        Assert.False(batch.ReportsDue);
        batch.Park(new BatchCraft(2, 500, 1, Crp, false));
        Assert.False(batch.ReportsDue);
        batch.Crafted();
        Assert.False(batch.ReportsDue);
        batch.AtReport(2);
        Assert.True(batch.ReportsDue);
        Assert.Equal(1u, batch.NextReport(Zone, Vector3.Zero, turnIn));
    }

    [Fact]
    public void ADailyAtItsReportWithNothingLeftToMakeIsDoneAndWaitingToBeHandedIn()
    {
        // From the game data alone (the journal's sequence), for the message when the run stops or pauses.
        Assert.True(StepRules.ReportOnly(TalkQuest(), 255, Crp));
        Assert.False(StepRules.ReportOnly(TalkQuest(), 1, Crp));
        Assert.True(StepRules.ReportOnly(CraftQuest(), 255, Crp));
        // A gatherer daily with all its lines at the report gathers there first: not done yet.
        var gather = new QuestScript
        {
            Quest = 65536 + 3806, Giver = Giver, TargetEnd = Giver, GatherItems = new Dictionary<uint, uint> { [16] = 5000 },
            Todos = new[] { Line(0, 255, "Deliver ore.", Npc(Giver, 500)) },
        };
        Assert.False(StepRules.ReportOnly(gather, 255, 16));
        // A crafting line at the report itself: not done yet either.
        var craftAtReport = new QuestScript
        {
            Quest = 65536 + 3904, Giver = Giver, TargetEnd = Giver, Product = 31147, Materials = 31146,
            Todos = new[] { Line(0, 255, "Synthesize .", Npc(1034104, 21), Npc(1034105, 22)) },
        };
        Assert.False(StepRules.ReportOnly(craftAtReport, 255, Crp));
    }

    [Fact]
    public void TheCraftingInOneGoIsDoneAtTheNearestGiverItsDailiesAreTurnedInTo()
    {
        var batch = new TribeBatch(new uint[] { 1, 2, 3 });
        batch.Park(new BatchCraft(1, 500, 3, Crp, false));
        batch.AtReport(2);
        Func<uint, BatchTurnIn> turnIn = q => q == 1 ? new BatchTurnIn(10, new BatchSpot(Zone, new Vector3(300, 0, 0))) : new BatchTurnIn(20, new BatchSpot(Zone, new Vector3(50, 0, 0)));
        // Quest 3 still has objectives: not yet.
        Assert.Null(batch.CraftAt(Zone, Vector3.Zero, turnIn));
        batch.AtReport(3);
        // The first turn-in's giver: the nearest of those the batch goes to.
        Assert.Equal(20u, batch.CraftAt(Zone, Vector3.Zero, turnIn)!.Npc);
    }

    [Fact]
    public void ADailyTheRunDidntTurnInItselfStillCountsAsDone()
    {
        var batch = new TribeBatch(new uint[] { 1, 2 });
        batch.Done(1);
        batch.AtReport(2);
        Assert.Empty(batch.Skipped);
        Assert.True(batch.ReportsDue);
    }

    [Fact]
    public void PausedBetweenObjectivesAndReportsTheBatchCountsEachManualOldHandInOnce()
    {
        const uint a = 69438, b = 69439, c = 69440;
        var old = new HashSet<uint> { a, b, c };
        var batch = new TribeBatch(old, old);
        batch.AtReport(a);
        batch.AtReport(b);
        Assert.Equal(c, batch.NextObjective(Zone, Vector3.Zero, _ => null));
        batch.ObserveQuestLog(1602, (int)a);
        batch.ObserveQuestLog(1602, (int)b);
        batch.AtReport(c);
        batch.ObserveQuestLog(1601, (int)a);
        var journal = new HashSet<uint> { a, c };

        Assert.Equal(new[] { a, b }, batch.TakeHandIns(journal.Contains, _ => false, T0).Order());
        Assert.Empty(batch.TakeHandIns(journal.Contains, _ => false, T0));
        Assert.Equal(c, batch.NextReport(Zone, Vector3.Zero, _ => new BatchTurnIn(Giver, null)));
    }

    [Theory]
    [InlineData(1, 10, false)]
    [InlineData(2, 10, true)]
    [InlineData(1, 11, true)]
    public void ANewAcceptanceBetweenJournalReadsRetiresOnlyThatCharactersOldEntry(ulong character, long day, bool stillOld)
    {
        var a = new AcceptedTribeQuest(Daily(3902, Giver), 255, Crp, Today: true);
        var b = new AcceptedTribeQuest(Daily(3903, Giver), 1, Crp, Today: true);
        var held = new TribeLeftovers();
        held.Apply(1, 10, new List<AcceptedTribeQuest> { a, b }, giverBlocked: true);
        var rows = new HashSet<uint> { a.Quest.RowId, b.Quest.RowId };
        var batch = new TribeBatch(rows, rows);
        Assert.False(batch.ObserveQuestLog(1602, (int)a.Quest.RowId));
        Assert.True(batch.ObserveQuestLog(1601, (int)a.Quest.RowId));
        held.NoteReaccepted(character, day, a.Quest.RowId);
        var current = new List<AcceptedTribeQuest> { a, b };
        held.Apply(1, 10, current);
        Assert.Equal(stillOld, current[0].Leftover);
        Assert.True(current[1].Leftover);
    }

    [Fact]
    public void AbandoningAndRetakingAPriorDayDailyDoesNotCountAsAHandIn()
    {
        const uint row = 69438;
        var old = new HashSet<uint> { row };
        var batch = new TribeBatch(old, old);
        Assert.False(batch.ObserveQuestLog(1604, (int)row));
        Assert.False(batch.ObserveQuestLog(1602, (int)row));
        Assert.Equal(StepKind.Failed, batch.Carryover(row)!.Result(false, true, T0));
        Assert.True(batch.ObserveQuestLog(1601, (int)row));
        Assert.Empty(batch.TakeHandIns(_ => true, _ => true, T0));
        Assert.Equal(StepKind.Failed, batch.Carryover(row)!.Result(true, true, T0));
    }

    // ------------------------------------------------------------------ one giver's dailies on two classes, one batch

    private static TribeQuest Daily(ushort number, uint giver)
        => new(0x10000u + number, 1, $"Quest {number}", TribeQuestKind.Daily, 1, 1, giver, giver, TribeKind.Battle, 50, 60, StepKinds.Combat,
            null, Array.Empty<QuestGather>(), 0, Array.Empty<uint>(), (0, 0), Array.Empty<uint>(), Array.Empty<uint>(), Array.Empty<uint>());

    private static TribeGiver GiverAt(uint npc, float x = 0, uint zone = 100) => new(npc, $"Giver {npc}", zone, "Place", new Vector3(x, 0, 0), 1, 1);

    private static Tribe Society(uint id, params TribeGiver[] givers)
        => new(id, $"Society {id}", 0, TribeKind.Battle, 8, 1, 21000 + id, 100, "Place", 0, 41, givers, Array.Empty<TribeUnlockStep>(),
            Array.Empty<TribeRankQuest>(), 0, "", Array.Empty<TribeShopItem>(), Array.Empty<TribeAchievement>(), Array.Empty<TribeQuest>());

    [Fact]
    public void TheSameGiversDailiesOnAnotherClassJoinTheVisitAndSoTheBatch()
    {
        var g = GiverAt(500);
        var near = GiverAt(501, 40);
        var far = GiverAt(502, 400);
        var tribe = Society(1, g, near, far);
        var asPld = new TribeVisit(tribe, g, Pld, new[] { new PlannedQuest(Daily(1, 500), Pld, false, false, null, 0) });
        var asWar = new TribeVisit(tribe, g, 21, new[] { new PlannedQuest(Daily(2, 500), 21, false, false, null, 0) });
        var nearby = new TribeVisit(tribe, near, Pld, new[] { new PlannedQuest(Daily(3, 501), Pld, false, false, null, 0) });
        var farOff = new TribeVisit(tribe, far, Pld, new[] { new PlannedQuest(Daily(4, 502), Pld, false, false, null, 0) });
        var visits = new[] { asPld, asWar, nearby, farOff };
        var chained = new List<TribeVisit> { asPld };
        bool Chained(TribeVisit v) => chained.Any(c => ReferenceEquals(c, v));
        var next = VisitChain.Next(visits, asPld, Chained, _ => false, _ => true);
        Assert.Same(asWar, next);
        chained.Add(next!);
        Assert.Same(nearby, VisitChain.Next(visits, asWar, Chained, _ => false, _ => true));
        chained.Add(nearby);
        // A giver far off isn't part of this visit.
        Assert.Null(VisitChain.Next(visits, nearby, Chained, _ => false, _ => true));
        // A giver left out today, or nothing left to accept: not chained.
        Assert.Null(VisitChain.Next(visits, asPld, v => ReferenceEquals(v, asPld), npc => npc is 500 or 501, _ => true));
        Assert.Null(VisitChain.Next(visits, asPld, v => ReferenceEquals(v, asPld), _ => false, _ => false));
    }
}
