using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>Ga Zi's same-zone entrance and the daily objectives on the workshop floor.</summary>
public sealed class KoboldWorkshop
{
    public const uint QuestRow = 65536 + 1340;
    public const string EntryTextKey = "SCENE00023_EVENTAREA_WARP_YESNO_TITLE";

    public ScriptSpot Keeper { get; }
    private sealed record Target(uint Object, ScriptSpot? Spot);
    private sealed record Stage(Func<string> Place, string Question, uint Item, IReadOnlyList<Target> Targets, bool CountSlots = true);
    private readonly IReadOnlyDictionary<byte, Stage> stages;
    // EVENTRANGE0 through EVENTRANGE5 keep their original slots even when a Level row is unavailable.
    private readonly IReadOnlyList<ScriptSpot?> golemRanges;
    private readonly float minHeight;
    private readonly float maxHeight;

    public KoboldWorkshop(ScriptSpot keeper, ScriptSpot landing, ScriptSpot stone, uint bomb,
        IReadOnlyList<ScriptSpot?> golemRanges, string entryQuestion)
        : this(keeper, landing, new Dictionary<byte, Stage>
        {
            [2] = new(() => L("the golem sites"), entryQuestion, 0, []),
            [3] = new(() => L("the swaystone"), entryQuestion, bomb, [new(stone.Object, stone)], CountSlots: false),
        }, golemRanges) { }

    private KoboldWorkshop(ScriptSpot keeper, ScriptSpot landing, IReadOnlyDictionary<byte, Stage> stages,
        IReadOnlyList<ScriptSpot?> golemRanges)
    {
        Keeper = keeper;
        this.stages = stages;
        this.golemRanges = golemRanges;
        var heights = stages.Values.SelectMany(stage => stage.Targets).Where(t => t.Spot != null)
            .Select(t => t.Spot!.Position.Y).Append(landing.Position.Y).ToList();
        minHeight = heights.Min() - 8;
        maxHeight = heights.Max() + 9;
    }

    internal static KoboldWorkshop? ReadDaily(uint quest, IReadOnlyList<ScriptTodo> todos, Func<string, uint?> arg,
        Func<uint, ScriptSpot?> level, Func<string, string> text)
    {
        const uint belles = 65536 + 1341, contents = 65536 + 1342;
        if (quest is not (belles or contents)) return null;
        var actor = arg(quest == belles ? "ACTOR2" : "ACTOR1");
        var keeper = todos.SelectMany(t => t.Spots).FirstOrDefault(p => p.Object != 0 && p.Object == actor);
        if (keeper == null || level(arg("POPRANGE0") ?? 0) is not { } landing || keeper.Territory != landing.Territory) return null;

        // The journal points to a broad circle and Ga Zi. These Level rows place the individual quest objects;
        // verify their identities against the active quest's EOBJECT arguments before using their positions.
        Stage Work(Func<string> place, int scene, uint item, int firstObject, params uint[] levelIds)
        {
            var targets = levelIds.Select((id, i) =>
            {
                var obj = arg($"EOBJECT{firstObject + i}") ?? 0;
                var spot = level(id);
                return new Target(obj, spot?.Object == obj && spot.Territory == keeper.Territory ? spot : null);
            }).ToArray();
            return new(place, text($"SCENE{scene:00000}_EVENTAREA_WARP_YESNO_TITLE"), item, targets);
        }

        var stages = new Dictionary<byte, Stage>();
        if (quest == belles)
        {
            if (arg("ITEM0") is not { } coal || coal == 0 || arg("ITEM1") is not { } bombs || bombs == 0) return null;
            stages[2] = Work(() => L("the alchemy wain"), 18, coal, 0, 4634819, 4634820, 4634821);
            stages[3] = Work(() => L("the safe spot near the alchemy wain"), 30, bombs, 4, 4634822);
            stages[4] = Work(() => L("the smouldering embers"), 60, 0, 5, 4634823, 4634824, 4634825, 4634826, 4634827);
        }
        else stages[1] = Work(() => L("the silverpots"), 21, 0, 0, 4627326, 4627327, 4627330, 4627335, 4627337);
        return new(keeper, landing, stages, []);
    }

    // The silverpot work area and the golem room share a floor. The spur ends at the doorway (Level 2814962).
    // Past the bend the adjacent western room is public. The surface road above both wings is outside too.
    public bool Inside(uint territory, Vector3 position)
        => territory == Keeper.Territory && position.Y >= minHeight && position.Y <= maxHeight
            && position.X is >= 130 and <= 250 && position.Z is >= -637.6f and <= -520
            && (position.Z >= -594 || position.X >= 164);

    public bool Active(byte sequence) => stages.ContainsKey(sequence);
    internal string? EntryQuestion(byte sequence) => stages.GetValueOrDefault(sequence)?.Question;

    public bool CompleteEntry(StepPlan? plan, StepSnapshot s, StepMemory memory)
    {
        if (plan is not { Kind: StepKind.Talk, Target: { } npc } || npc.BaseId != Keeper.Object
            || !Active(s.Sequence) || !Inside(s.Territory, s.Player)) return false;
        memory.Attempts.Remove(plan.Key);
        memory.Tried.Remove(npc.Key);
        memory.Unreached.Remove(npc.Key);
        memory.Looked.Remove(Keeper.Level);
        return true;
    }

    public bool IsGolemRange(StepPlan? p) => p is { Kind: StepKind.Go } && golemRanges.Any(r => r?.Level == p.Level);

    // The smallest trigger is 3.5 yalms wide from its centre and 1.4 tall on either side.
    public static bool AtGolemRange(StepPlan p, Vector3 player)
        => p.Spot is { } centre && Math.Abs(player.Y - centre.Y) <= 1.35f
            && Vector2.DistanceSquared(new(player.X, player.Z), new(centre.X, centre.Z)) <= 9;

    private IEnumerable<ScriptSpot> Remaining(StepSnapshot s, StepMemory memory)
    {
        // Ga Zi's quest checks GetQuestBitFlag8(1..6) before each range can summon its golem.
        return golemRanges.Where((spot, index) => spot != null && !s.SlotComplete(index)
            && !memory.Looked.Contains(spot.Level)).OfType<ScriptSpot>();
    }

    public bool TryAnotherRange(StepPlan failed, StepSnapshot s, StepMemory memory)
    {
        if (s.Sequence != 2 || !Inside(s.Territory, s.Player) || !IsGolemRange(failed)
            || !Remaining(s, memory).Any(r => r.Level != failed.Level)) return false;
        return memory.Looked.Add(failed.Level);
    }

    public StepPlan Next(QuestScript q, StepSnapshot s, StepMemory memory, DateTime now)
    {
        if (!Inside(s.Territory, s.Player))
        {
            if (s.Territory == Keeper.Territory && StepRules.Pick(q, s, memory, o => o.Kind == StepObjectKind.Npc && o.BaseId == Keeper.Object) is { } npc)
                return StepRules.Talk(npc, L("enter the 13th Order workshop"));
            return !memory.Looked.Contains(Keeper.Level) ? Go(Keeper, L("the workshop entrance"), 3, false)
                : new(StepKind.AskUser, L("Couldn't enter the workshop. Speak to Ga Zi, then resume inside."));
        }

        var stage = stages[s.Sequence];
        if (stage.Targets.Count == 0)
        {
            var next = Remaining(s, memory).MinBy(p => Vector3.DistanceSquared(s.Player, p.Position));
            if (next != null) return Go(next, L("look for cobalt golems near the swaystone"), 2, true);
            return now - memory.ProgressAt < TimeSpan.FromSeconds(5) ? new(StepKind.Wait, L("waiting for a cobalt golem to appear"))
                : new(StepKind.AskUser, L("Couldn't find any more cobalt golems near the swaystone. Defeat the remaining golems, then resume."));
        }

        var remaining = stage.Targets.Where((t, i) => t.Object != 0 && (!stage.CountSlots || !s.SlotComplete(i))).ToList();
        if (remaining.Count == 0 && now - memory.ProgressAt < TimeSpan.FromSeconds(5))
            return new(StepKind.Wait, L("waiting for the quest journal to update"));
        var item = stage.Item == 0 ? null : q.KeyItems.FirstOrDefault(i => i.Id == stage.Item && i.Usable);
        if (stage.Item != 0 && (item == null || s.Count(stage.Item) == 0))
        {
            var itemName = item?.Name ?? L("quest item");
            return new(StepKind.AskUser, L($"The {itemName} is missing. Get it back, then resume."));
        }
        var target = StepRules.Pick(q, s, memory, o => o.Kind == StepObjectKind.Object && (!stage.CountSlots || o.Active)
            && remaining.Any(t => t.Object == o.BaseId) && (item == null || !memory.NotForItem(s, item.Id, o.Key)));
        if (target != null) return item != null ? StepRules.UseItemOn(item, target, s.Territory, true)
            : StepRules.Talk(target, L($"inspect {target.Name}")) with { OnFoot = true };
        var nextSpot = remaining.Select(t => t.Spot).OfType<ScriptSpot>().Where(p => !memory.Looked.Contains(p.Level))
            .MinBy(p => Vector3.DistanceSquared(s.Player, p.Position));
        return nextSpot != null ? Go(nextSpot, stage.Place(), 3, true)
            : new(StepKind.AskUser, L($"Couldn't find another quest target at {stage.Place()}. Finish this step, then resume."));
    }

    private static StepPlan Go(ScriptSpot spot, string what, float within, bool onFoot)
        => new(StepKind.Go, what) { Spot = spot.Position, Territory = spot.Territory, Level = spot.Level, Within = within, OnFoot = onFoot };
}
