using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Quests;

/// <summary>Search sites for the Sahagin dailies whose journal circles are below the walkable ground.</summary>
internal sealed class SahaginSearch
{
    private const uint Salvation = 65536 + 1383, Shadow = 65536 + 1398;
    private const uint WesternLaNoscea = 138, Sentry = 767, EventRange = 5_000_000;
    // Both searches are above the sea. The zone's map includes a submerged floor at Y -42.20, even on walking queries.
    private const float DryFloor = -42.1f;
    private const float IslandRadius = 100f, ShoreReach = 1f;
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
            && (q.Quest != Shadow || search.ferry != 0 || search.NearSites(s)) ? search : null;

    internal static HashSet<uint> SubmergedAreas(QuestScript q, StepSnapshot s)
        => s.Markers.Where(k => k.IsArea).Select(StepRules.MarkerKey)
            .Concat(q.TodosAt(1).SelectMany(t => t.Spots).Where(p => p.Area).Select(p => p.Level)).ToHashSet();

    // A site may be on a different island from the player. Its floor must not depend on the trip's start.
    internal static float TripFloor(Vector3 row, ref float? cached, INavMaps maps)
        => TripFloor(row, ref cached, (p, across, rise) => maps.Nearest(p, across, rise));

    internal static float TripFloor(Vector3 row, ref float? cached, Func<Vector3, float, float, NavAnswer<Vector3?>> nearest)
    {
        if (cached is { } height) return height;
        var pending = false;
        var floor = FloorHeight(row, (p, across, rise) =>
        {
            var answer = nearest(p, across, rise);
            pending |= answer.Status == NavStatus.NotReady;
            return answer.Value;
        }) ?? row.Y;
        if (!pending) cached = floor;
        return floor;
    }

    internal static float? FloorHeight(Vector3 row, Func<Vector3, float, float, Vector3?> nearest)
    {
        const float reach = 6f;
        var floor = nearest(row, 1f, reach);
        if (floor is { Y: < DryFloor })
        {
            // The nearest point was under water. Narrow the dry column down to the first floor above it.
            var top = row.Y + reach;
            while (top > DryFloor)
            {
                var half = (top - DryFloor) / 2;
                if (nearest(row with { Y = DryFloor + half }, 1f, half) is not { Y: >= DryFloor } dry) break;
                floor = dry;
                if (dry.Y <= row.Y || dry.Y >= top - 0.01f) break;
                top = dry.Y;
            }
        }
        return floor is { Y: >= DryFloor } p && Math.Abs(p.Y - row.Y) <= reach ? p.Y : null;
    }

    internal static Vector3 ShoreGoal(Vector3 player, Vector3 land,
        Func<Vector3, float, float, NavAnswer<Vector3?>> nearest, Action<string>? log = null)
    {
        var across = Math.Min(IslandRadius, Vector3.Distance(player, land));
        if (Search(across, out var wide) is { } shore) return shore;
        // A missing distant tile can hold up the whole box even when the beach is already mapped.
        var nearby = Math.Min(12f, across / 2);
        if (Search(nearby, out var local) is { } close) return close;
        log?.Invoke($"shore fallback to trigger (box {across:0.0} {wide}, box {nearby:0.0} {local})");
        return land;

        Vector3? Search(float halfXz, out string reason)
        {
            reason = "no floor";
            // Look for a beach before widening upwards to a higher bank. A cliff can hide the beach.
            foreach (var rise in new[] { 1.5f, 3f })
            {
                var from = player with { Y = DryFloor + rise };
                var answer = nearest(from, halfXz, rise);
                // At the water's edge travel may stop immediately. Aim a few yalms farther inland.
                if (answer is { IsReady: true, Value: { Y: >= DryFloor } edge } && AtShoreGoal(player, edge) && across > 3f)
                    answer = nearest(Vector3.Lerp(from, land with { Y = from.Y }, 3f / across), halfXz, rise);
                if (!answer.IsReady)
                {
                    reason = answer.Status == NavStatus.NotReady ? "tiles not ready" : $"map status {(int)answer.Status}";
                    break;
                }
                if (answer.Value is not { } at) continue;
                if (at.Y < DryFloor) reason = "water floor";
                else if (AtShoreGoal(player, at)) reason = "already in reach";
                else if (!StepPlan.InHorizontalRange(player, at, across) || !StepPlan.InHorizontalRange(land, at, IslandRadius))
                    reason = "outside island search";
                else return at;
            }
            return null;
        }
    }

    private static bool AtShoreGoal(Vector3 player, Vector3 point)
        => StepPlan.WithinTravelRange(player, point, ShoreReach, StepKind.Go, exactTarget: true);

    private Site? SiteFor(StepPlan? plan) => plan switch
    {
        { Kind: StepKind.Go } => sites.Find(site => site.Spot.Level == plan.Level),
        { Kind: StepKind.Talk, Target: { } npc } => sites.Find(site => site.Npc != 0 && site.Npc == npc.BaseId),
        _ => null,
    };

    // The ferry and the island share a zone.
    private bool NearSites(StepSnapshot s)
        => s.Territory == WesternLaNoscea
            && sites.Any(site => StepPlan.InHorizontalRange(s.Player, site.Spot.Position, IslandRadius));

    internal bool LocalSearch(StepPlan plan, StepSnapshot s)
        => s.Sequence == 1 && !s.Swimming && SiteFor(plan) != null && NearSites(s);

    internal bool TryAnotherSite(QuestScript q, StepPlan failed, StepSnapshot s, StepMemory memory, NavFailure? failure, float? floorY = null)
    {
        // Recovery can have taken the character back to Aleport before the final refusal.
        if (failure is not { GroundRefusal: true } || s.Sequence != 1
            || s.Territory != WesternLaNoscea || SiteFor(failed) is not { } blocked
            || memory.RefusedSites.Contains(blocked.Spot.Level))
            return false;
        memory.ResumeSite = blocked.Spot;
        memory.ResumeFloor = floorY;
        if (ChooseSiteAndRecordSkip(q, s, memory) == null) return false;
        memory.Looked.Add(blocked.Spot.Level);
        if (failed.Target is { } npc) memory.Tried.Add(npc.Key);
        return true;
    }

    // The tiles may have finished building during the manual walk.
    internal static void RefreshResumeFloor(StepMemory memory, INavMaps maps, bool retry = false)
    {
        if (memory.ResumeSite is not { Object: EventRange } trigger) return;
        if (!retry)
        {
            memory.ResumeFloor = null;
            memory.ResumeFloorRetries = 3;
        }
        TripFloor(trigger.Position, ref memory.ResumeFloor, maps);
    }

    internal bool SummonsEnemy(StepPlan? plan)
        => SiteFor(plan) is { } site && (site.Npc == 0 || plan?.Kind == StepKind.Talk);

    internal void CloseCompletedTrigger(StepSnapshot s, StepMemory memory)
    {
        if (s.Sequence == 1 && memory.ResumeSite is { Object: EventRange } resume
            && sites.Any(site => site.Spot.Level == resume.Level && s.SlotComplete(site.Slot)))
            memory.CloseResumeSite();
    }

    internal StepPlan Next(QuestScript q, StepSnapshot s, StepMemory memory)
    {
        // The ferry stays marked even after the crossing.
        if (q.Quest == Shadow && !NearSites(s))
        {
            var shore = q.TodosAt(1).SelectMany(t => t.Spots)
                .FirstOrDefault(p => p.Object == ferry && ferry != 0 && p.Territory == WesternLaNoscea);
            if (shore == null) return StepRules.NoEnemiesFound();
            if (StepRules.Pick(q, s, memory, o => o.Kind == StepObjectKind.Npc && o.BaseId == ferry) is { } boat)
                return StepRules.Talk(boat, L("the step's marked target")) with { Marked = true };
            if (memory.Looked.Contains(shore.Level)) return StepRules.NoEnemiesFound();
            return new(StepKind.Go, L("the marked spot")) { Territory = shore.Territory, Spot = shore.Position, Level = shore.Level, Within = 6 };
        }

        if (q.Quest == Shadow && s.Swimming)
        {
            // Even a completed trigger identifies land. Getting out of the water visits no search site.
            var land = sites.Where(site => !AtShoreGoal(s.Player, site.Spot.Position))
                .MinBy(site => Vector3.DistanceSquared(s.Player, site.Spot.Position)) ?? sites[0];
            return new(StepKind.Go, L("the island shore"))
                { Territory = land.Spot.Territory, Spot = land.Spot.Position, Ashore = true, Within = ShoreReach };
        }

        // Walking in can set the bit and reopen other sites before the enemy appears. Wait here first.
        if (memory.ResumeSite is { Object: EventRange } spot && !s.Flying && !memory.Looked.Contains(spot.Level))
        {
            if (memory.ResumeFloor is { } y) spot = spot with { Position = spot.Position with { Y = y } };
            var trigger = Visit(spot, island: true);
            // Give pending tiles three decisions before using the row height, even if the bit is already set.
            if (memory.ResumeFloor == null && memory.ResumeFloorRetries > 0
                && StepPlan.InHorizontalRange(s.Player, spot.Position, trigger.Within))
            {
                --memory.ResumeFloorRetries;
                return new(StepKind.Wait, "busy");
            }
            if (trigger.AtSite(s.Player)) return trigger;
        }

        if (ChooseSiteAndRecordSkip(q, s, memory) is { } next) return next;

        // The last sentry is for the player to reach. Only talk from where the player stopped.
        if (memory.ResumeSite is { Object: Sentry } saved && !s.Flying && !s.Swimming
            && sites.Find(site => site.Spot.Level == saved.Level && !s.SlotComplete(site.Slot)) is { } last
            && StepRules.Pick(q, s, memory, o => o.Kind == StepObjectKind.Npc && o.BaseId == last.Npc
                && StepPlan.InHorizontalRange(s.Player, o.Position, StepRules.TalkWithin)
                && Math.Abs(s.Player.Y - o.Position.Y) <= 3f) is { } sentry)
        {
            var talk = StepRules.Talk(sentry, L("the step's marked target"));
            if (LocalSearch(talk, s)) return talk with { Marked = true, MayStepCloser = false };
        }
        return StepRules.NoEnemiesFound();
    }

    // A marked sentry can appear after a visit. A checked spot can still offer a talk.
    private StepPlan? ChooseSiteAndRecordSkip(QuestScript q, StepSnapshot s, StepMemory memory)
    {
        var island = q.Quest == Shadow;
        var remaining = sites.Where(site => site.Spot.Level != memory.ResumeSite?.Level && !memory.RefusedSites.Contains(site.Spot.Level)
            && !s.SlotComplete(site.Slot)).ToList();
        StepPlan next;
        if (!island && StepRules.Pick(q, s, memory, o => o.Kind == StepObjectKind.Npc && remaining.Any(site => site.Npc == o.BaseId)) is { } npc)
            next = StepRules.Talk(npc, L("the step's marked target")) with { Marked = true };
        else
        {
            var site = remaining.Where(site => !memory.Looked.Contains(site.Spot.Level))
                .MinBy(site => Vector3.DistanceSquared(s.Player, site.Spot.Position));
            if (site == null) return null;
            next = Visit(site.Spot, island);
        }

        // An alternative can first appear when the player resumes. Only now is the previous site skipped.
        memory.CloseResumeSite();
        return next;
    }

    private static StepPlan Visit(ScriptSpot spot, bool island)
        => new(StepKind.Go, L("where the quest's enemies appear"))
        {
            Territory = spot.Territory, Spot = spot.Position, Level = spot.Level,
            Within = island ? 2f : EnemyRules.SpawnWithin, OnFoot = island, ExactSite = true,
        };
}
