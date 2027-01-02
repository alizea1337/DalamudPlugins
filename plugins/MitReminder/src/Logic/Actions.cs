using System.Text.Json;

namespace MitReminder.Logic;

internal sealed record Trait(int Level, int? DurationMs = null, int? RecastMs = null, int? Charges = null);

internal sealed record Skill(
    uint Id, string Name, string De, string Jobs, int MinLevel, int MaxLevel, string Target, string Effect,
    string Mode, int CastMs, int RecastMs, int DurationMs, int Charges, int CdGroup, bool Direct,
    string? Conflict = null, uint? AdjustedFrom = null, bool OneHitOnly = false,
    string? Cost = null, string? Requires = null, bool MagicOnly = false, Trait[]? Traits = null, uint StatusId = 0,
    int SpellRecastMs = 0)
{
    // Group 58 is the shared spell recast. Some spells also have a longer personal cooldown.
    public int GlobalRecastMs => CdGroup == 58 ? RecastMs : SpellRecastMs;
    public bool PlanningOnly => Mode == "review";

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

    // Keep profile order, game IDs and the Fake Melee defaults together.
    private sealed record JobInfo(uint Id, string Code, string? Party = null, bool Ranged = false);
    private static readonly JobInfo[] Jobs =
    [
        new(19, "PLD", "Reprisal"), new(21, "WAR", "Reprisal"), new(32, "DRK", "Reprisal"), new(37, "GNB", "Reprisal"),
        new(24, "WHM"), new(28, "SCH"), new(33, "AST"), new(40, "SGE"),
        new(20, "MNK", "Feint"), new(22, "DRG", "Feint"), new(30, "NIN", "Feint"),
        new(34, "SAM", "Feint"), new(39, "RPR", "Feint"), new(41, "VPR", "Feint"),
        new(23, "BRD", "Troubadour", true), new(31, "MCH", "Tactician", true), new(38, "DNC", "Shield Samba", true),
        new(25, "BLM", "Addle", true), new(27, "SMN", "Addle", true), new(35, "RDM", "Addle", true), new(42, "PCT", "Addle", true)
    ];
    private static readonly Dictionary<uint, string> ById = Jobs.ToDictionary(j => j.Id, j => j.Code);
    private static readonly Dictionary<string, JobInfo> ByCode = Jobs.ToDictionary(j => j.Code);
    public static readonly string[] JobCodes = Array.ConvertAll(Jobs, j => j.Code);

    public static string? Job(uint id) => ById.GetValueOrDefault(id);
    public static bool IsRanged(string? job) => job != null && ByCode.GetValueOrDefault(job)?.Ranged == true;
    public static string? PartyMitigation(string? job) => job == null ? null : ByCode.GetValueOrDefault(job)?.Party;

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
