using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;

namespace MitReminder.Logic;

internal static class PlanRules
{
    public static readonly string[] Jobs =
    [
        "PLD", "WAR", "DRK", "GNB", "WHM", "SCH", "AST", "SGE", "MNK", "DRG", "NIN",
        "SAM", "RPR", "VPR", "BRD", "MCH", "DNC", "BLM", "SMN", "RDM", "PCT"
    ];
    public static readonly string[] Kinds =
        ["cast", "raidwide", "tankbuster", "conditional-tankbuster", "stack", "spread", "other", "custom", "preparation"];
    public static readonly string[] DamageTypes = ["magical", "physical", "mixed", "untyped", "unknown", "none"];
    public static readonly string[] Areas = ["aoe", "single", "unknown", "none"];

    public static void Check(Plan plan)
    {
        Require(plan.Format == "MitReminder" && plan.Version == 1, "Expected MitReminder version 1.");
        Require(Encounter.Find(plan.Fight) != null, "Unknown duty.");
        Require(Label(plan.Profile) && (plan.TimelineVersion == null || Label(plan.TimelineVersion)), "Invalid profile or timeline name.");
        Require(plan.Events.Count <= 1024 && plan.Uses.Count <= 2048 && plan.Review.Count <= 1024, "Too many rows.");
        Require(plan.Events.Count + plan.Review.Count != 0, "Add an event or a question first.");
        if (plan.Jobs != null)
            foreach (var (slot, job) in plan.Jobs)
                Require(Visit.Slots.Contains(slot) && Jobs.Contains(job), "Unknown position or job.");
        if (plan.PhaseStarts != null)
        {
            Require(plan.PhaseStarts.Count > 0, "Remove the empty phase list.");
            foreach (var (phase, start) in plan.PhaseStarts)
                Require(Phase(phase) && Label(start), "Invalid phase or phase origin.");
        }

        var events = new Dictionary<string, Mechanic>();
        foreach (var hit in plan.Events)
        {
            Require(Id(hit.Id) && events.TryAdd(hit.Id, hit), "Invalid or repeated event ID.");
            Require(Phase(hit.Phase) && (hit.Phase == "P1" || plan.PhaseStarts?.ContainsKey(hit.Phase) == true),
                "Provide the origin of each phase after P1.");
            Require(hit.Branch == null || Id(hit.Branch), "Invalid branch.");
            Require(Label(hit.Name) && hit.AtMs is >= 0 and <= 3600000, "Invalid event name or time.");
            Require(Kinds.Contains(hit.Kind) && (hit.Area == null || Areas.Contains(hit.Area)) &&
                (hit.DamageType == null || DamageTypes.Contains(hit.DamageType)), "Unknown event type, damage or area.");
            if (hit.Kind is "cast" or "preparation")
                Require(hit.DamageType is null or "none" && hit.Area is null or "none", "A marker does not deal damage.");
            if (hit.Kind == "preparation")
                Require(hit.AtMs == 0, "Set preparation to the start of the pull.");
            if (hit.Kind == "raidwide")
                Require(hit.Area is null or "aoe", "A raidwide is an AoE.");
        }

        var presses = new HashSet<(string Phase, string? Branch, string Slot, string Action, int Time)>();
        foreach (var use in plan.Uses)
        {
            CheckRow(events, use.Event, use.Slot, use.Action, use.Target, use.OffsetMs, use.Covers);
            var skill = Actions.Find(use.Action, Encounter.Find(plan.Fight)!.Level);
            Require(skill == null || skill.ValidTarget(use), "Invalid party target. Keep uncertain targets in review.");
            var hit = events[use.Event];
            Require(presses.Add((hit.Phase, hit.Branch, use.Slot, skill?.Name ?? use.Action.ToUpperInvariant(), hit.AtMs + use.OffsetMs)),
                "Use one assignment and link additional hits to it.");
        }

        foreach (var question in plan.Review)
        {
            Require(Label(question.Ref) && Label(question.Reason, 320), "Invalid review reference or reason.");
            CheckRow(events, question.Event, question.Slot, question.Action, question.Target, question.OffsetMs, question.Covers);
        }
    }

    private static void CheckRow(Dictionary<string, Mechanic> events, string? id, string? slot, string? action,
        string? target, int? offset, string[]? covers)
    {
        Require((slot == null || Visit.Slots.Contains(slot)) && (target == null || Visit.Slots.Contains(target)),
            "Invalid position or target.");
        Require(offset is null or >= -60000 and <= 0, "Use an offset between −60,000 and 0 ms.");
        Require(action == null || (Label(action) && Regex.IsMatch(action, @"\A[A-Za-z][A-Za-z0-9 .'-]*\z")),
            "Use the English action name.");
        Require(id == null || events.ContainsKey(id), "Missing event.");
        if (covers == null)
            return;

        Require(id != null && covers.Length is >= 1 and <= 64, "Link additional hits to a primary event.");
        var first = events[id];
        var seen = new HashSet<string> { id };
        foreach (var other in covers)
            Require(seen.Add(other) && events.TryGetValue(other, out var hit) && CanCover(first, hit),
                "Link distinct hits on the same path at or after the first event.");
    }

    public static bool CanCover(Mechanic first, Mechanic hit) =>
        first.Id != hit.Id && hit.Phase == first.Phase && hit.Branch == first.Branch &&
        hit.AtMs >= first.AtMs && hit.Kind is not ("cast" or "preparation");

    private static bool Id(string text) => text.Length <= 64 && Regex.IsMatch(text, @"\A[a-z][a-z0-9_-]*\z");
    private static bool Phase(string text) => Regex.IsMatch(text, @"\AP[1-9][0-9]?\z");
    private static bool Label(string text, int limit = 120) =>
        !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl) && text.EnumerateRunes().Count() <= limit;

    private static void Require([DoesNotReturnIf(false)] bool valid, string message)
    {
        if (!valid)
            throw new InvalidDataException(message);
    }
}
