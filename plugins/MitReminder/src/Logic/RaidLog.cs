using System.Globalization;
using System.Reflection;
using System.Text;

namespace MitReminder.Logic;

internal enum Pause { None, GameState, Dead, OutOfCombat, Overflow, NoPendingUses }
internal enum EditorView { Closed, Unconfirmed, Confirmed, OtherProfile }
internal enum HiddenReason { None, PendingReset, StaleFrame, GameUi, RolePrompt, NoSync }

// Only the framework and its UI callbacks touch this history. The file writer receives finished lines.
internal sealed class RaidLog
{
    private const int MaxPlanRows = 96;
    internal const int MaxEvents = 160;
    private static readonly string Build = BuildLabel();
    private DiagnosticFile? file;
    private string plan = "No profile confirmed this session.";
    private string context = "Outside a supported duty";
    private string role = "not confirmed";
    private int pull;
    private History recent = new();
    private History? previous;
    private ((uint, uint) Signal, int Time, bool Act, string? Phase, uint Base, (uint, string)? Rejected)? sync;
    private Pause pause;
    private bool? lastDisplayFault;
    private Planned? lastRow;
    private string? lastDecision;
    private (Gate Reason, int Code) lastGate;
    private Planned? drawnRow;
    private (bool Now, int Buttons, bool Frame, bool ButtonTime, bool Popup) drawn;
    private HiddenReason hidden;
    private (Display Display, EditorView Editor, bool Dirty, bool ReadOnly)? settings;
    private string? lastSettings;
    private (uint Action, ButtonScan Scan, int Icons, string? Phase, int? Press)? lastButtons;

    private static string BuildLabel()
    {
        var assembly = typeof(RaidLog).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var revision = version?.Split('+').Last();
        string id = revision is { Length: 40 } && revision.All(char.IsAsciiHexDigit) ? revision[..10] : "unknown";
        return $"MitReminder {assembly.GetName().Version} build={id}";
    }

    public void Start(DiagnosticFile sink)
    {
        file = sink;
        Write($"{Build} loaded");
    }

    public void Stop()
    {
        Write("plugin unloading");
        file?.Stop();
    }

    public void Enter(Encounter fight, string job, int level)
    {
        ResetTransitions();
        context = $"{fight.Code} {JobName(job)} Lv.{level}";
        role = "not confirmed";
        Write($"entered {context} | choose a position");
    }

    public void Skip()
    {
        if (role == "off")
            return;
        role = "off";
        lastRow = drawnRow = null;
        Write("reminders off");
    }

    public void Leave()
    {
        Write($"left {context}");
        context = "Outside a supported duty";
        role = "off";
        lastRow = drawnRow = null;
    }

    public void Wipe() => Write("wipe or restart | waiting for idle");

    public void Begin(bool late)
    {
        if (pull != 0)
        {
            previous = recent;
            recent = new();
        }
        pull++;
        ResetTransitions();
        if (Visit.Slots.Contains(role))
            recent.InitialPlan = plan;
        Write($"pull {pull} | {context} | role={role} | {(late ? "late entry" : "observed start")}");
    }

    private void ResetTransitions()
    {
        lastDisplayFault = null;
        lastButtons = null;
        pause = Pause.None;
        lastRow = drawnRow = null;
        sync = null;
    }

    public void Confirm(Plan profile, Planned[] rows, string slot, string job, int level, int leadMs, bool inPull)
    {
        // PlanRules restricts slot and phase codes, and Visit validates the confirmed slot.
        // Obtain labels from the catalogue. Never export imported IDs, notes or review reasons.
        string? assignedJob = profile.Jobs?.GetValueOrDefault(slot);
        var own = rows.Where(r => r.Use.Slot == slot).ToArray();
        int eligible = own.Count(ReminderQueue.CanRemind);
        var review = profile.Review.Where(q => q.Slot == slot).ToArray();
        var data = EncounterData.For(profile.Fight);
        bool current = profile.TimelineVersion == data.TimelineVersion;
        role = slot;
        ResetTransitions();
        var text = new StringBuilder();
        text.AppendLine($"{data.Fight} {slot} {JobName(job)} Lv.{level} | planned job={JobName(assignedJob)} | timeline={(current ? "current" : "other or missing")}");
        var counts = $"assigned={own.Length} eligible={eligible} review={review.Length} lead={Math.Clamp(leadMs, 0, ReminderQueue.MaxLeadMs)}ms";
        Write($"confirmed {slot} | {counts}");
        text.AppendLine(counts);
        if (Actions.PartyMitigation(job) is { } party)
        {
            var totals = rows.Where(r => r.Skill?.Name == party).CountBy(r => r.Use.Slot).ToDictionary();
            var slots = Visit.Slots.Where(totals.ContainsKey).Select(s => $"{s}={totals[s]}");
            string countsBySlot = string.Join(" ", slots);
            text.AppendLine($"{party} | {(countsBySlot.Length == 0 ? "no assignments" : countsBySlot)}");
        }
        foreach (var row in own.Take(MaxPlanRows))
        {
            var hit = Array.Find(data.Hits, h => h.Id == row.Hit.Id && h.Phase == row.Hit.Phase &&
                h.AtMs == row.Hit.AtMs && h.Kind == row.Hit.Kind);
            string source = hit == null ? "marker or edited event" : $"{hit.Name} base={hit.DataId}";
            text.AppendLine($"{Stamp(row)} | {source} | {ReminderQueue.Exclusion(row) ?? "eligible"}");
        }
        foreach (var item in review.Take(MaxPlanRows))
            text.AppendLine($"Review only | {(item.Action == null ? null : Actions.Find(item.Action, level)?.Name) ?? "unknown action"}");
        int extra = Math.Max(0, own.Length - MaxPlanRows) + Math.Max(0, review.Length - MaxPlanRows);
        if (extra > 0)
            text.AppendLine($"{extra} more rows omitted");
        plan = text.ToString();
        if (inPull)
            recent.InitialPlan ??= plan;
        file?.Append(plan);
    }

    private static string JobName(string? code) => code != null && Actions.JobCodes.Contains(code) ? code : "-";

    private static string Stamp(Planned row) =>
        $"{row.Hit.Phase} {row.Skill?.Name ?? "unknown action"} press={row.Press} hit={row.Hit.AtMs}";

    public void Connection(ActState state) => Write($"WebSocket state={state}");

    public void Settings(Display display, EditorView editor, bool dirty, bool readOnly)
    {
        var current = (display, editor, dirty, readOnly);
        if (settings == current)
            return;
        settings = current;
        lastSettings = $"frame={display.Frame} buttonTime={display.ButtonTime} popup={display.Popup} WebSocket={display.UseAct}" +
            $" | editor={editor} unsaved={dirty} readOnly={readOnly}";
        Write(lastSettings);
    }

    public void Fault(bool display)
    {
        if (lastDisplayFault == display)
            return;
        lastDisplayFault = display;
        Write(display ? "display error | editor closed" : "game state error | reminders stopped", keep: true);
    }

    public void Buttons(Skill skill, ButtonScan scan, int icons, Planned? use = null)
    {
        var current = (skill.Id, scan, icons, use?.Hit.Phase, use?.Press);
        if (lastButtons == current)
            return;
        lastButtons = current;
        string label = use == null ? $"preview {skill.Name}" : Stamp(use);
        if (!scan.Ready)
        {
            Write($"{label} | hotbars unavailable or active job mismatch");
            return;
        }
        string bars = (scan.OnNormal ? " normal" : "") + (scan.OnCross ? " XHB" : "") + (scan.OnDoubleCross ? " WXHB" : "");
        Write($"{label} | slots normal={scan.Normal} XHB={scan.Cross} WXHB={scan.DoubleCross}" +
            $" | rejected={scan.Rejected} direct={scan.Direct} icons={icons}" + (bars.Length == 0 ? "" : $" | matched on{bars}"));
    }

    public void Paused(Pause reason)
    {
        if (pause == reason)
            return;
        pause = reason;
        sync = null;
        Write(reason switch
        {
            Pause.GameState => "paused: game state unavailable",
            Pause.Dead => "paused: player dead",
            Pause.OutOfCombat => "paused: out of combat",
            Pause.Overflow => "paused: too many simultaneous casts",
            Pause.NoPendingUses => "no remaining eligible reminders",
            _ => "active again"
        });
    }

    public void Sync(Timeline clock, Position? position)
    {
        var current = (clock.Signal, clock.ReferenceMs, clock.FromAct, position?.Phase, clock.ActorBase, clock.Rejection);
        if (sync == current)
            return;
        sync = current;
        if (position is { } pos)
        {
            string tracked = clock.Signal.Base == clock.ActorBase ? "" : $" | tracked base={clock.ActorBase}";
            Write($"{pos.Phase} {pos.TimeMs}ms | {(clock.FromAct ? "WebSocket" : "cast")} " +
                $"{clock.Signal.Action:X} base={clock.Signal.Base} at={clock.ReferenceMs}{tracked}");
        }
        else if (clock.Rejection is { } rejected)
            Write($"sync rejected {rejected.Action:X} | {rejected.Reason}");
        else
            Write(clock.ActorBase != 0 ? "sync expired" : "waiting for a matching cast");
    }

    public void Decision(Planned row, Position? position, string decision, Availability state = default)
    {
        // Changes of game status matter. A distance or duration changing every frame does not.
        var gate = (state.Reason, state.Reason is Gate.ActionStatus or Gate.ConflictingEffect or Gate.Replaced ? state.Value : 0);
        if (ReferenceEquals(lastRow, row) && lastDecision == decision && lastGate == gate)
            return;
        lastRow = row;
        lastDecision = decision;
        lastGate = gate;
        string detail = state.Reason == Gate.Ready ? "" : " | " + Describe(state);
        Write($"{position?.Phase} {position?.TimeMs}ms | {Stamp(row)} | {decision}{detail}", keep: true);
    }

    private static string Describe(Availability state) => state.Reason switch
    {
        Gate.OutOfRange => FormattableString.Invariant($"out of range {state.Value / 10.0:F1}y (limit {state.Limit / 10.0:F1}y)"),
        Gate.SourceMismatch => "different damage source",
        Gate.WrongTarget => "wrong target",
        Gate.ActionStatus => $"action status={state.Value}",
        Gate.OwnEffect => $"own effect active {state.Value}ms",
        Gate.OtherEffect => $"another player's effect active {state.Value}ms",
        Gate.UnknownEffect => $"effect active {state.Value}ms (unknown source)",
        Gate.ConflictingEffect => $"conflicting status={state.Value}",
        Gate.NoButton => "no matching visible direct button",
        Gate.OutsideViewport => $"outside viewport buttons={state.Value}",
        Gate.DisplayOff => "all display options off",
        Gate.Replaced => $"replaced by action={state.Value}",
        Gate.Casting => "player casting",
        Gate.HiddenUi => "game UI hidden",
        Gate.DutyNotStarted => "duty not started",
        Gate.PlayerMissing => "player unavailable",
        Gate.ActorMissing => "boss unavailable",
        Gate.ActorDead => "boss dead",
        Gate.ActorChanged => "boss changed",
        Gate.ManagerMissing => "action manager unavailable",
        Gate.Untargetable => "boss untargetable",
        Gate.NotEngaged => "boss out of combat",
        Gate.NoCharges => "no charges",
        Gate.Used => "own effect applied",
        _ => state.Reason.ToString()
    };

    public void Hidden(Notice notice, HiddenReason reason)
    {
        if (ReferenceEquals(drawnRow, notice.Row) && hidden == reason)
            return;
        drawnRow = notice.Row;
        hidden = reason;
        Write($"{Stamp(notice.Row)} | hidden: {reason}", keep: true);
    }

    public void Drawn(Notice notice, Display display, int buttons)
    {
        var key = (notice.RemainingMs <= 0, buttons, display.Frame, display.ButtonTime, display.Popup);
        if (ReferenceEquals(drawnRow, notice.Row) && hidden == HiddenReason.None && drawn == key)
            return;
        hidden = HiddenReason.None;
        drawnRow = notice.Row;
        drawn = key;
        string outputs = display.Popup ? "pop-up" : "";
        if (buttons > 0 && (display.Frame || display.ButtonTime))
        {
            if (display.Popup) outputs += " + ";
            outputs += display.Frame && display.ButtonTime ? "frame + time" : display.Frame ? "frame" : "time";
            outputs += $" buttons={buttons}";
        }
        Write(outputs.Length == 0 ? $"{Stamp(notice.Row)} | no visible output" :
            $"{Stamp(notice.Row)} | drawn {(drawn.Now ? "press now" : "countdown")} | {outputs}", keep: true);
    }

    private void Write(string text, bool keep = false)
    {
        string line = $"{DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)}Z #{pull} {text}";
        recent.Add(line, keep);
        file?.Append(line);
    }

    public string Report()
    {
        var text = new StringBuilder();
        text.AppendLine($"{Build} bug report");
        text.AppendLine($"{context} | role={role}");
        if (lastSettings != null)
            text.AppendLine(lastSettings);
        if (file?.Failed == true)
            text.AppendLine("Local file logging unavailable. Showing in-memory events.");
        if (file?.Dropped > 0)
            text.AppendLine($"File writer busy, {file.Dropped} entries omitted from disk.");
        text.AppendLine("Last confirmed plan (ms)");
        text.AppendLine(plan);
        previous?.Append(text, "Previous pull", plan);
        recent.Append(text, "Recent events", plan);
        return text.ToString();
    }

    // Chatty sync or reconnect events must not crowd every reminder out of a long pull.
    private sealed class History
    {
        private const int EarlierLimit = 48;
        private readonly Queue<(string Line, bool Keep)> events = new(MaxEvents + 1);
        private readonly Queue<string> earlier = new(EarlierLimit + 1);
        private int omitted;
        public string? InitialPlan { get; set; }

        public void Add(string line, bool keep)
        {
            events.Enqueue((line, keep));
            if (events.Count <= MaxEvents)
                return;
            var oldest = events.Dequeue();
            if (oldest.Keep)
            {
                earlier.Enqueue(oldest.Line);
                if (earlier.Count <= EarlierLimit)
                    return;
                earlier.Dequeue();
            }
            omitted++;
        }

        public void Append(StringBuilder text, string title, string latestPlan)
        {
            text.AppendLine($"{title} (UTC)");
            if (InitialPlan != null && InitialPlan != latestPlan)
                text.AppendLine("First confirmed plan for this pull (ms)").AppendLine(InitialPlan);
            if (omitted != 0)
                text.AppendLine($"{omitted} older events omitted");
            foreach (var line in earlier)
                text.AppendLine(line);
            foreach (var item in events)
                text.AppendLine(item.Line);
        }
    }
}
