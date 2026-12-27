namespace MitReminder.Logic;

internal enum Availability { Ready, Unavailable, Used, Casting }

internal readonly record struct Notice(Planned Row, uint Actor, int RemainingMs)
{
    public Skill Skill => Row.Skill!;
}

// Prepared from a checked snapshot outside the combat loop. Each assignment is consumed once per pull.
internal sealed class ReminderQueue
{
    public const int MaxLeadMs = 10_000;
    private readonly Planned[] rows;
    private readonly int leadMs;
    private int index;
    private bool shown;
    private Position? previous;
    public bool HasNext => index < rows.Length;

    public ReminderQueue(Planned[] plan, string slot, int leadMs)
    {
        this.leadMs = Math.Clamp(leadMs, 0, MaxLeadMs);
        rows = plan.Where(r => r.Use.Slot == slot && CanRemind(r))
            .OrderBy(r => Number(r.Hit.Phase)).ThenBy(r => r.Press).ToArray();
    }

    // The profile cannot override the safety margin.
    private static int End(Planned row) => row.Hit.Kind is "cast" or "custom"
        ? row.Press + 1000 : row.Hit.AtMs - row.Skill!.CastMs - 1000;

    public static bool CanRemind(Planned row) => row.Active && row.Job != null && row.Hit.Branch == null &&
        row.Skill is { Direct: true, Mode: "enemy" or "simple" or "shield" or "nearby" } && row.Press < End(row);

    public void Reset()
    {
        index = 0;
        shown = false;
        previous = null;
    }

    private void Advance()
    {
        index++;
        shown = false;
    }

    private static int Number(string phase) => int.Parse(phase.AsSpan(1));

    public Notice? Next(Position? position, Func<Notice, Availability>? check = null)
    {
        var prior = previous;
        previous = position;
        if (position is not { } current)
        {
            if (shown)
                Advance();
            return null;
        }
        int checks = 0;
        while (index < rows.Length)
        {
            var row = rows[index];
            var remaining = row.Press - current.TimeMs;
            if (Number(row.Hit.Phase) > Number(current.Phase))
                return null;
            bool crossed = prior is { } last && last.Phase == current.Phase && last.ActorId == current.ActorId &&
                last.TimeMs < row.Press && current.TimeMs - last.TimeMs is >= 0 and <= 100;
            if (row.Hit.Phase != current.Phase || current.TimeMs >= End(row) || (!shown && remaining < 0 && !crossed))
            {
                Advance();
                continue;
            }

            if (remaining > leadMs)
                return null;
            var cue = new Notice(row, current.ActorId, Math.Max(0, remaining));
            // A large imported plan must not cause unbounded game lookups in a single frame.
            if (checks++ == 8)
                return null;
            var state = check?.Invoke(cue) ?? Availability.Ready;
            // A countdown can span a hardcast. Never say "press now" while the player is casting.
            bool countdown = state == Availability.Casting && remaining > 0;
            if (state != Availability.Ready && !countdown)
            {
                // Retry a temporarily blocked use during its lead, but never let it hide a later due use.
                bool anotherDue = index + 1 < rows.Length && rows[index + 1].Hit.Phase == current.Phase &&
                    rows[index + 1].Press - current.TimeMs <= leadMs;
                if (!anotherDue && (state == Availability.Casting && shown ||
                    state == Availability.Unavailable && !shown && remaining > 0))
                    return null;
                Advance();
                continue;
            }
            shown = true;
            return cue;
        }
        return null;
    }
}
