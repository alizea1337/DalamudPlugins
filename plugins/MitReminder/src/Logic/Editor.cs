namespace MitReminder.Logic;

internal enum DamageIcon { None, Sword, Wand, Both, Untyped, Unknown }

internal sealed class EventRow(Mechanic hit, string? name = null)
{
    public Mechanic Hit { get; } = hit;
    public string Name { get; } = name ?? hit.Name;
    public string Time { get; } = FormatTime(hit.AtMs);
    public List<int> Uses { get; } = [];
    public HashSet<string> Covered { get; } = [];
    public int Count { get; private set; }
    public List<ReviewItem> Review { get; } = [];
    public int Pending { get; private set; }
    public int Notes => Review.Count - Pending;
    public string Search { get; private set; } = "";
    private readonly Dictionary<string, int[]> slots = [];

    public int[] ForSlot(string slot) => slots.GetValueOrDefault(slot) ?? [];
    public bool Includes(string slot) => slots.ContainsKey(slot) || Covered.Contains(slot);

    public void Index(Planned[] uses)
    {
        Count = Uses.Count(i => uses[i].Active);
        foreach (var group in Uses.GroupBy(i => uses[i].Use.Slot))
            slots[group.Key] = group.ToArray();
        foreach (var item in Review)
        {
            if (!item.IsNote)
                Pending++;
            if (item.Draft.Slot.Length > 0)
                slots.TryAdd(item.Draft.Slot, []);
        }
        Search = $"{Hit.Phase} {Time} {Name} {Damage} {DamageNames.German} {Type} {Hit.Kind} " +
                 string.Join(' ', Uses.Select(i => $"{uses[i].Use.Slot} {uses[i].Use.Action} {uses[i].Skill?.De}"));
        if (Review.Count > 0)
            Search += " " + string.Join(' ', Review.Select(i => $"{i.Draft.Slot} {i.Draft.Action}"));
    }

    public static string FormatTime(int ms)
    {
        int tenths = (ms + 50) / 100;
        return $"{tenths / 600:00}:{tenths / 10 % 60:00}.{tenths % 10}";
    }
    public DamageIcon Icon { get; } = hit.Kind is "cast" or "preparation" ? DamageIcon.None : hit.DamageType switch
    {
        "magical" => DamageIcon.Wand, "physical" => DamageIcon.Sword, "mixed" => DamageIcon.Both,
        "untyped" => DamageIcon.Untyped, "none" => DamageIcon.None, _ => DamageIcon.Unknown
    };
    private (string English, string German) DamageNames => Icon switch
    {
        DamageIcon.Wand => ("Magic", "Magisch"), DamageIcon.Sword => ("Physical", "Physisch"),
        DamageIcon.Both => ("Mixed", "Gemischt"), DamageIcon.Untyped => ("Untyped", "Ohne Typ"),
        DamageIcon.None => ("—", "—"), _ => ("Unknown", "Unbekannt")
    };
    public string Damage => DamageNames.English;
    public string Type { get; } = hit.Kind switch
    {
        "cast" or "preparation" => "—",
        "raidwide" => "AoE",
        "tankbuster" => hit.Area == "aoe" ? "AoE + TB" : "TB",
        "conditional-tankbuster" => hit.Area == "aoe" ? "AoE + TB?" : "TB?",
        "stack" => hit.Area == "aoe" ? "AoE · Stack" : "Stack",
        "spread" => hit.Area == "aoe" ? "AoE · Spread" : "Spread",
        _ => hit.Area switch { "aoe" => "AoE", "single" => "Single", "none" => "—", _ => "Unknown" }
    };
}

internal sealed class Editor
{
    public Plan Plan { get; private set; }
    public EventRow[] Rows { get; private set; } = [];
    public Planned[] Checks { get; private set; } = [];
    public ReviewItem[] Items { get; private set; } = [];
    public int Decisions { get; private set; }
    public EventRow? Selected { get; private set; }
    public int UseIndex { get; private set; } = -1;
    public Assignment? SelectedUse => UseIndex < 0 ? null : Plan.Uses[UseIndex];
    public bool Dirty { get; private set; }

    public Editor(Plan plan)
    {
        Plan = plan;
        Index();
        Select(Rows.FirstOrDefault(r => r.Count > 0)?.Hit.Id ?? Rows.FirstOrDefault()?.Hit.Id);
    }

    private void Index()
    {
        Checks = Planner.Check(Plan);
        var byId = Plan.Events.ToDictionary(e => e.Id, e => new EventRow(e, TopLimitBreak.Label(Plan, e)));
        for (int i = 0; i < Checks.Length; i++)
        {
            var row = Checks[i];
            byId[row.Hit.Id].Uses.Add(i);
            if (row.Active && row.Use.Covers != null)
                foreach (var id in row.Use.Covers)
                    byId[id].Covered.Add(row.Use.Slot);
        }

        Items = new ReviewItem[Plan.Review.Count];
        Decisions = 0;
        for (int i = 0; i < Items.Length; i++)
        {
            var item = Items[i] = ReviewItem.From(Plan, i);
            if (!item.IsNote)
                Decisions++;
            if (item.Question.Event is not { } id)
                continue;
            byId[id].Review.Add(item);
        }
        Rows = byId.Values.OrderBy(r => int.Parse(r.Hit.Phase.AsSpan(1))).ThenBy(r => r.Hit.AtMs).ToArray();
        foreach (var row in Rows)
            row.Index(Checks);
    }

    public IEnumerable<EventRow> Filter(string search, string? slot, EventRow? reveal = null) =>
        Rows.Where(r => r == reveal || Visible(r, search, slot));

    private static bool Visible(EventRow row, string search, string? slot) =>
        (slot == null || row.Includes(slot)) &&
        row.Search.Contains(search, StringComparison.OrdinalIgnoreCase);

    public EventRow? Upcoming(Position now, string search, string? slot)
    {
        foreach (var row in Rows)
            if (row.Hit.Phase == now.Phase && row.Hit.AtMs >= now.TimeMs && Visible(row, search, slot))
                return row;
        return null;
    }

    public void Select(string? id, string? slot = null)
    {
        Selected = Array.Find(Rows, r => r.Hit.Id == id);
        UseIndex = Selected == null ? -1 : slot == null
            ? Selected.Uses.FirstOrDefault(-1) : Selected.ForSlot(slot).FirstOrDefault(-1);
        if (UseIndex < 0 && slot != null && id != null && Selected?.Covered.Contains(slot) == true)
            SelectUse(Array.FindIndex(Checks, r => r.Active && r.Use.Slot == slot && r.Use.Covers?.Contains(id) == true));
    }

    public void SelectUse(int index)
    {
        Select(Plan.Uses[index].Event);
        UseIndex = index;
    }

    public Plan Adapt(int index, string job, int level)
    {
        var skill = Planner.Suggest(Plan, index, job, level)
            ?? throw new InvalidDataException("This replacement is unavailable. Check your job and the other assignments.");
        var use = Plan.Uses[index];
        var copy = Plan with { Jobs = new(Plan.Jobs ?? []) { [use.Slot] = job }, Uses = [.. Plan.Uses] };
        copy.Uses[index] = use with { Action = skill.Name };
        PlanRules.Check(copy);
        return copy;
    }

    public void Edit(Mechanic hit)
    {
        var next = Plan with { Events = [.. Plan.Events] };
        int index = next.Events.FindIndex(e => e.Id == hit.Id);
        if (index < 0)
            next.Events.Add(hit);
        else
            next.Events[index] = hit;
        Change(next);
        Select(hit.Id);
    }

    public void RemoveEvent(string id)
    {
        if (Plan.Uses.Any(u => u.Event == id || u.Covers?.Contains(id) == true) ||
            Plan.Review.Any(q => q.Event == id || q.Covers?.Contains(id) == true))
            throw new InvalidDataException("Remove the linked assignments, hits and questions first.");
        Change(Plan with { Events = Plan.Events.Where(e => e.Id != id).ToList() });
    }

    public void Assign(Assignment use, int index = -1)
    {
        var next = Plan with { Uses = [.. Plan.Uses] };
        if (index == -1)
            next.Uses.Add(use);
        else
            next.Uses[index] = use;
        Change(next);
        SelectUse(index == -1 ? Plan.Uses.Count - 1 : index);
    }

    public void RemoveUse(int index)
    {
        var next = Plan with { Uses = [.. Plan.Uses] };
        next.Uses.RemoveAt(index);
        Change(next);
    }

    public string? ReviewProblem(int index, Assignment use)
    {
        try { ResolveDraft(index, use); }
        catch (InvalidDataException ex) { return ex.Message; }
        return null;
    }

    private Plan ResolveDraft(int index, Assignment? use, int? link = null)
    {
        var next = Plan with { Review = [.. Plan.Review] };
        next.Review.RemoveAt(index);
        if (use == null)
            return next;
        if (!Items[index].CanPlan)
            throw new InvalidDataException("This is a manual instruction.");

        if (link is { } origin)
        {
            var hit = Plan.Events.Find(h => h.Id == use.Event);
            if (hit == null || !CanLink(Checks[origin], use, hit))
                throw new InvalidDataException("Choose an earlier use with the same position, action and target.");
            var existing = Plan.Uses[origin];
            next = next with { Uses = [.. Plan.Uses] };
            next.Uses[origin] = existing with { Covers = [.. existing.Covers ?? [], use.Event, .. use.Covers ?? []] };
        }
        else
            next = next with { Uses = [.. Plan.Uses, use] };
        PlanRules.Check(next);
        var result = Planner.Check(next)[link ?? (next.Uses.Count - 1)];
        if (!result.Active)
            throw new InvalidDataException(result.Problem ?? "Choose an enabled assignment.");
        return next;
    }

    public void Resolve(int index, Assignment? use)
    {
        Change(ResolveDraft(index, use));
        if (use != null)
            SelectUse(Plan.Uses.Count - 1);
    }

    public static bool CanLink(Planned origin, Assignment use, Mechanic hit) =>
        origin.Active && origin.Use.Slot == use.Slot && origin.Use.Action == use.Action &&
        origin.Use.Target == use.Target && PlanRules.CanCover(origin.Hit, hit) &&
        origin.Use.Covers?.Contains(hit.Id) != true;

    public void ResolveLink(int question, int origin, Assignment use)
    {
        Change(ResolveDraft(question, use, origin));
        SelectUse(origin);
    }

    public void Change(Plan next)
    {
        PlanRules.Check(next);
        var id = Selected?.Hit.Id;
        Plan = next;
        Dirty = true;
        Index();
        Select(id);
    }
}
