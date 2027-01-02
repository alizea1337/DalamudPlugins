using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Logbook.Logic;

public enum GatheringLogJobs { Both, Miner, Botanist }

/// <summary>A notebook discovery and the item to select at its node. A sublime discovery uses its prime item's slot.</summary>
internal sealed record GatheringDiscovery(uint Id, uint ItemId, int Level, string Name, uint NodeItemId, uint QuestId,
    int Perception, bool Collectable);

internal sealed class GatheringBook
{
    private readonly Dictionary<uint, GatheringDiscovery> discoveries = new();
    public IReadOnlyList<LogEntry> Entries { get; }
    public GatheringDiscovery this[uint id] => discoveries[id];

    public IReadOnlyList<LogEntry> ForJobs(GatheringLogJobs jobs)
    {
        var job = jobs switch { GatheringLogJobs.Miner => 16u, GatheringLogJobs.Botanist => 17u, _ => 0u };
        if (job == 0) return Entries;
        // A shared discovery has one credit bit. Keep its ID but let the survey consider only the chosen job.
        return Entries.Where(e => e.JobId == job || e.OtherJobId == job)
            .Select(e => e.OtherJobId == 0 ? e : e with { JobId = job, OtherJobId = 0 }).ToArray();
    }

    public GatheringBook(IEnumerable<(uint Page, uint SpecialJob, GatheringDiscovery Discovery)> slots)
    {
        var entries = new List<LogEntry>();
        var index = new Dictionary<uint, int>();
        foreach (var (page, specialJob, d) in slots)
        {
            // Ordinary notebook divisions have 40 pages per gathering method. Special pages name their job.
            var job = specialJob is 16 or 17 ? specialJob : page < 80 ? 16u : page < 160 ? 17u : 0;
            // The separate 10,000 series contains supplemental listings. The client stores no discovery bits for them.
            if (job == 0 || d.Id is 0 or >= 10_000 || d.ItemId == 0) continue;
            if (index.TryGetValue(d.Id, out var i))
            {
                var previous = entries[i];
                if (previous.JobId != job && previous.OtherJobId == 0) entries[i] = previous with { OtherJobId = job };
                continue;
            }
            index.Add(d.Id, entries.Count);
            entries.Add(new LogEntry(d.Id, d.ItemId, job, d.Level, d.Name));
            discoveries.TryAdd(d.Id, d);
        }
        Entries = entries;
    }
}
