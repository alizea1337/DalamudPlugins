using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window : IDisposable
{
    private enum Pane { Assignment, Event, Group, NewProfile, DeleteProfile, Import, Review }

    private readonly Profiles profiles;
    private readonly Raid raid;
    private readonly ActionArt art;
    private readonly Func<string, bool> copyReport;
    private readonly Overlay overlay;
    private readonly Pastebin pastebin = new();
    private Display display;
    private Editor editor;
    private Guid? saved;
    private Pane pane;
    private bool combat;
    private bool hasButton;
    private bool hadPopup;
    private bool mine;
    private string search = "";
    private string focus = "M1";
    private string message = "";
    private bool error;
    private Action? discard;
    private string confirmText = "";
    private string confirmButton = "";
    private bool showRole;
    private Guid? roleProfileId;
    private string roleSlot = "M1";
    private bool fake;
    private bool stashChoice;
    private Plan Plan => editor.Plan;
    private bool Unapplied => pane switch
    {
        Pane.Assignment => draft != null && (editing < 0 || draft != editor.SelectedUse),
        Pane.Event => true,
        Pane.Review => reviewUse != CurrentItem.Draft,
        Pane.Group or Pane.DeleteProfile => groupName != Plan.Profile,
        Pane.NewProfile => !string.IsNullOrWhiteSpace(newName) || groupName != Plan.Profile,
        _ => false
    };
    private string Slot => raid.Visit.Fight?.Code == Plan.Fight && raid.Visit.Slot != null ? raid.Visit.Slot : focus;
    public bool Open { get; set; }
    public Skill? Preview => Open ? overlay.Preview : null;

    public Window(Profiles profiles, Raid raid, ActionArt art = default, Func<string, bool>? copyReport = null)
    {
        this.profiles = profiles;
        this.raid = raid;
        this.art = art;
        this.copyReport = copyReport ?? CopyText;
        overlay = new Overlay(art);
        display = profiles.Display;
        var first = DefaultProfile("M12S");
        editor = new Editor(first?.Plan ?? EncounterData.For("M12S").Template());
        saved = first?.Id;
        ResetForms();
        if (profiles.ReadOnly)
            Report("The profile file could not be read. Open Group to restore a backup.", true);
    }

    private Saved? DefaultProfile(string fight)
    {
        var last = profiles.Last(fight);
        return profiles.For(fight).FirstOrDefault(p => p.Id == last?.ProfileId) ?? profiles.For(fight).FirstOrDefault();
    }

    private void Report(string text, bool failed = false)
    {
        error = failed;
        message = text;
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (InvalidDataException ex) { Report(ex.Message, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report("Could not save the file. Check the plugin folder. Your edits are still open.", true);
        }
    }

    private void ConfirmChange(string prompt, string button, Action action)
    {
        confirmText = prompt;
        confirmButton = button;
        discard = action;
    }

    private void Switch(Action action, bool applyingName = false)
    {
        if (editor.Dirty || (!applyingName && Unapplied))
            ConfirmChange("Discard unsaved changes?", "Discard", action);
        else
            action();
    }

    private void Navigate(Action action)
    {
        if (Unapplied)
            ConfirmChange("Discard current edit?", "Discard", action);
        else
            action();
    }

    private void Load(string fight, Saved? selection)
    {
        CancelPaste();
        overlay.Stop();
        originals.Clear();
        editor = new Editor(selection?.Plan ?? EncounterData.For(fight).Template());
        saved = selection?.Id;
        focus = profiles.Last(fight)?.Slot ?? "M1";
        int own = Array.FindIndex(editor.Checks, item => item.Use.Slot == Slot);
        if (own >= 0)
            editor.SelectUse(own);
        pane = Pane.Assignment;
        search = "";
        mine = false;
        discard = null;
        Report("");
        ResetForms();
    }

    private void Save(bool asCopy)
    {
        if (combat)
            return;
        var current = editor.Selected?.Hit.Id;
        if (asCopy || saved == null)
            saved = profiles.Add(asCopy ? Plan with { Profile = Short(Plan.Profile, 108) + " (copy)" } : Plan);
        else
            profiles.Replace(saved.Value, Plan);
        var item = profiles.For(Plan.Fight).Single(p => p.Id == saved);
        if (raid.ProfileId == item.Id && raid.Visit.Slot != null)
            raid.Confirm(item, raid.Visit.Slot, raid.Visit.FakeMelee, display.LeadMs);
        editor = new Editor(item.Plan);
        editor.Select(current);
        ReturnToRow();
        Report("Profile saved.");
    }

    private void SaveDisplay()
    {
        profiles.SetDisplay(display);
        if (raid.ProfileId is { } id && raid.Visit.Slot != null)
        {
            var profile = profiles.For(raid.Visit.Fight!.Code).Single(p => p.Id == id);
            raid.Confirm(profile, raid.Visit.Slot, raid.Visit.FakeMelee, display.LeadMs);
        }
    }

    private static string Short(string value, int max) =>
        value.Length <= max ? value : value[..(char.IsHighSurrogate(value[max - 1]) ? max - 1 : max)] + "...";

    public void OnFrame(bool inCombat, string? job, int level)
    {
        if (job != playerJob)
            actionScope = ActionScope.Player;
        playerJob = job;
        playerLevel = level;
        combat = inCombat;
        if (serverCheck != null && (!Open || combat || pane != Pane.Group))
            CancelServerCheck();
        raid.WatchTimeline = Open && saved != null && saved == raid.ProfileId && !editor.Dirty;
        if (Open || raid.Visit.Fight != null)
            raid.Log.Settings(profiles.Display, !Open ? EditorView.Closed : raid.ProfileId == null ? EditorView.Unconfirmed :
                saved == raid.ProfileId ? EditorView.Confirmed : EditorView.OtherProfile, editor.Dirty, profiles.ReadOnly);
        if (!combat)
            follow = true;
        if (!Open || combat)
        {
            if (pane == Pane.DeleteProfile)
                pane = Pane.Group;
            CancelPaste();
            overlay.Stop();
        }
        if (raid.Visit.Fight == null)
        {
            showRole = false;
            stashChoice = false;
        }
        else if (raid.Visit.AwaitingRole && (!showRole || roleFight != raid.Visit.Fight.Code))
            AskRole();
        if (stashChoice && !combat)
        {
            stashChoice = false;
            RememberChoice();
        }
    }

    public void Draw(float scale, Notice? notice, ReadOnlySpan<Rect> icons)
    {
        if (!Open && !showRole && notice == null)
            return;
        var showing = Preview;
        BeginStyle(scale);
        hasButton = icons.Length > 0;
        try
        {
            if (Open)
                DrawEditor();
            if (showRole)
                DrawRole();
            // ImGui can dismiss a combo at NewFrame. Its Escape must not also abandon the edit or skip the role.
            hadPopup = ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopup);
            if (notice is { } blocked && (showRole || raid.Position == null))
                raid.Log.Hidden(blocked, showRole ? HiddenReason.RolePrompt : HiddenReason.NoSync);
            if (!showRole && (notice != null && raid.Position != null || Preview != null))
            {
                bool wasMoving = overlay.Moving;
                display = overlay.Draw(display, notice, showing == Preview ? icons : []);
                if (notice is { } live && showing == null && Preview == null)
                    raid.Log.Drawn(live, display, overlay.DrawnButtons);
                if (wasMoving && !overlay.Moving)
                    Try(SaveDisplay);
            }
        }
        finally { EndStyle(); }
    }

    private void DrawEditor()
    {
        var space = ImGui.GetMainViewport().WorkSize;
        ImGui.SetNextWindowSize(Vector2.Min(new Vector2(1402, 705) * S, space), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(Vector2.Min(new Vector2(920, 510) * S, space), space);
        bool draw = ImGui.Begin("MitReminder###MitReminderMain", ImGuiWindowFlags.NoTitleBar |
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        try
        {
            if (!draw)
                return;
            ImGui.BeginDisabled(discard != null);
            try
            {
                Toolbar();
                if (!hadPopup && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && !ImGui.IsAnyItemActive() &&
                    ImGui.IsKeyPressed(ImGuiKey.Escape))
                {
                    if (discard != null)
                        discard = null;
                    else if (pane == Pane.DeleteProfile)
                        pane = Pane.Group;
                    else
                        Navigate(() =>
                        {
                            if (pane == Pane.Assignment)
                                editor.Select(null);
                            ReturnToRow();
                        });
                }
                ImGui.Separator();
                Panels();
            }
            finally { ImGui.EndDisabled(); }
            ImGui.Separator();
            Footer();
        }
        finally { ImGui.End(); }
    }

    private void Panels()
    {
        float height = Math.Max(135 * S, ImGui.GetContentRegionAvail().Y - 47 * S);
        float width = Space;
        float left = MathF.Max(280 * S, MathF.Min(width * 0.62f, width - 355 * S));
        if (pane == Pane.Import)
            left = width * 0.5f;
        bool list = ImGui.BeginChild("##list", new Vector2(left, height));
        try
        {
            if (list)
            {
                if (pane == Pane.Import)
                    ImportBox();
                else
                    TimelineTable();
            }
        }
        finally { ImGui.EndChild(); }
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Colour(Surface));
        bool panel = ImGui.BeginChild("##detail" + pane, new Vector2(0, height), false, ImGuiWindowFlags.AlwaysUseWindowPadding);
        try
        {
            if (panel)
            {
                switch (pane)
                {
                    case Pane.Group: Group(); break;
                    case Pane.NewProfile: NewProfile(); break;
                    case Pane.DeleteProfile: DeleteProfile(); break;
                    case Pane.Event: EditEvent(); break;
                    case Pane.Import: PreviewImport(); break;
                    case Pane.Review: Review(); break;
                    default: Details(); break;
                }
            }
        }
        finally
        {
            ImGui.EndChild();
            ImGui.PopStyleColor();
        }
    }

    private void Toolbar()
    {
        var width = Space;
        var small = width < 1110 * S;
        Brand(small);
        ImGui.SameLine();
        if (!small)
        {
            ImGui.AlignTextToFramePadding();
            Label("Encounter", Muted);
            ImGui.SameLine();
        }
        if (Choice("fight", Plan.Fight, Encounter.All.Select(f => f.Code), out var fight, 90 * S))
            Switch(() => Load(fight, DefaultProfile(fight)));
        ImGui.SameLine();
        if (!small)
        {
            ImGui.AlignTextToFramePadding();
            Label("Group profile", Muted);
            ImGui.SameLine();
        }
        var groupWidth = Math.Clamp(Space - 505 * S, 102 * S, 300 * S);
        ImGui.SetNextItemWidth(groupWidth);
        string profileLabel = profiles.DisplayName(saved, Plan.Profile);
        if (ImGui.BeginCombo("##profile", profileLabel + (editor.Dirty ? " *" : "")))
        {
            if (ImGui.Selectable("New from timeline"))
                Switch(() => Load(Plan.Fight, null));
            foreach (var entry in profiles.For(Plan.Fight))
            {
                ImGui.PushID(entry.Id.ToString());
                if (ImGui.Selectable(profiles.DisplayName(entry.Id, entry.Plan.Profile).Replace("##", "# #"), saved == entry.Id))
                    Switch(() => Load(entry.Plan.Fight, entry));
                ImGui.PopID();
            }
            ImGui.EndCombo();
        }
        Hint(profileLabel);
        ImGui.SameLine();
        if (Button("Group"))
            Navigate(ShowGroup);
        ImGui.SameLine();
        float actions = (raid.Visit.Fight == null ? 388 : 421) * S;
        RightAlign(actions);
        if (Button("Import", enabled: !combat))
            Navigate(OpenImport);
        Hint(combat ? "Wait until combat ends to import a plan." : null);
        ImGui.SameLine();
        string? blocked = pane == Pane.NewProfile ? "Create the new profile or cancel first." :
            pane == Pane.DeleteProfile ? "Cancel the deletion first." :
            pane == Pane.Import ? "Finish the import first." :
            combat ? "Wait until combat ends." :
            Unapplied ? "Apply the current edit first." : null;
        bool canSave = blocked == null;
        if (Button("Share", enabled: canSave))
            Try(() =>
            {
                ImGui.SetClipboardText(Exchange.Write(Plan));
                Report("Group profile copied. Your local settings stay private.");
            });
        Hint(blocked ?? "Copy the whole group profile as text.");
        ImGui.SameLine();
        if (raid.Visit.Fight != null)
        {
            string role = raid.Visit.Slot == null ? "Role · Off" : raid.Visit.Slot + " · " + raid.Job;
            if (Button(role, width: 106 * S))
                AskRole();
        }
        else if (Choice("slot", focus, Visit.Slots, out var slot, 73 * S))
            focus = slot;
        Hint("Choose a position for this visit or filter a plan outside a duty.");
        ImGui.SameLine();
        bool primary = canSave && pane == Pane.Assignment && (editor.Selected == null || draft != null && alternative == null);
        if (Button("Save", primary, 76 * S, canSave && !profiles.ReadOnly))
            Try(() => Save(false));
        if ((blocked ?? ProfileLock) is { } reason)
            Hint(reason);
        ImGui.SameLine();
        RightAlign(71 * S);
        BugReportButton();
        ImGui.SameLine();
        if (Button("×##close", width: 31 * S))
        {
            Open = false;
            overlay.Stop();
            CancelPaste();
        }
        Hint("Close the editor. Unsaved changes stay open until the plugin unloads.");
    }

    private void Footer()
    {
        if (discard != null)
        {
            ImGui.AlignTextToFramePadding();
            Label(confirmText, Warning);
            ImGui.SameLine();
            if (Button("Keep editing"))
                discard = null;
            ImGui.SameLine();
            if (Button(confirmButton) && discard is { } action)
            {
                discard = null;
                action();
            }
            return;
        }
        ReviewButtons();
        if (CopyFeedback is { } feedback)
        {
            ImGui.AlignTextToFramePadding();
            Label(feedback, copied ? Accent : Danger);
            return;
        }
        string status = combat && !error ? CombatStatus() : message.Length > 0 ? message :
            raid.Visit.Slot != null ? $"{raid.Visit.Fight!.Code} · {raid.Visit.Slot} · {raid.Job} · Waiting for a cast" :
            "Reminders off · Confirm your position when you enter a duty.";
        ImGui.AlignTextToFramePadding();
        Label(Short(status, Math.Max(12, (int)(Space / (ImGui.GetFontSize() * 0.6f)))), error ? Danger : Muted);
        Hint(status);
    }

    private string ConnectionStatus => raid.ActStatus switch
    {
        ActState.Connected => "WebSocket connected",
        ActState.Received => "Timing data received",
        ActState.Delayed => "WebSocket delayed",
        ActState.Connecting => "Connecting to WebSocket",
        ActState.Retrying => "WebSocket retrying",
        ActState.Unavailable => "WebSocket unavailable",
        _ => "WebSocket off"
    };

    private string CombatStatus()
    {
        if (raid.ProfileId == null)
            return "Reminders off · Confirm a role to follow the fight.";
        if (!raid.WatchTimeline)
            return "Open the confirmed group profile to follow the fight. Saving and importing are paused.";
        string act = raid.ActStatus == ActState.Off ? "" : " · " + ConnectionStatus;
        if (raid.Position is not { } position)
            return (raid.LastSignal == null ? "Waiting for a matching boss cast" :
                $"Sync paused after {raid.LastSignal}. Waiting for another confirmed cast") + act;
        if (LivePosition == null)
            return "The phase origin in this profile differs from the fight. Following is paused.";
        var upcoming = editor.Upcoming(position, search, mine ? Slot : null);
        string status = "Synced · " + raid.LastSignal + (raid.FromAct ? " (WebSocket)" : "");
        return (upcoming == null ? status : $"{status}   /   {upcoming.Name} in {Seconds(upcoming.Hit.AtMs - position.TimeMs)} s") + act;
    }

    public void Stop()
    {
        CancelServerCheck();
        CancelPaste();
        overlay.Stop();
        raid.Skip();
        showRole = false;
        stashChoice = false;
        Report("Reminders off for this visit.");
    }

    public void Dispose()
    {
        CancelServerCheck();
        import.Dispose();
        pastebin.Dispose();
    }
}
