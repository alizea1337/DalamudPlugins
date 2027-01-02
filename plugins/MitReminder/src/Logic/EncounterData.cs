namespace MitReminder.Logic;

internal sealed record Hit(string Id, string Phase, int AtMs, string Name, string Kind, string DamageType,
    string Area, uint ActionId, uint DataId, int SourceLine, string? Branch = null, bool Uncertain = false,
    uint[]? Variants = null, bool SyncEffect = false);

// Reference data stays private to the plugin. Each group gets a fresh editable copy.
internal sealed record EncounterData(string Fight, string Source, Phase[] Phases, Hit[] Hits,
    string[][]? BranchGroups = null, string TimelineVersion = "7.58h1 · 2")
{
    private static readonly Dictionary<string, EncounterData> Catalogue =
        Encounter.All.ToDictionary(f => f.Code, f => DataFiles.Read<EncounterData>(f.Code));

    public static EncounterData For(string fight) => Catalogue[fight];

    // Only the bundled timeline defines independent choices. Custom branch labels retain their
    // original meaning as mutually exclusive alternatives within a phase.
    private readonly Dictionary<string, string> choices = (BranchGroups ?? [])
        .SelectMany(group => group.Select(branch => (Branch: branch, Choice: group[0])))
        .Concat(Phases.SelectMany(Casts).Where(a => a.Variant != null).Select(a => (Branch: a.Id, Choice: a.Variant!)))
        .ToDictionary(item => item.Branch, item => item.Choice);

    public string Choice(string branch) => choices.GetValueOrDefault(branch, "");

    public bool UsesOrigin(Plan plan, string phase)
    {
        var stated = plan.PhaseStarts?.GetValueOrDefault(phase);
        if (phase == "P1" && stated == null)
            return true;
        foreach (var known in Phases)
            if (known.Id == phase)
                return known.Origin == stated;
        return false;
    }

    public bool CanBind(Planned row, uint actorBaseId) =>
        !NeedsEnemy(row) || actorBaseId != 0 && DamageSource(row) == actorBaseId;

    public bool HasTarget(Planned row) => !NeedsEnemy(row) || DamageSource(row) != 0;

    private static bool NeedsEnemy(Planned row) => row.Skill?.Target is "enemy" or "nearbyEnemies";

    private uint DamageSource(Planned row)
    {
        var first = DamageSource(row.Hit);
        foreach (var hit in row.LinkedHits)
            if (DamageSource(hit) != first)
                return 0;
        return first;
    }

    private uint DamageSource(Mechanic hit)
    {
        Hit? match = null;
        foreach (var source in Hits)
        {
            if (source.Phase != hit.Phase || source.AtMs != hit.AtMs || source.Kind != hit.Kind ||
                (source.Id != hit.Id && source.Name != hit.Name))
                continue;
            if (match != null || source.Uncertain || source.DataId == 0 || source.Branch != null)
                return 0;
            match = source;
        }
        return match?.DataId ?? 0;
    }

    public Plan Template()
    {
        var events = Hits.Select(h => new Mechanic(h.Id, h.Phase, h.AtMs, h.Name, h.Kind, h.DamageType, h.Area, h.Branch));
        // Alternative IDs for the same cast share a marker. Keep all signals in the live clock.
        var markers = Phases.SelectMany(p => Casts(p).SelectMany(a => Markers(p.Id, a)));

        return new Plan("MitReminder", 1, Fight, Fight + " · Group plan",
            events.Concat(markers).OrderBy(e => int.Parse(e.Phase.AsSpan(1))).ThenBy(e => e.AtMs).ToList(),
            [], [], TimelineVersion, Phases.ToDictionary(p => p.Id, p => p.Origin));
    }

    // Keep distinct paired casts (DSR). A second actor casting the same named action (M10S)
    // contributes only one editable marker.
    private static IEnumerable<Anchor> Casts(Phase phase) => phase.Anchors
        .Where(a => !a.Secondary || !phase.Anchors.Any(b => !b.Secondary && b.AtMs == a.AtMs && b.Name == a.Name))
        .DistinctBy(a => (a.Variant ?? a.Id, a.AtMs, a.Name));

    private static IEnumerable<Mechanic> Markers(string phase, Anchor a)
    {
        string? branch = a.Variant == null ? null : a.Id;
        yield return new(a.Id, phase, a.AtMs, a.Name + " · Cast", "cast", "none", "none", branch);
        if (a.EndMs is int end)
            yield return new(a.Id + "-end", phase, end, a.Name + " · End", "cast", "none", "none", branch);
    }
}
