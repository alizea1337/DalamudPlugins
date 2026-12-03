using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>Ga Zi's same-zone entrance and the objectives behind it for The Sly Salvages.</summary>
public sealed class KoboldWorkshop
{
    public const uint QuestRow = 65536 + 1340;
    public const string EntryTextKey = "SCENE00023_EVENTAREA_WARP_YESNO_TITLE";

    public ScriptSpot Keeper { get; }
    public ScriptSpot Stone { get; }
    public uint Bomb { get; }
    // EVENTRANGE0 through EVENTRANGE5 keep their original slots even when a Level row is unavailable.
    private readonly IReadOnlyList<ScriptSpot?> golemRanges;
    public string EntryQuestion { get; }
    private readonly float minHeight;
    private readonly float maxHeight;

    public KoboldWorkshop(ScriptSpot keeper, ScriptSpot landing, ScriptSpot stone, uint bomb,
        IReadOnlyList<ScriptSpot?> golemRanges, string entryQuestion)
    {
        Keeper = keeper;
        Stone = stone;
        Bomb = bomb;
        this.golemRanges = golemRanges;
        EntryQuestion = entryQuestion;

        minHeight = Math.Min(stone.Position.Y, landing.Position.Y) - 8;
        maxHeight = Math.Max(stone.Position.Y, landing.Position.Y) + 9;
    }

    // The silverpot work area and the golem room share a floor. The spur ends at the doorway (Level 2814962).
    // Past the bend the adjacent western room is public. The surface road above both wings is outside too.
    public bool Inside(uint territory, Vector3 position)
        => territory == Stone.Territory && position.Y >= minHeight && position.Y <= maxHeight
            && position.X is >= 130 and <= 250 && position.Z is >= -637.6f and <= -520
            && (position.Z >= -594 || position.X >= 164);

    public static bool Active(byte sequence) => sequence is 2 or 3;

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
        var spent = s.Variables.Length > 5 ? s.Variables[5] : 0;
        return golemRanges.Where((spot, index) => spot != null && (spent & (0x80 >> index)) == 0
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
                return StepRules.Talk(npc, "enter the 13th Order workshop");
            return !memory.Looked.Contains(Keeper.Level) ? Go(Keeper, "the workshop entrance", 3, false)
                : new(StepKind.AskUser, "Couldn't enter the workshop. Speak to Ga Zi, then resume inside.");
        }

        if (s.Sequence == 2)
        {
            var next = Remaining(s, memory).MinBy(p => Vector3.DistanceSquared(s.Player, p.Position));
            if (next != null) return Go(next, "look for cobalt golems near the swaystone", 2, true);
            return now - memory.ProgressAt < TimeSpan.FromSeconds(5) ? new(StepKind.Wait, "waiting for a cobalt golem to appear")
                : new(StepKind.AskUser, "Couldn't find any more cobalt golems near the swaystone. Defeat the remaining golems, then resume.");
        }

        if (q.KeyItems.FirstOrDefault(i => i.Id == Bomb && i.Usable) is not { } item || s.Count(Bomb) == 0)
            return new(StepKind.AskUser, "The waymaker bomb is missing. Get it back, then resume.");
        var target = StepRules.Pick(q, s, memory, o => o.Kind == StepObjectKind.Object && o.BaseId == Stone.Object
            && !memory.NotForItem(s, Bomb, o.Key));
        if (target != null) return StepRules.UseItemOn(item, target, s.Territory, true);
        return !memory.Looked.Contains(Stone.Level) ? Go(Stone, "the swaystone", 3, true)
            : new(StepKind.AskUser, "Couldn't use the waymaker bomb on the swaystone. Use it there, then resume.");
    }

    private static StepPlan Go(ScriptSpot spot, string what, float within, bool onFoot)
        => new(StepKind.Go, what) { Spot = spot.Position, Territory = spot.Territory, Level = spot.Level, Within = within, OnFoot = onFoot };
}
