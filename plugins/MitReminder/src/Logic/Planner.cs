namespace MitReminder.Logic;

// Diagnostics consume the code only. The explanation shown to the editor can include imported text.
internal enum PlanIssue
{
    Origin, UnknownAction, JobOrLevel, Target, PrePull, Variant, MagicOnly, SingleHit,
    Late, Duration, Recast, Overlap, Source
}

internal readonly record struct PlanProblem(PlanIssue Issue, string Message);

internal sealed record Planned(Assignment Use, Mechanic Hit, Skill? Skill, string? Job)
{
    public int Press => Hit.AtMs + Use.OffsetMs;
    public int AppliesAt => Press + (Skill?.CastMs ?? 0);
    public Mechanic[] LinkedHits { get; init; } = [];
    public PlanProblem? Failure { get; set; }
    public string? Problem => Failure?.Message;
    public bool CheckRecast { get; set; }
    public bool Active => Use.Enabled != false && Failure == null;
}

internal static class Planner
{
    private static readonly PlanProblem Overlap = new(PlanIssue.Overlap, "These effects do not stack.");

    // One result per use, in the same order, even when two mechanics happen at the same time.
    public static Planned[] Check(Plan plan, string? slot = null, string? actualJob = null, int? actualLevel = null)
    {
        int sync = Encounter.Find(plan.Fight)!.Level;
        var data = EncounterData.For(plan.Fight);
        var events = plan.Events.ToDictionary(e => e.Id);
        var rows = new Planned[plan.Uses.Count];
        for (int i = 0; i < rows.Length; i++)
        {
            var use = plan.Uses[i];
            var level = use.Slot == slot && actualLevel.HasValue ? Math.Min(sync, actualLevel.Value) : sync;
            var job = use.Slot == slot && actualJob != null ? actualJob : plan.Jobs?.GetValueOrDefault(use.Slot);
            var skill = Actions.Find(use.Action, level);
            var row = rows[i] = new Planned(use, events[use.Event], skill, job)
            {
                LinkedHits = use.Covers?.Select(id => events[id]).ToArray() ?? []
            };
            if (!data.UsesOrigin(plan, row.Hit.Phase))
                row.Failure = new(PlanIssue.Origin, "Confirm the phase origin and event times before assigning this use.");
            else if (skill == null)
                row.Failure = new(PlanIssue.UnknownAction, "Choose a known defensive action.");
            else
                row.Failure = CheckUse(row, skill, level);
        }
        var known = rows.Where(r => r.Active).OrderBy(r => r.Press).ToArray();
        // Different phases have separate clocks. Do not assume the transition restores charges.
        foreach (var group in known.GroupBy(r => (r.Use.Slot, r.Skill!.CdGroup)))
        {
            int priorPhase = 0, priorRecast = 0, recast = 0;
            foreach (var row in group.OrderBy(r => int.Parse(r.Hit.Phase.AsSpan(1))))
            {
                int phase = int.Parse(row.Hit.Phase.AsSpan(1));
                if (phase != priorPhase)
                {
                    priorRecast = recast;
                    priorPhase = phase;
                }
                row.CheckRecast = row.Press < priorRecast;
                recast = Math.Max(recast, row.Skill!.RecastMs * row.Skill.Charges);
            }
        }
        foreach (var group in known.GroupBy(r => (r.Hit.Phase, r.Use.Slot, r.Skill!.CdGroup)))
            foreach (var path in Paths(data, group))
                CheckRecasts(path);
        if (known.Any(r => r.Skill!.SpellRecastMs > 0))
            foreach (var group in known.Where(r => r.Skill!.GlobalRecastMs > 0).GroupBy(r => (r.Hit.Phase, r.Use.Slot)))
                foreach (var path in Paths(data, group))
                    CheckRecasts(path, sharedSpells: true);
        foreach (var group in known.Where(r => r.Skill!.Conflict != null).GroupBy(r => (r.Hit.Phase, r.Skill!.Conflict)))
            CheckOverlaps(data, group);
        return rows;
    }

    private static PlanProblem? CheckUse(Planned row, Skill skill, int level)
    {
        var use = row.Use;
        if (row.Job != null && !skill.Available(row.Job, level))
            return new(PlanIssue.JobOrLevel, $"{row.Job} cannot use {use.Action} at level {level}.");
        if (level < skill.MinLevel || level > skill.MaxLevel)
            return new(PlanIssue.JobOrLevel, $"{use.Action} is unavailable at level {level}.");
        if (!skill.ValidTarget(use))
            return new(PlanIssue.Target, "Check the party target for this action.");
        if (row.Press < 0 || row.Hit.Kind == "preparation")
            return new(PlanIssue.PrePull, "Pre-pull reminders need a verified countdown.");
        if (row.Hit.Kind == "conditional-tankbuster" || row.LinkedHits.Any(hit => hit.Kind == "conditional-tankbuster"))
            return new(PlanIssue.Variant, "Confirm the tankbuster variant first.");
        if (skill.MagicOnly && (row.Hit.DamageType == "physical" || row.LinkedHits.Any(hit => hit.DamageType == "physical")))
            return new(PlanIssue.MagicOnly, "This action protects against magic only.");
        if (use.Covers != null && (skill.OneHitOnly || skill.Effect == "shield"))
            return new(PlanIssue.SingleHit, "A single hit may consume this effect.");
        if (row.Hit.Kind is not ("custom" or "cast") && row.AppliesAt >= row.Hit.AtMs)
            return new(PlanIssue.Late, "Allow time for the action to take effect before the hit.");
        var end = row.AppliesAt + skill.DurationMs;
        if ((skill.DurationMs > 0 && end <= row.Hit.AtMs) || row.LinkedHits.Any(hit => hit.AtMs >= end))
            return new(PlanIssue.Duration, "The planned duration does not cover every hit.");
        return null;
    }

    private static IEnumerable<IEnumerable<Planned>> Paths(EncounterData data, IEnumerable<Planned> group)
    {
        // Simulate each combination once. An independent decision later in the phase still
        // has to wait for charges spent earlier, whichever alternative the group took.
        IEnumerable<IEnumerable<Planned>> paths = [group];
        if (!group.Any(r => r.Hit.Branch != null))
            return paths;
        var choices = group.Select(r => r.Hit.Branch).OfType<string>().Distinct().GroupBy(data.Choice);
        foreach (var options in choices.Where(g => g.Count() > 1))
            paths = paths.SelectMany(path => options.Select(option => path.Where(r =>
                r.Hit.Branch is not { } branch || branch == option || data.Choice(branch) != options.Key)));
        return paths;
    }

    private static void CheckRecasts(IEnumerable<Planned> rows, bool sharedSpells = false)
    {
        int Recast(Skill skill) => sharedSpells ? skill.GlobalRecastMs : skill.RecastMs;
        // Charges replenish sequentially, even when two were spent almost together.
        var pending = new Queue<(int Ready, Planned Row)>();
        int ready = 0;
        foreach (var row in rows)
        {
            while (pending.TryPeek(out var first) && first.Ready <= row.Press)
                pending.Dequeue();
            if (pending.Count >= row.Skill!.Charges)
            {
                var reason = new PlanProblem(PlanIssue.Recast, $"Shared recast needs {pending.Peek().Ready - row.Press} ms longer.");
                row.Failure ??= reason;
                foreach (var item in pending)
                    item.Row.Failure ??= reason;
                // Continue from the newest possible set of presses, so A/B and B/C are both
                // flagged while a later use after a full recovery remains independent.
                while (pending.Count >= row.Skill.Charges)
                    pending.Dequeue();
                ready = 0;
                for (int i = pending.Count; i > 0; i--)
                {
                    var held = pending.Dequeue().Row;
                    ready = Math.Max(ready, held.Press) + Recast(held.Skill!);
                    pending.Enqueue((ready, held));
                }
            }
            ready = Math.Max(ready, row.Press) + Recast(row.Skill);
            pending.Enqueue((ready, row));
        }
    }

    private static void CheckOverlaps(EncounterData data, IEnumerable<Planned> rows)
    {
        var active = new List<(Planned Row, int Until)>();
        foreach (var row in rows.OrderBy(r => r.AppliesAt))
        {
            for (int i = active.Count - 1; i >= 0; i--)
            {
                var (prior, expires) = active[i];
                if (expires <= row.AppliesAt)
                {
                    active.RemoveAt(i);
                    continue;
                }
                if (Spreads(prior, row) || SeparateTargets(prior, row))
                    continue;
                if (prior.Hit.Branch is { } a && row.Hit.Branch is { } b && a != b && data.Choice(a) == data.Choice(b))
                    continue;
                prior.Failure ??= Overlap;
                row.Failure ??= Overlap;
            }
            // A GCD barrier may be consumed on the planned hit. Its 30s expiry does not
            // prevent a new shield after that hit. A clock marker alone consumes nothing.
            int until = row.Skill!.Conflict == "galvanize" && row.Hit.DamageType != "none" &&
                row.Hit.Kind is not ("cast" or "custom")
                ? row.Hit.AtMs : row.AppliesAt + row.Skill.DurationMs;
            active.Add((row, until));
        }
    }

    // Deployment starts on one person, but the resulting shield affects the party.
    private static bool SeparateTargets(Planned a, Planned b) =>
        a.Use.Target != null && b.Use.Target != null && a.Use.Target != b.Use.Target &&
        a.Skill!.Effect != "spreadShield" && b.Skill!.Effect != "spreadShield";

    private static bool Spreads(Planned prior, Planned next) =>
        prior.Skill!.Name == "Adloquium" && next.Skill!.Name == "Deployment Tactics" &&
        prior.Hit.AtMs == next.Hit.AtMs && prior.Use.Slot == next.Use.Slot && prior.Use.Target == next.Use.Target &&
        prior.AppliesAt < next.Press;

    public static Skill? Suggest(Plan plan, int index, string job, int level)
    {
        var use = plan.Uses[index];
        var hit = plan.Events.First(e => e.Id == use.Event);
        if (use.Action != "Feint" || hit.DamageType is not ("magical" or "physical" or "mixed"))
            return null;
        if (!Actions.IsRanged(job) || Actions.PartyMitigation(job) is not { } replacement)
            return null;
        var proposed = plan with { Uses = [.. plan.Uses] };
        proposed.Uses[index] = use with { Action = replacement };
        var row = Check(proposed, use.Slot, job, level)[index];
        return row.Active && EncounterData.For(plan.Fight).HasTarget(row) && ReminderQueue.CanRemind(row)
            ? row.Skill : null;
    }
}
