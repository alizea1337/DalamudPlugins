using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.SavedPlaces;
using Provenance.Core.Workers.Gathering;
using Provenance.Modules.Logbook.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Game;

/// <summary>One framework-thread survey. Entries share the same gear, travel origins and node distances.</summary>
internal sealed class GatheringSurvey
{
    private readonly CoreContext core;
    private readonly GameCatalog catalog;
    private readonly uint here = Services.ClientState.TerritoryType;
    private readonly uint currentJob = GameState.CurrentJob;
    private readonly Vector3 player = Services.Objects.LocalPlayer!.Position;
    private readonly List<Teleporter.Destination> destinations = Teleporter.Unlocked();
    private readonly Dictionary<uint, (int Level, bool Ready, int? Perception)> jobs = new();
    private readonly Dictionary<uint, bool> tomes = new();
    private readonly Dictionary<uint, bool> quests = new();
    private readonly Dictionary<uint, (Vector3[] Landings, Trip Before)?> zones = new();
    private readonly IReadOnlyDictionary<uint, HashSet<uint>> failed;
    private readonly TimedNodeWindows windows;
    private readonly Dictionary<uint, GatheringSite?> sites = new();

    /// <param name="failed">The node groups that failed for an entry (its id): tried again only when there is no other.</param>
    public GatheringSurvey(CoreContext core, GameCatalog catalog, IReadOnlyDictionary<uint, HashSet<uint>> failed, TimedNodeWindows windows)
    {
        this.core = core;
        this.catalog = catalog;
        this.failed = failed;
        this.windows = windows;
        windows.SetCharacter(Services.PlayerState.ContentId, Services.Objects.LocalPlayer!.CurrentWorld.RowId);
    }

    public (LogOpportunity Opportunity, GatheringSite? Site) Inspect(LogEntry entry, DateTimeOffset now)
    {
        var discovery = catalog.Part<GatheringBook>()[entry.Id];
        if (discovery.Collectable && !QuestDone(67631)) return Block(L("Unlock collectables through Inscrutable Tastes."));
        if (discovery.QuestId != 0 && !QuestDone(discovery.QuestId))
        {
            var name = Services.Data.GetExcelSheet<Quest>().GetRowOrDefault(discovery.QuestId)?.Name.ExtractText();
            var quest = name ?? L("the gathering quest");
            return Block(L($"Complete {quest} to gather this item."));
        }
        if (Items.IsCrystal(entry.ItemId) && GameState.BagCount(entry.ItemId, false) >= 9999)
            return Block(L("Make room in your crystal inventory."));

        var first = InspectJob(entry.Id, discovery, entry.JobId, now);
        if (entry.OtherJobId == 0) return first;
        var other = InspectJob(entry.Id, discovery, entry.OtherJobId, now);
        if (first.Site == null) return other.Site == null && first.Opportunity.Blocked != other.Opportunity.Blocked
            ? Block($"{first.Opportunity.Blocked} {other.Opportunity.Blocked}") : other;
        if (other.Site == null) return first;
        // As within a job: a place that failed for this entry comes last.
        var tried = failed.GetValueOrDefault(entry.Id);
        var a = (tried?.Contains(first.Site.Value.BaseId), first.Opportunity.OpensAt ?? now, first.Site.Value.TravelSeconds);
        var b = (tried?.Contains(other.Site.Value.BaseId), other.Opportunity.OpensAt ?? now, other.Site.Value.TravelSeconds);
        var best = a.CompareTo(b) <= 0 ? first : other;
        // Both jobs have a reachable source. Choose the shorter trip, but let a less flexible entry go first.
        return (best.Opportunity with { TravelCost = best.Site!.Value.RankCost(currentJob, otherSites: true) }, best.Site);
    }

    private (LogOpportunity Opportunity, GatheringSite? Site) InspectJob(uint entry, GatheringDiscovery discovery, uint jobId, DateTimeOffset now)
    {
        var job = Job(jobId);
        if (job.Level < discovery.Level) return Block(L($"Requires {ClassJobs.Abbreviation(jobId)} level {discovery.Level}."));
        if (!job.Ready) return Block(L($"Save a gearset for {ClassJobs.Abbreviation(jobId)}."));
        if (discovery.Perception > job.Perception) return Block(L($"Requires {discovery.Perception} Perception on {ClassJobs.Abbreviation(jobId)}."));
        uint missingTome = 0;
        var level = int.MaxValue;
        var anyUnlocked = false;
        var needsHomeWorld = false;
        var options = new List<GatheringSite>();
        foreach (var point in catalog.GatherPoints(discovery.NodeItemId))
        {
            if (point.ClassJobId != jobId) continue;
            level = Math.Min(level, point.Level);
            if (job.Level < point.Level) continue;
            if (point.Tome != 0 && !TomeRead(point.Tome)) { missingTome = point.Tome; continue; }
            if (!Gatherer.OnGatheringWorld(point)) { needsHomeWorld = true; continue; }
            anyUnlocked = true;
            if (Site(point) is { } site) options.Add(point.Hidden ? site with { Point = 0 } : site);
        }
        if (GatheringRoute.Pick(options, now, failed.GetValueOrDefault(entry), windows) is { } pick)
        {
            var otherSites = options.Any(s => s.BaseId != pick.Site.BaseId || s.Territory != pick.Site.Territory);
            return (new LogOpportunity(pick.Site.RankCost(currentJob, otherSites), pick.OpensAt, DepartsAt: pick.DepartsAt,
                ArrivesAt: now.AddSeconds(pick.Site.TravelSeconds), ClosesAt: pick.ClosesAt,
                Land: pick.Site.Stop(discovery, here, currentJob)), pick.Site);
        }
        if (level != int.MaxValue && job.Level < level) return Block(L($"Requires {ClassJobs.Abbreviation(jobId)} level {level}."));
        if (!anyUnlocked && needsHomeWorld) return Block(L("Return to your Home World to gather at timed nodes."));
        if (!anyUnlocked && missingTome != 0) return Block(L($"Read {catalog.ItemName(missingTome)}."));
        return Block(L("No reachable gathering point with a known position and opening time."));
    }

    private static (LogOpportunity, GatheringSite?) Block(string reason) => (new LogOpportunity(Blocked: reason), null);

    private bool QuestDone(uint id) => quests.TryGetValue(id, out var done) ? done : quests[id] = QuestManager.IsQuestComplete(id);

    private bool TomeRead(uint item) => tomes.TryGetValue(item, out var read) ? read : tomes[item] = ItemUnlocks.IsLearned(item);

    private (int Level, bool Ready, int? Perception) Job(uint job)
    {
        if (jobs.TryGetValue(job, out var cached)) return cached;
        var equipped = currentJob == job;
        int? perception = equipped ? GameState.LiveStats(Discipline.Land)[1]
            : core.Plans.Profile?.Job(job) is { Source: StatSource.Measured or StatSource.GearAndBase, Stats.Length: >= 2 } j ? j.Stats[1] : null;
        return jobs[job] = (PlanService.JobLevel(job), equipped || GameState.BestGearset(job) >= 0, perception);
    }

    private GatheringSite? Site(GatherPoint point)
    {
        if (sites.TryGetValue(point.PointId, out var cached)) return cached;
        GatheringSite? best = null;
        if (Origin(point.TerritoryId) is { } origin)
        {
            foreach (var position in catalog.Gather.Positions(point.PointId))
            {
                var walk = origin.Landings.Length == 0 ? 35f : origin.Landings.Min(p => Vector3.Distance(p, position));
                var seconds = TripTime.Seconds(origin.Before with { WalkYalms = origin.Before.WalkYalms + walk });
                if (best == null || seconds < best.Value.TravelSeconds)
                    best = new GatheringSite(point.BaseId, point.TerritoryId, position, seconds, point.Timed, point.Mask, point.ClassJobId, point.PointId);
            }
        }
        return sites[point.PointId] = best;
    }

    /// <summary>Where a trip into the zone comes out, and what it takes until then; null when nothing leads there (<see cref="Teleporter.WayInto"/>).</summary>
    private (Vector3[] Landings, Trip Before)? Origin(uint zone)
    {
        if (zones.TryGetValue(zone, out var known)) return known;
        if (zone == here) return zones[zone] = ([player], default);
        var direct = destinations.Where(d => d.TerritoryId == zone && d.Estate == null).ToList();
        if (direct.Count > 0) return zones[zone] = (direct.Select(d => Teleporter.Position(d.AetheryteId)).OfType<Vector3>().ToArray(), new Trip(Teleport: true));
        if (Teleporter.AethernetRoute(zone) is { } route)
            return zones[zone] = (Teleporter.Position(route.Shard) is { } pos ? [pos] : [], new Trip(Teleport: true, Aethernet: true));
        // No aetheryte of its own (the Dravanian Hinterlands): across a zone line, as the gatherer goes.
        if (Teleporter.WayInto(zone, fromHere: true, unlocked: destinations).Border is not { } border) return zones[zone] = null;
        var (landings, before) = Origin(border.Start) ?? ([], new Trip(Teleport: true));
        var walk = landings.Length == 0 ? border.YalmsFrom(null) : landings.Min(p => border.YalmsFrom(p));
        return zones[zone] = ([border.Lines[^1].Arrival], before with { WalkYalms = before.WalkYalms + walk });
    }
}
