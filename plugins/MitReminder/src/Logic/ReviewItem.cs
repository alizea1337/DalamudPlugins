namespace MitReminder.Logic;

internal enum ReviewKind { Use, Note, Optional, Loop, Meteors, LimitBreak }

internal sealed record ReviewItem(int Index, Question Question, ReviewKind Kind, Assignment Draft)
{
    public bool IsNote => Kind is not (ReviewKind.Use or ReviewKind.Meteors);
    public bool CanPlan => !IsNote || Kind == ReviewKind.Optional;

    public static ReviewItem From(Plan plan, int index)
    {
        var q = plan.Review[index];
        var kind = Classify(plan, q);
        var target = kind == ReviewKind.Meteors ? MeteorTarget(plan, q) : q.Target;
        var lb = kind == ReviewKind.LimitBreak ? TopLimitBreak.Owner(plan, q.Event == "p6-7bb6-2") : null;
        var slot = kind == ReviewKind.LimitBreak ? lb?.Slot : q.Slot;
        var action = kind == ReviewKind.LimitBreak ? lb?.Action : q.Action;
        return new(index, q, kind, new(q.Event ?? "", slot ?? "", action ?? "", q.OffsetMs ?? -3000,
            target, Covers: q.Covers));
    }

    // The distributed v1 sheets stored instructions and unresolved uses in the same list.
    // Match their source cells and event IDs, never the translated display name or free-form reason.
    private static ReviewKind Classify(Plan plan, Question q)
    {
        if (!TopLimitBreak.Applies(plan))
            return ReviewKind.Use;
        if (q is { Event: not null, Action: null, OffsetMs: null, Target: null, Covers: null } &&
            q.Ref.StartsWith("Party note · ", StringComparison.Ordinal))
            return ReviewKind.Note;
        if (q is { Target: null, Slot: "MT" or "OT" } && ShortCooldown(q.Action))
        {
            if (q.Event == "p1-7b04-4" && q.Ref == (q.Slot == "MT" ? "P1/P2!B3" : "P1/P2!C3"))
                return ReviewKind.Loop;
            if (q.Event == "p6-7fbb-1" && q.Ref is "P6!B7" or "P6!C7")
                return ReviewKind.Meteors;
        }
        if (q is { Event: "p6-7ba1-1" or "p6-7bb6-1" or "p6-7bb6-2", Ref: "P6!B2" or "P6!B9" or "P6!C10",
            Action: "Land Waker" or "Dark Force" or "Last Bastion" or "Gunmetal Soul" })
            return ReviewKind.LimitBreak;
        if (q is { OffsetMs: not null, Target: null } and (
            { Event: "p2-f-autos", Ref: "P1/P2!G12", Slot: "M1", Action: "Feint" }
            or { Event: "p2-f-autos", Ref: "P1/P2!G12", Slot: "R2", Action: "Addle" }
            or { Event: "p4-7b7f-2", Ref: "P4!J5", Slot: "R1", Action: "Tactician" }
            or { Event: "p4-7b7f-2", Ref: "P4!K5", Slot: "R2", Action: "Magick Barrier" }
            or { Event: "p5-blind-check", Ref: "P5!J12", Slot: "R1", Action: "Tactician" or "Troubadour" or "Shield Samba" }))
            return ReviewKind.Optional;
        if (q is { Event: "p2-7b34-1", Ref: "General tank!B6" or "General tank!C6", Action: "Nebula" or "Sentinel" or "Shadow Wall" or "Vengeance" }
            or { Event: "p5-blind-check", Ref: "P5!B12" or "P5!C12", Action: "Dark Missionary" or "Divine Veil" or "Heart of Light" or "Shake It Off" }
            or { Event: "p6-7baa-2" or "p6-7ba7-2", Ref: "DRK/GNB!B13" or "DRK/PLD!B13" or "WAR/DRK!C12",
                Slot: "MT" or "OT", Target: "MT" or "OT", Action: "Oblation" or "The Blackest Night" })
            return ReviewKind.Optional;
        if (q is { Event: "p2-7e6a-1", Ref: "General tank!B3" or "General tank!C3", Action: "Rampart" }
            or { Event: "p4-protean-1", Ref: "P3!B8", Action: "Shake It Off" } ||
            q.Action == null && Instruction(q))
            return ReviewKind.Note;
        return ReviewKind.Use;
    }

    private static bool Instruction(Question q) => q.Event switch
    {
        null => q.Ref is "LPDU TOP · Timing check" or "TOP · sync gaps",
        "p1-7b03-1-cast" => q.Ref == "General tank D2",
        "p2-7e6a-1" => q.Ref == "General tank · PLD image",
        "p2-autos" => q.Ref == "General tank!D5:D6",
        "p3-7b55-1" => q.Ref == "General tank!D8:D11",
        "p3-7b6f-2-cast" => q.Ref == "General tank!B6:B9",
        "p5-81ac-1" => q.Ref == "P4!B2/C4 → P5!B2" ||
            q.Ref.EndsWith("!B2:C8", StringComparison.Ordinal) || q.Ref.EndsWith("!D2:D7", StringComparison.Ordinal),
        "p5-81ad-1" => q.Ref == "GNB/PLD!D5:D8",
        "p6-7ba7-1" => q.Ref == "P6 · Oblation charges",
        "p6-7baa-1" or "p6-7baa-2" or "p6-7ba7-2" => q.Ref == "P6!C6/C9" || q.Ref.EndsWith(" · recast", StringComparison.Ordinal),
        _ => false
    };

    private static bool ShortCooldown(string? action) =>
        action is "Nascent Flash" or "Intervention" or "The Blackest Night" or "Heart of Corundum";

    // TOP tank sheet P6, row 8. A manual choice for the other tank takes precedence over
    // the R1/R2 default. A conflict with an assigned job needs the player's input.
    private static string? MeteorTarget(Plan plan, Question q)
    {
        bool caster = q.Slot == "OT";
        string other = caster ? "MT" : "OT";
        bool Taken(string slot) => plan.Uses.Any(u => u.Event == q.Event && u.Enabled != false &&
            u.Slot == other && u.Target == slot && ShortCooldown(u.Action));
        string? match = null;
        bool assigned = false;
        foreach (var (slot, job) in plan.Jobs ?? [])
        {
            if (slot is not ("R1" or "R2"))
                continue;
            assigned = true;
            if (!Actions.IsRanged(job) || (Actions.PartyMitigation(job) == "Addle") != caster)
                continue;
            if (match != null)
                return null;
            match = slot;
        }
        if (!assigned)
        {
            match = caster ? "R2" : "R1";
            if (Taken(match))
                match = caster ? "R1" : "R2";
        }
        return match != null && !Taken(match) ? match : null;
    }
}
