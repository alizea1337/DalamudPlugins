namespace MitReminder.Logic;

// Applies only to the editor. Never change planned jobs, imported actions or live confirmation here.
internal readonly record struct ActionFilter(string? Job, int Level)
{
    private static readonly (Skill Skill, string Initials)[] Catalogue = Actions.All
        .OrderBy(skill => skill.Name, StringComparer.OrdinalIgnoreCase)
        .Select(skill => (skill, string.Concat(skill.Name.Split(' ').Select(word => word[0]))))
        .ToArray();

    public static ActionFilter ForPlayer(string? job, int level, int sync, string? planned)
    {
        if (level > 0 && job != null && Actions.JobCodes.Contains(job))
            return new(job, Math.Min(level, sync));
        return new(planned, sync);
    }

    // The party plan may describe a different job from the one browsing its action list.
    public static ActionFilter ForAssignment(string slot, string ownSlot, string? ownJob, string? planned, int level) =>
        new(slot == ownSlot ? ownJob ?? planned : planned, level);

    public string DefaultAction(string slot)
    {
        if (Job == null)
            return slot switch { "MT" or "OT" => "Reprisal", "M1" or "M2" => "Feint", _ => "" };
        var name = Actions.PartyMitigation(Job);
        return name != null && Actions.Find(name, Level)?.Available(Job, Level) == true ? name : "";
    }

    public Skill[] Search(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var matches = new List<Skill>();
        foreach (var (skill, initials) in Catalogue)
        {
            if (Level < skill.MinLevel || Level > skill.MaxLevel || Job != null && !skill.Available(Job, Level))
                continue;
            if (words.All(word => skill.Name.Contains(word, StringComparison.OrdinalIgnoreCase) ||
                skill.De.Contains(word, StringComparison.OrdinalIgnoreCase) ||
                initials.Equals(word, StringComparison.OrdinalIgnoreCase)))
                matches.Add(skill.At(Level));
        }
        return matches.ToArray();
    }
}
