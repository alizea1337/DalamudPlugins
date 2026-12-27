using System.Text.Json;

namespace MitReminder.Logic;

internal sealed record Trait(int Level, int? DurationMs = null, int? RecastMs = null, int? Charges = null);

internal sealed record Skill(
    uint Id, string Name, string De, string Jobs, int MinLevel, int MaxLevel, string Target, string Effect,
    string Mode, int CastMs, int RecastMs, int DurationMs, int Charges, int CdGroup, bool Direct,
    string? Conflict = null, uint? AdjustedFrom = null, bool OneHitOnly = false,
    string? Cost = null, string? Requires = null, bool MagicOnly = false, Trait[]? Traits = null)
{
    public bool Available(string job, int level) =>
        level >= MinLevel && level <= MaxLevel && job.Length == 3 && Jobs.Contains(job, StringComparison.Ordinal);

    public bool ValidTarget(Assignment use) => Target switch
    {
        "ally" => use.Target != null,
        "other" => use.Target != null && use.Target != use.Slot,
        _ => use.Target == null
    };

    public Skill At(int level)
    {
        if (Traits == null)
            return this;
        var skill = this;
        foreach (var t in Traits)
            if (t.Level <= level)
                skill = skill with
                {
                    DurationMs = t.DurationMs ?? skill.DurationMs,
                    RecastMs = t.RecastMs ?? skill.RecastMs,
                    Charges = t.Charges ?? skill.Charges
                };
        return skill;
    }
}

internal static class Actions
{
    public static readonly Skill[] All = DataFiles.Read<Skill[]>("actions");

    public static Skill? Find(string name, int level)
    {
        foreach (var skill in All)
            if (skill.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || skill.De.Equals(name, StringComparison.OrdinalIgnoreCase))
                return skill.At(level);
        return null;
    }
}

internal static class DataFiles
{
    public static T Read<T>(string name)
    {
        using var stream = typeof(DataFiles).Assembly.GetManifestResourceStream($"MitReminder.Data.{name}.json")
            ?? throw new InvalidDataException($"Missing bundled data for {name}.");
        return JsonSerializer.Deserialize<T>(stream, Exchange.Options)
            ?? throw new InvalidDataException($"Empty bundled data for {name}.");
    }
}
