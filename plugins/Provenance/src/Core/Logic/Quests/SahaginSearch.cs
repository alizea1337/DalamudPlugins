using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Move;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Quests;

/// <summary>Search sites for the Sahagin dailies whose journal circles are below the walkable ground.</summary>
internal sealed class SahaginSearch
{
    private const uint Salvation = 65536 + 1383, Shadow = 65536 + 1398;
    private const uint WesternLaNoscea = 138, Sentry = 767, EventRange = 5_000_000;
    private readonly uint ferry;
    private sealed record Site(int Slot, ScriptSpot Spot, uint Npc);
    private readonly List<Site> sites = [];

    private SahaginSearch(uint ferry) => this.ferry = ferry;

    internal static bool ForQuest(uint quest) => quest is Salvation or Shadow;

    internal static SahaginSearch? Read(uint quest, Func<string, uint?> arg, IReadOnlyList<ListenerRow> listeners,
        Func<uint, ScriptSpot?> level, Action<uint>? missingRows = null)
    {
        if (!ForQuest(quest)) return null;
        var search = new SahaginSearch(quest == Shadow ? arg("ACTOR1") ?? 0 : 0);
        if (quest == Shadow)
        {
            // Each EVENTRANGE triggers a Reaver several yalms away. Keep the original journal slots across missing rows.
            for (var i = 0; i < 6; ++i)
                if (arg($"EVENTRANGE{i}") is uint id
                    && listeners.Any(l => l is { Sequence: 1, Kind: 10, ConditionType: 3, Listener: EventRange } && l.ConditionValue == id)
                    && level(id) is { Territory: WesternLaNoscea, Object: EventRange } trigger)
                    search.sites.Add(new(i, trigger, 0));
        }
        else
        {
            // ACTOR1..7 stand at ENEMY0..6. The script checks GetQuestBitFlag8(1..7) in that order.
            for (var i = 0; i < 7; ++i)
            {
                if (arg($"ACTOR{i + 1}") is not uint npc || npc == 0 || arg($"ENEMY{i}") is not uint id
                    || !listeners.Any(l => l is { Sequence: 1, Kind: 1 } && l.Listener == npc)
                    || !listeners.Any(l => l is { Sequence: 1, Kind: 9, ConditionType: 3, Listener: Sentry } && l.ConditionValue == id)
                    || level(id) is not { Territory: WesternLaNoscea, Object: Sentry } spot) continue;
                search.sites.Add(new(i, spot, npc));
            }
        }
        if (search.sites.Count == 0 || quest == Shadow && search.ferry == 0) missingRows?.Invoke(quest);
        return search.sites.Count == 0 ? null : search;
    }

    // The script is cached. A missing ferry only rules out this search while the character is off the island.
    internal static SahaginSearch? Read(QuestScript q, StepSnapshot s)
        => s.Sequence == 1 && q.Sahagin is { } search
            && (q.Quest != Shadow || search.ferry != 0 || search.InArea(s)) ? search : null;

    internal static HashSet<uint> SubmergedAreas(QuestScript q, StepSnapshot s)
        => s.Markers.Where(k => k.IsArea).Select(StepRules.MarkerKey)
            .Concat(q.TodosAt(1).SelectMany(t => t.Spots).Where(p => p.Area).Select(p => p.Level)).ToHashSet();

    internal static float? FloorHeight(Vector3 row, Func<Vector3, float, float, Vector3?> nearest)
    {
        // These open-air sites have a submerged layer. Look down from above the row, allowing
        // five yalms of height error plus map rounding, and keep the original trigger's X/Z.
        const float reach = 6f;
        var floor = nearest(row + reach * Vector3.UnitY, 1f, 2 * reach);
        return floor is { } p && Math.Abs(p.Y - row.Y) <= reach ? p.Y : null;
    }

    private Site? SiteFor(StepPlan? plan) => plan switch
    {
        { Kind: StepKind.Go } => sites.Find(site => site.Spot.Level == plan.Level),
        { Kind: StepKind.Talk, Target: { } npc } => sites.Find(site => site.Npc != 0 && site.Npc == npc.BaseId),
        _ => null,
    };

    // The ferry and the island share a zone.
    private bool InArea(StepSnapshot s)
        => !s.Swimming && s.Territory == WesternLaNoscea
            && sites.Any(site => StepPlan.InHorizontalRange(s.Player, site.Spot.Position, 100));

    internal bool LocalSearch(StepPlan plan, StepSnapshot s)
        => s.Sequence == 1 && SiteFor(plan) != null && InArea(s);

    internal bool TryAnotherSite(QuestScript q, StepPlan failed, StepSnapshot s, StepMemory memory, NavFailure? failure)
    {
        // Recovery can have taken the character back to Aleport before the final refusal.
        if (failure is not { GroundRefusal: true } || s.Sequence != 1
            || s.Territory != WesternLaNoscea || SiteFor(failed) is not { } blocked)
            return false;
        memory.RefusedSites.Add(blocked.Spot.Level);
        if (FindSite(q, s, memory) == null)
        {
            memory.ResumeSentry = blocked.Npc;
            return false;
        }
        memory.ResumeSentry = 0;
        var skipped = memory.Looked.Add(blocked.Spot.Level);
        return failed.Target is { } npc ? memory.Tried.Add(npc.Key) : skipped;
    }

    internal bool SummonsEnemy(StepPlan? plan)
        => SiteFor(plan) is { } site && (site.Npc == 0 || plan?.Kind == StepKind.Talk);

    internal StepPlan Next(QuestScript q, StepSnapshot s, StepMemory memory)
    {
        // The ferry stays marked even after the crossing.
        if (q.Quest == Shadow && !InArea(s))
        {
            var shore = q.TodosAt(1).SelectMany(t => t.Spots)
                .FirstOrDefault(p => p.Object == ferry && ferry != 0 && p.Territory == WesternLaNoscea);
            if (shore == null) return StepRules.NoEnemiesFound();
            if (StepRules.Pick(q, s, memory, o => o.Kind == StepObjectKind.Npc && o.BaseId == ferry) is { } boat)
                return StepRules.Talk(boat, L("the step's marked target")) with { Marked = true };
            if (memory.Looked.Contains(shore.Level)) return StepRules.NoEnemiesFound();
            return new(StepKind.Go, L("the marked spot")) { Territory = shore.Territory, Spot = shore.Position, Level = shore.Level, Within = 6 };
        }

        if (FindSite(q, s, memory) is { } next) return next;

        // The player was asked to walk to the last sentry. Allow the talk on resuming, never another trip.
        if (memory.ResumeSentry != 0 && !s.Flying
            && sites.Any(site => site.Npc == memory.ResumeSentry && !s.SlotComplete(site.Slot))
            && StepRules.Pick(q, s, memory, o => o.Kind == StepObjectKind.Npc && o.BaseId == memory.ResumeSentry
                && StepPlan.InHorizontalRange(s.Player, o.Position, StepRules.TalkWithin)
                && Math.Abs(s.Player.Y - o.Position.Y) <= 3f) is { } sentry)
        {
            var talk = StepRules.Talk(sentry, L("the step's marked target"));
            if (LocalSearch(talk, s)) return talk with { Marked = true, MayStepCloser = false };
        }
        return StepRules.NoEnemiesFound();
    }

    // A marked sentry can appear after a visit. A checked spot can still offer a talk.
    private StepPlan? FindSite(QuestScript q, StepSnapshot s, StepMemory memory)
    {
        var island = q.Quest == Shadow;
        var remaining = sites.Where(site => !memory.RefusedSites.Contains(site.Spot.Level)
            && !s.SlotComplete(site.Slot)).ToList();
        if (!island && StepRules.Pick(q, s, memory, o => o.Kind == StepObjectKind.Npc && remaining.Any(site => site.Npc == o.BaseId)) is { } npc)
            return StepRules.Talk(npc, L("the step's marked target")) with { Marked = true };

        var next = remaining.Where(site => !memory.Looked.Contains(site.Spot.Level))
            .MinBy(site => Vector3.DistanceSquared(s.Player, site.Spot.Position));
        if (next == null) return null;
        return new(StepKind.Go, L("where the quest's enemies appear"))
        {
            Territory = next.Spot.Territory, Spot = next.Spot.Position, Level = next.Spot.Level,
            Within = island ? 2f : EnemyRules.SpawnWithin, OnFoot = island, ExactSite = true,
        };
    }
}
