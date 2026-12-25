using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Quests;

/// <summary>
/// The place a Sahagin daily is played on when only the elbst tamer at Novv's Nursery leads there: Moonshade Isle or one of four ships.
/// Each is closed off from the others, some less than 60 yalms apart, so another one's quest objects and enemies can be in view with no way to them.
/// </summary>
internal sealed class SahaginFerry
{
    private const uint WesternLaNoscea = 138, Tamer = 1005946;
    /// <summary>The Level rows he sets the character down at (the quests' <c>POPRANGE0</c>): the isle, then the ships.</summary>
    private static readonly uint[] Landings = [4629125, 4629127, 4629129, 4629130, 4629133];
    /// <summary>The isle and the ships reach less far than this from where he sets the character down.</summary>
    private const float Reach = 100f;

    private readonly uint own;
    private readonly List<ScriptSpot> landings;

    private SahaginFerry(uint own, List<ScriptSpot> landings) => (this.own, this.landings) = (own, landings);

    /// <summary>Null for every quest he doesn't take the character across for.</summary>
    internal static SahaginFerry? Read(Func<string, uint?> arg, Func<uint, ScriptSpot?> level)
        => arg("POPRANGE0") is { } own && Landings.Contains(own) && level(own) != null
            ? new(own, Landings.Select(level).OfType<ScriptSpot>().ToList()) : null;

    /// <summary>A place on the quest's own isle or ship: nearer to its landing than to any other.</summary>
    internal bool Across(uint territory, Vector3 at)
        => territory == WesternLaNoscea && landings.MinBy(l => Away(l, at)) is { } nearest && nearest.Level == own && Away(nearest, at) <= Reach;

    private static float Away(ScriptSpot landing, Vector3 at) => Vector2.Distance(new(landing.Position.X, landing.Position.Z), new(at.X, at.Z));

    private static ScriptSpot? Shore(QuestScript q, StepSnapshot s) => q.TodosAt(s.Sequence).SelectMany(t => t.Spots).FirstOrDefault(p => p.Object == Tamer);

    /// <summary>The step is done across, and the character isn't there.</summary>
    internal bool Needed(QuestScript q, StepSnapshot s) => Shore(q, s) != null && !Across(s.Territory, s.Player);

    /// <summary>The way across, before anything else of the quest's; null when it isn't needed.</summary>
    internal StepPlan? Next(QuestScript q, StepSnapshot s, StepMemory m)
        => !Needed(q, s) ? null
            : Board(q, s, m, Shore(q, s)!) ?? new(StepKind.AskUser, L("Nobody took you across to where this quest is played. Take the ride from the NPC marked on your map, then resume."));

    /// <summary>To the ferry at <paramref name="shore"/>; null when it was there and didn't take the character.</summary>
    internal static StepPlan? Board(QuestScript q, StepSnapshot s, StepMemory m, ScriptSpot shore)
    {
        if (StepRules.Pick(q, s, m, o => o.Kind == StepObjectKind.Npc && o.BaseId == shore.Object) is { } boat)
            return StepRules.Talk(boat, L("the step's marked target")) with { Marked = true };
        return m.Looked.Contains(shore.Level) ? null
            : new(StepKind.Go, L("the marked spot")) { Territory = shore.Territory, Spot = shore.Position, Level = shore.Level, Within = 6 };
    }
}
