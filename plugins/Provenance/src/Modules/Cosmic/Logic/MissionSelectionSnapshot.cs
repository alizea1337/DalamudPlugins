using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Cosmic.Logic;

internal sealed record MissionSelectionRow(CosmicMission Mission, MissionStanding Standing, int BestStage, string? Badge, bool FlagsKnown)
{
    public bool Full => Standing == MissionStanding.DoneInFull;
    public bool? KnownFull => Mission.Mastery || FlagsKnown ? Full : null;
}

/// <summary>One framework-thread reading for the selector. Drawing uses the same rows for the totals, ticks and badges.</summary>
internal sealed class MissionSelectionSnapshot(ulong character, uint territory, int planetSetting, Planet planet, bool flagsKnown,
    Dictionary<uint, MissionSelectionRow[]> jobs)
{
    public int PlanetSetting { get; } = planetSetting;
    public Planet Planet { get; } = planet;
    public bool FlagsKnown { get; } = flagsKnown;

    public bool Matches(ulong owner, uint place, int planetSetting, bool known)
        => character == owner && territory == place && PlanetSetting == planetSetting && FlagsKnown == known;

    public IReadOnlyList<MissionSelectionRow> For(uint job) => jobs.GetValueOrDefault(job) ?? Array.Empty<MissionSelectionRow>();

    public static MissionSelectionSnapshot Capture(ulong character, uint territory, int planetSetting, Planet planet, bool flagsKnown,
        IEnumerable<CosmicMission> missions, Func<uint, (bool Completed, bool Golded)> flags, Func<uint, MissionRecord?> record)
    {
        MissionSelectionRow Read(CosmicMission m)
        {
            var (complete, gold) = flagsKnown ? flags(m.Id) : default;
            var saved = m.Mastery ? record(m.Id) : null;
            var stage = saved?.BestMasteryStage ?? 0;
            var unread = saved?.MasteryScoreUnread == true;
            var standing = MissionSelection.StandingOf(m, complete, gold, stage, unread);
            return new(m, standing, stage, MissionSelection.Badge(m, standing, stage, unread), flagsKnown);
        }

        var jobs = missions.Where(m => m.Planet == planet && MissionSelection.Listable(m)).GroupBy(m => m.ClassJob)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.Rank).ThenBy(m => m.Id).Select(Read).ToArray());
        return new(character, territory, planetSetting, planet, flagsKnown, jobs);
    }
}
