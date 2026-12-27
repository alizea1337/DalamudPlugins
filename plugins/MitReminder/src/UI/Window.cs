using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window : IDisposable
{
    private enum Pane { Assignment, Event, Group, NewProfile, Import, Review }

    private readonly Profiles profiles;
    private readonly Raid raid;
    private readonly Overlay overlay = new();
    private readonly Pastebin pastebin = new();
    private Display display;
    private Editor editor;
    private Guid? saved;
    private Pane pane;
    private bool combat;
    private bool hasButton;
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
        Pane.Group => groupName != Plan.Profile,
        Pane.NewProfile => !string.IsNullOrWhiteSpace(newName) || groupName != Plan.Profile,
        _ => false
    };
    private string Slot => raid.Visit.Fight?.Code == Plan.Fight && raid.Visit.Slot != null ? raid.Visit.Slot : focus;
    public bool Open { get; set; }
    public Skill? Preview => Open ? overlay.Preview : null;

    public Window(Profiles profiles, Raid raid)
    {
        this.profiles = profiles;
        this.raid = raid;
        display = profiles.Display;
        var first = DefaultProfile("M12S");
        editor = new Editor(first?.Plan ?? EncounterData.For("M12S").Template());
        saved = first?.Id;
        ResetForms();
        if (profiles.ReadOnly)
            Report(L("The profile file could not be read. Open Group to restore a backup.", "Profildatei nicht lesbar. Unter Gruppe kannst du eine Sicherung laden."), true);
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
            Report(L("Could not save the file. Check the plugin folder. Your edits are still open.", "Speichern fehlgeschlagen. Prüfe den Plugin-Ordner. Deine Änderungen bleiben offen."), true);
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
            ConfirmChange(L("Discard unsaved changes?", "Ungespeicherte Änderungen verwerfen?"), L("Discard", "Verwerfen"), action);
        else
            action();
    }

    private void Navigate(Action action)
    {
        if (Unapplied)
            ConfirmChange(L("Discard current edit?", "Änderung verwerfen?"), L("Discard", "Verwerfen"), action);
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
        Report(L("Profile saved.", "Profil gespeichert."));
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

    public void OnFrame(bool inCombat)
    {
        combat = inCombat;
        raid.WatchTimeline = Open && saved != null && saved == raid.ProfileId && !editor.Dirty;
        if (!combat)
            follow = true;
        if (!Open || combat)
        {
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

    public void Draw(float scale, Notice? notice, ReadOnlySpan<Rect> icons, bool german = false)
    {
        German = german;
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
            if (!showRole && (notice != null && raid.Position != null || Preview != null))
            {
                bool wasMoving = overlay.Moving;
                display = overlay.Draw(display, notice, showing == Preview ? icons : []);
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
                if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && !ImGui.IsAnyItemActive() &&
                    ImGui.IsKeyPressed(ImGuiKey.Escape))
                {
                    if (discard != null)
                        discard = null;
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
            Label(L("Encounter", "Kampf"), Muted);
            ImGui.SameLine();
        }
        if (Choice("fight", Plan.Fight, Encounter.All.Select(f => f.Code), out var fight, 90 * S))
            Switch(() => Load(fight, DefaultProfile(fight)));
        ImGui.SameLine();
        if (!small)
        {
            ImGui.AlignTextToFramePadding();
            Label(L("Group profile", "Gruppenprofil"), Muted);
            ImGui.SameLine();
        }
        var groupWidth = Math.Clamp(Space - 505 * S, 102 * S, 300 * S);
        ImGui.SetNextItemWidth(groupWidth);
        if (ImGui.BeginCombo("##profile", Plan.Profile + (editor.Dirty ? " *" : "")))
        {
            if (ImGui.Selectable(L("New from timeline", "Neu aus Zeitplan")))
                Switch(() => Load(Plan.Fight, null));
            foreach (var entry in profiles.For(Plan.Fight))
            {
                ImGui.PushID(entry.Id.ToString());
                if (ImGui.Selectable(entry.Plan.Profile.Replace("##", "# #"), saved == entry.Id))
                    Switch(() => Load(entry.Plan.Fight, entry));
                ImGui.PopID();
            }
            ImGui.EndCombo();
        }
        Hint(Plan.Profile);
        ImGui.SameLine();
        if (Button(L("Group", "Gruppe")))
            Navigate(ShowGroup);
        ImGui.SameLine();
        float actions = (raid.Visit.Fight == null ? 388 : 421) * S;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, Space - actions));
        if (Button("Import", enabled: !combat))
            Navigate(OpenImport);
        ImGui.SameLine();
        string? blocked = pane == Pane.NewProfile ? L("Create the new profile or cancel first.", "Erstelle zuerst das neue Profil oder brich ab.") :
            pane == Pane.Import ? L("Finish the import first.", "Schließe zuerst den Import ab.") :
            combat ? L("Wait until combat ends.", "Warte bis zum Kampfende.") :
            Unapplied ? L("Apply the current edit first.", "Übernimm zuerst die Änderung.") : null;
        bool canSave = blocked == null;
        if (Button(L("Share", "Teilen"), enabled: canSave))
            Try(() =>
            {
                ImGui.SetClipboardText(Exchange.Write(Plan));
                Report(L("Group profile copied. Your local settings stay private.", "Gruppenprofil kopiert. Lokale Einstellungen bleiben privat."));
            });
        Hint(blocked ?? L("Copy the whole group profile as text.", "Gesamtes Gruppenprofil als Text kopieren."));
        ImGui.SameLine();
        if (raid.Visit.Fight != null)
        {
            string role = raid.Visit.Slot == null ? L("Role · Off", "Rolle · Aus") : raid.Visit.Slot + " · " + raid.Job;
            if (Button(role, width: 106 * S))
                AskRole();
        }
        else if (Choice("slot", focus, Visit.Slots, out var slot, 73 * S))
            focus = slot;
        Hint(L("Choose a position for this visit or filter a plan outside a duty.", "Wähle deine Position für diesen Besuch oder filtere den Plan außerhalb des Kampfes."));
        ImGui.SameLine();
        bool primary = canSave && pane == Pane.Assignment && (editor.Selected == null || draft != null && alternative == null);
        if (Button(L("Save", "Speichern"), primary, 76 * S, canSave && !profiles.ReadOnly))
            Try(() => Save(false));
        if ((blocked ?? ProfileLock) is { } reason)
            Hint(reason);
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, Space - 32 * S));
        if (Button("×##close", width: 31 * S))
        {
            Open = false;
            overlay.Stop();
            CancelPaste();
        }
        Hint(L("Close the editor. Unsaved changes stay open until the plugin unloads.", "Editor schließen. Entwürfe bleiben bis zum Entladen des Plugins erhalten."));
    }

    private void Footer()
    {
        if (discard != null)
        {
            ImGui.AlignTextToFramePadding();
            Label(confirmText, Warning);
            ImGui.SameLine();
            if (Button(L("Keep editing", "Weiter bearbeiten")))
                discard = null;
            ImGui.SameLine();
            if (Button(confirmButton) && discard is { } action)
            {
                discard = null;
                action();
            }
            return;
        }
        if (Button(L("Review", "Prüfen") + $" ({Plan.Review.Count})"))
            Navigate(() => StartReview());
        ImGui.SameLine();
        string status = combat && !error ? CombatStatus() : message.Length > 0 ? message :
            raid.Visit.Slot != null ? $"{raid.Visit.Fight!.Code} · {raid.Visit.Slot} · {raid.Job}" + L(" · Waiting for a cast", " · Warte auf Cast") :
            L("Reminders off · Confirm your position when you enter a duty.", "Hinweise aus · Bestätige deine Position beim Betreten der Instanz.");
        ImGui.AlignTextToFramePadding();
        Label(Short(status, Math.Max(12, (int)(Space / (ImGui.GetFontSize() * 0.6f)))), error ? Danger : Muted);
        Hint(status);
    }

    private string CombatStatus()
    {
        if (raid.ProfileId == null)
            return L("Reminders off · Confirm a role to follow the fight.", "Hinweise aus · Bestätige deine Rolle, um dem Kampf zu folgen.");
        if (!raid.WatchTimeline)
            return L("Open the confirmed group profile to follow the fight. Saving and importing are paused.", "Öffne das bestätigte Gruppenprofil, um dem Kampf zu folgen. Speichern und Import sind gesperrt.");
        string act = raid.ActStatus switch
        {
            ActState.Watching => L(" · Watching ACT log", " · ACT-Log wird gelesen"),
            ActState.Delayed => L(" · ACT delayed", " · ACT verzögert"),
            ActState.Waiting => L(" · Waiting for ACT log", " · Warte auf ACT-Log"),
            ActState.Unavailable => L(" · ACT unavailable", " · ACT nicht verfügbar"),
            _ => ""
        };
        if (raid.Position is not { } position)
            return (raid.LastSignal == null ? L("Waiting for a matching boss cast", "Warte auf einen passenden Boss-Cast") :
                German ? $"Nach {raid.LastSignal} pausiert. Warte auf bestätigten Cast" :
                $"Sync paused after {raid.LastSignal}. Waiting for another confirmed cast") + act;
        if (LivePosition == null)
            return L("The phase origin in this profile differs from the fight. Following is paused.", "Der Phasenbeginn im Profil weicht vom Kampf ab. Die Anzeige ist pausiert.");
        var upcoming = editor.Upcoming(position, search, mine ? Slot : null);
        string status = L("Synced · ", "Synchron · ") + raid.LastSignal + (raid.FromAct ? " (ACT)" : "");
        return (upcoming == null ? status : $"{status}   /   {upcoming.Hit.Name} in {Seconds(upcoming.Hit.AtMs - position.TimeMs)} s") + act;
    }

    public void Stop()
    {
        CancelPaste();
        overlay.Stop();
        raid.Skip();
        showRole = false;
        stashChoice = false;
        Report(L("Reminders off for this visit.", "Hinweise für diesen Besuch ausgeschaltet."));
    }

    public void Dispose()
    {
        import.Dispose();
        pastebin.Dispose();
    }
}
