namespace MitReminder.Logic;

// No game objects, player IDs or free-form strings cross the action-check boundary.
internal enum Gate
{
    Ready, Unavailable, Used, Casting, HiddenUi, DutyNotStarted, PlayerMissing,
    ActorMissing, ActorDead, ActorChanged, ManagerMissing, Replaced, Untargetable,
    NotEngaged, SourceMismatch, WrongTarget, OutOfRange, ConflictingEffect,
    OwnEffect, OtherEffect, UnknownEffect, ActionStatus, NoCharges,
    DisplayOff, NoButton, OutsideViewport
}

internal readonly record struct Availability(Gate Reason, int Value = 0, int Limit = 0)
{
    public static Availability Ready => default;
    public static Availability Unavailable => new(Gate.Unavailable);
    public static Availability Used => new(Gate.Used);
    public static Availability Casting => new(Gate.Casting);
    public bool Blocked => Reason is not (Gate.Ready or Gate.Used or Gate.Casting);
}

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
    private readonly RaidLog? log;
    private int index;
    private bool shown;
    private Position? previous;
    public bool HasNext => index < rows.Length;

    public ReminderQueue(Planned[] plan, string slot, int leadMs, RaidLog? log = null)
    {
        this.log = log;
        this.leadMs = Math.Clamp(leadMs, 0, MaxLeadMs);
        rows = plan.Where(r => r.Use.Slot == slot && CanRemind(r))
            .OrderBy(r => Number(r.Hit.Phase)).ThenBy(r => r.Press).ToArray();
    }

    // The profile cannot override the safety margin.
    private static int End(Planned row) => row.Hit.Kind is "cast" or "custom"
        ? row.Press + 1000 : row.Hit.AtMs - row.Skill!.CastMs - 1000;

    public static bool CanRemind(Planned row) => Exclusion(row) == null;

    // Keep diagnostics on the same path as the eligibility check. Never return imported text.
    internal static string? Exclusion(Planned row)
    {
        if (row.Use.Enabled == false) return "disabled";
        if (row.Skill == null) return "unknown action";
        if (row.Failure is { } failure)
            return failure.Issue switch
            {
                PlanIssue.Source when row.Hit.Kind is "cast" or "custom" => "no verified source for marker",
                PlanIssue.Source when row.LinkedHits.Length > 0 => "unverified or different linked sources",
                PlanIssue.Source => "unverified damage source",
                PlanIssue.Overlap => "overlapping effects",
                PlanIssue.Origin => "phase origin mismatch",
                PlanIssue.Duration => "effect ends too soon",
                PlanIssue.Late => "effect applies too late",
                PlanIssue.JobOrLevel => "unavailable for job or level",
                PlanIssue.Recast => "recast conflict",
                PlanIssue.PrePull => "pre-pull",
                PlanIssue.Target => "invalid target",
                PlanIssue.Variant => "unconfirmed tankbuster variant",
                PlanIssue.MagicOnly => "magic only",
                PlanIssue.SingleHit => "effect may be consumed",
                _ => "invalid plan"
            };
        if (row.Job == null) return "no job";
        if (row.Hit.Branch != null) return "conditional branch";
        if (row.Skill is not { Direct: true, Mode: "enemy" or "simple" or "shield" or "nearby" })
            return "planning only";
        return row.Press < End(row) ? null : "press outside safe window";
    }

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
            {
                log?.Decision(rows[index], prior, "ended: sync lost");
                Advance();
            }
            return null;
        }
        int checks = 0, expired = 0;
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
                // Rejoining late can pass a whole phase in one frame. Bound diagnostic work too.
                if (++expired <= 8)
                    log?.Decision(row, current, shown ? "ended" : row.Hit.Phase != current.Phase ? "skipped: phase passed" :
                        current.TimeMs >= End(row) ? "skipped: window closed" : "skipped: missed press");
                else if (expired == 9)
                    log?.Decision(row, current, "further expired assignments omitted this frame");
                Advance();
                continue;
            }

            if (remaining > leadMs)
                return null;
            var cue = new Notice(row, current.ActorId, Math.Max(0, remaining));
            // A large imported plan must not cause unbounded game lookups in a single frame.
            if (checks++ == 8)
            {
                log?.Decision(row, current, "deferred: check limit");
                return null;
            }
            var state = check?.Invoke(cue) ?? Availability.Ready;
            // A countdown can span a hardcast. Never say "press now" while the player is casting.
            bool countdown = state.Reason == Gate.Casting && remaining > 0;
            if (state.Reason != Gate.Ready && !countdown)
            {
                // Retry a temporarily blocked use during its lead, but never let it hide a later due use.
                bool anotherDue = index + 1 < rows.Length && rows[index + 1].Hit.Phase == current.Phase &&
                    rows[index + 1].Press - current.TimeMs <= leadMs;
                if (!anotherDue && (state.Reason == Gate.Casting && shown ||
                    state.Blocked && !shown && remaining > 0))
                {
                    log?.Decision(row, current, "waiting", state);
                    return null;
                }
                log?.Decision(row, current, state.Reason == Gate.Used ? "used" :
                    shown ? "stopped" : anotherDue ? "skipped: another due" : "skipped", state);
                Advance();
                continue;
            }
            shown = true;
            log?.Decision(row, current, remaining > 0 ? "countdown" : "press now", state);
            return cue;
        }
        return null;
    }
}
