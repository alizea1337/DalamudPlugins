namespace MitReminder.Logic;

internal sealed record Hit(string Id, string Phase, int AtMs, string Name, string Kind, string DamageType,
    string Area, uint ActionId, uint DataId, int SourceLine, string? Branch = null, bool Uncertain = false);

// Reference data stays private to the plugin. Each group gets a fresh editable copy.
internal sealed record EncounterData(string Fight, string Source, Phase[] Phases, Hit[] Hits)
{
    private static readonly Dictionary<string, EncounterData> Catalogue =
        Encounter.All.ToDictionary(f => f.Code, f => DataFiles.Read<EncounterData>(f.Code));

    public static EncounterData For(string fight) => Catalogue[fight];

    public Plan Template()
    {
        var events = Hits.Select(h => new Mechanic(h.Id, h.Phase, h.AtMs, h.Name, h.Kind, h.DamageType, h.Area, h.Branch));
        var markers = Phases.SelectMany(p => p.Anchors.Select(a =>
            new Mechanic(a.Id, p.Id, a.AtMs, a.Name + " · Cast", "cast", "none", "none",
                a.Variant == null ? null : a.Id)));

        return new Plan("MitReminder", 1, Fight, Fight + " · Group plan",
            events.Concat(markers).OrderBy(e => int.Parse(e.Phase.AsSpan(1))).ThenBy(e => e.AtMs).ToList(),
            [], [], "7.58h1 · 1", Phases.ToDictionary(p => p.Id, p => p.Origin));
    }
}
