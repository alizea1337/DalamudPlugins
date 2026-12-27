namespace MitReminder.Logic;

// Only these records cross the clipboard boundary. No visit, local job, display or sync state.
internal sealed record Plan(
    string Format, int Version, string Fight, string Profile,
    List<Mechanic> Events, List<Assignment> Uses, List<Question> Review,
    string? TimelineVersion = null, Dictionary<string, string>? PhaseStarts = null,
    Dictionary<string, string>? Jobs = null);

internal sealed record Mechanic(
    string Id, string Phase, int AtMs, string Name, string Kind,
    string? DamageType = null, string? Area = null, string? Branch = null);

internal sealed record Assignment(
    string Event, string Slot, string Action, int OffsetMs,
    string? Target = null, bool? Enabled = null, string[]? Covers = null);

internal sealed record Question(
    string Ref, string Reason, string? Event = null, string? Slot = null,
    string? Action = null, int? OffsetMs = null, string? Target = null, string[]? Covers = null);
