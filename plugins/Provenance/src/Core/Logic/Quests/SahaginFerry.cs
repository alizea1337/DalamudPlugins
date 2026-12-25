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
    /// <summary>This near, the tamer would be in view.</summary>
    private const float Beside = 50f;

    private readonly uint own;
    private readonly List<ScriptSpot> landings;

    private SahaginFerry(uint own, List<ScriptSpot> landings) => (this.own, this.landings) = (own, landings);

    /// <summary>Null for every quest he doesn't take the character across for.</summary>
    internal static SahaginFerry? Read(Func<string, uint?> arg, Func<uint, ScriptSpot?> level)
        => arg("POPRANGE0") is { } own && Landings.Contains(own) && level(own) != null
            ? new(own, Landings.Select(level).OfType<ScriptSpot>().ToList()) : null;

    /// <summary>The landing of the isle or ship this place is on: the nearest one; 0 off all of them.</summary>
    private static uint Landing(List<ScriptSpot> landings, uint territory, Vector3 at)
        => territory == WesternLaNoscea && landings.MinBy(l => Away(l, at)) is { } nearest && Away(nearest, at) <= Reach ? nearest.Level : 0;

    /// <summary>A place on the quest's own isle or ship.</summary>
    internal bool Across(uint territory, Vector3 at) => Landing(landings, territory, at) == own;

    /// <summary>
    /// The way from the isle or a ship to somewhere else in the zone, for whatever quest: the free way back beside the landing leads off it.
    /// </summary>
    /// <param name="level">A Level row's place.</param>
    internal static bool LeavesByLink(Func<uint, ScriptSpot?> level, uint territory, Vector3 at, uint goalTerritory, Vector3 goal)
    {
        if (territory != WesternLaNoscea || goalTerritory != territory) return false;
        var places = Landings.Select(level).OfType<ScriptSpot>().ToList();
        return Landing(places, territory, at) is > 0 and var here && here != Landing(places, territory, goal);
    }

    private static float Away(ScriptSpot landing, Vector3 at) => Vector2.Distance(new(landing.Position.X, landing.Position.Z), new(at.X, at.Z));

    private static ScriptSpot? Shore(QuestScript q, StepSnapshot s) => q.TodosAt(s.Sequence).SelectMany(t => t.Spots).FirstOrDefault(p => p.Object == Tamer);

    /// <summary>The step is done across, and the character isn't there.</summary>
    internal bool Needed(QuestScript q, StepSnapshot s) => Shore(q, s) != null && !Across(s.Territory, s.Player);

    /// <summary>The tamer's Level row once the character is across: he stays marked, but the way to him leads off the step. Null otherwise.</summary>
    internal uint? Behind(QuestScript q, StepSnapshot s) => Across(s.Territory, s.Player) ? Shore(q, s)?.Level : null;

    /// <summary>The way across, before anything else of the quest's; null when it isn't needed.</summary>
    internal StepPlan? Next(QuestScript q, StepSnapshot s, StepMemory m)
        => !Needed(q, s) ? null
            : Board(q, s, m, Shore(q, s)!) ?? new(StepKind.AskUser, L("Nobody took you across to where this quest is played. Take the ride from the NPC marked on your map, then resume."));

    /// <summary>To the ferry at <paramref name="shore"/>; null when it was there and didn't take the character.</summary>
    internal static StepPlan? Board(QuestScript q, StepSnapshot s, StepMemory m, ScriptSpot shore)
    {
        if (StepRules.Pick(q, s, m, o => o.Kind == StepObjectKind.Npc && o.BaseId == shore.Object) is { } boat)
            return StepRules.Talk(boat, L("the step's marked target")) with { Marked = true };
        // Looked at on the way out says nothing once the character is somewhere else again.
        var there = s.Territory == shore.Territory && Vector3.Distance(s.Player, shore.Position) <= Beside;
        return there && m.Looked.Contains(shore.Level) ? null
            : new(StepKind.Go, L("the marked spot")) { Territory = shore.Territory, Spot = shore.Position, Level = shore.Level, Within = 6 };
    }
}
