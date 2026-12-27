using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window
{
    private string groupName = "";
    private string newName = "";
    private string? ProfileLock => combat ? L("Profiles cannot be saved in combat.", "Im Kampf kannst du keine Profile speichern.") :
        profiles.ReadOnly ? L("Restore the profile backup first.", "Stelle zuerst die Profilsicherung wieder her.") : null;
    private static readonly string[] Jobs = ["Plan", .. PlanRules.Jobs];
    private static readonly string[] GroupJobs = ["Unassigned", .. PlanRules.Jobs];

    private void ShowGroup()
    {
        CancelPaste();
        groupName = Plan.Profile;
        pane = Pane.Group;
    }

    private void NewProfile()
    {
        Title(L("New profile", "Neues Profil"));
        Label(L($"Start with the {Plan.Fight} timeline and no planned jobs or assignments.",
            $"Beginne mit dem Zeitplan für {Plan.Fight} ohne geplante Jobs oder Einsätze."), Muted, true);
        Label(L("Profile name", "Profilname"), Muted);
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##fresh", L("e.g. Sunday group", "z. B. Sonntagsgruppe"), ref newName, 481);
        string name = newName.Trim();
        string? problem = !PlanRules.IsValidLabel(name)
            ? L("Enter a name of up to 120 printable characters.", "Gib einen Namen mit bis zu 120 druckbaren Zeichen ein.")
            : profiles.NameTaken(Plan.Fight, name)
                ? L("This name is already in use for this duty.", "Diesen Namen gibt es für diesen Kampf bereits.")
                : null;
        var blocked = ProfileLock ?? problem;
        if (Button(L("Create profile", "Profil erstellen"), true, enabled: blocked == null))
            Switch(() => CreateProfile(name), applyingName: groupName == Plan.Profile || groupName.Trim() == name);
        if (blocked != null)
            Hint(blocked);
        ImGui.SameLine();
        if (Button(L("Cancel", "Abbrechen")))
            pane = Pane.Group;
        if (problem != null && name.Length > 0)
            Label(problem, Warning, true);
        else if (raid.ProfileId != null)
            Label(L("Your confirmed profile stays active. Use the role button in the toolbar to switch.",
                "Dein bestätigtes Profil bleibt aktiv. Über die Rollenwahl oben kannst du wechseln."), Muted, true);
    }

    private void CreateProfile(string name)
    {
        if (ProfileLock != null)
            return;
        Try(() =>
        {
            var entry = profiles.Create(Plan.Fight, name);
            Load(entry.Plan.Fight, entry);
            ShowGroup();
            Report(L("Profile created.", "Profil erstellt."));
        });
    }

    private void Group()
    {
        var create = L("Add profile", "Profil hinzufügen");
        var blocked = ProfileLock;
        var top = ImGui.GetCursorScreenPos();
        float right = top.X + Space;
        ImGui.SetCursorScreenPos(top + new Vector2(0, 6 * S));
        Title(L("Group profile", "Gruppenprofil"));
        ImGui.SameLine();
        float x = Math.Max(ImGui.GetCursorScreenPos().X, right - ImGui.CalcTextSize(create).X - 16 * S);
        ImGui.SetCursorScreenPos(new Vector2(x, ImGui.GetItemRectMin().Y - 6 * S));
        if (Button(create, true, enabled: blocked == null))
        {
            newName = groupName == Plan.Profile ? "" : groupName;
            pane = Pane.NewProfile;
            return;
        }
        if (blocked != null)
            Hint(blocked);
        Label(L("Profile name", "Profilname"), Muted);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##name", ref groupName, 481);
        if (Button(L("Rename", "Umbenennen"), enabled: groupName != Plan.Profile))
            Try(() => editor.Change(Plan with { Profile = groupName.Trim() }));
        if (groupName == Plan.Profile)
            Hint(L("Enter a different name first.", "Gib zuerst einen anderen Namen ein."));
        ImGui.SameLine();
        if (Button(L("Save a copy", "Kopie speichern"), enabled: blocked == null))
            Try(() =>
            {
                if (groupName != Plan.Profile)
                    editor.Change(Plan with { Profile = groupName.Trim() });
                Save(true);
            });
        if (blocked != null)
            Hint(blocked);
        ImGui.SameLine();
        if (Button(L("Back", "Zurück")))
            Navigate(ReturnToRow);

        Label(L("Planned jobs", "Geplante Jobs"), Muted);
        float width = LabelWidth(Visit.Slots);
        if (ImGui.BeginTable("##jobs", Space >= 2 * (width + 114 * S) ? 2 : 1, ImGuiTableFlags.SizingStretchSame))
        {
            foreach (var slot in Visit.Slots)
            {
                ImGui.TableNextColumn();
                FieldLabel(slot, width, Role(slot));
                if (Choice(slot, Plan.Jobs?.GetValueOrDefault(slot) ?? "Unassigned", GroupJobs, out var job))
                {
                    var jobs = new Dictionary<string, string>(Plan.Jobs ?? []);
                    if (job == "Unassigned")
                        jobs.Remove(slot);
                    else
                        jobs[slot] = job;
                    Try(() => editor.Change(Plan with { Jobs = jobs.Count == 0 ? null : jobs }));
                }
            }
            ImGui.EndTable();
        }
        Label(L("All eight positions are shared. Your actual job and level decide which reminders you can see.", "Der Plan enthält alle acht Plätze. Dein aktueller Job und deine Stufe bestimmen deine Hinweise."), Muted, true);
        if (profiles.ReadOnly)
        {
            Label(L("The saved profile file is unreadable. Restoring keeps the damaged file for recovery.", "Profildatei nicht lesbar. Die beschädigte Datei bleibt beim Wiederherstellen erhalten."), Warning, true);
            if (Button(L("Restore last backup", "Letzte Sicherung laden"), enabled: !combat))
                Try(() =>
                {
                    profiles.RestoreBackup();
                    display = profiles.Display;
                    Report(L("Backup restored. Select a saved profile in the toolbar.", "Sicherung geladen. Wähle oben ein gespeichertes Profil."));
                });
        }
        ImGui.Separator();
        bool useAct = display.UseAct;
        ImGui.BeginDisabled(combat || profiles.ReadOnly);
        if (ImGui.Checkbox(L("Use local ACT logs for sync", "Mit lokalem ACT-Log abgleichen"), ref useAct))
        {
            Try(() => profiles.SetDisplay(display with { UseAct = useAct }));
            display = profiles.Display;
        }
        ImGui.EndDisabled();
        Label(L("Optional. Reads new FFXIV network log lines during combat. Boss casts work without ACT.", "Optional. Liest im Kampf neue Zeilen des FFXIV-Netzwerklogs. Boss-Casts funktionieren auch ohne ACT."), Muted, true);
        DisplayOptions(null);
    }

    private void ReturnToRow()
    {
        CancelPaste();
        pane = Pane.Assignment;
        ResetForms();
    }

    private void DisplayOptions(Skill? skill)
    {
        ImGui.Separator();
        Label(L("My reminders", "Meine Hinweise"));
        ImGui.SameLine();
        if (!InDuty)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, Space - 184 * S));
            ImGui.AlignTextToFramePadding();
            Label(L("Preview job", "Job-Vorschau"), Muted);
            ImGui.SameLine();
            if (Choice("previewjob", previewJob, Jobs, out var job, 88 * S))
                previewJob = job;
            Hint(German ? $"Job für {Slot} testen. Plan verwendet den Job der Gruppe." : $"Simulate a job for {Slot}. Choose Plan to use the group's job.");
        }
        else
            Label($"{Slot} / {MyJob}" + (raid.Visit.FakeMelee ? " · Fake Melee" : ""), Accent);
        ImGui.BeginDisabled(combat || profiles.ReadOnly);
        bool frame = display.Frame, buttonTime = display.ButtonTime, popup = display.Popup;
        ImGui.Checkbox(L("Frame", "Rahmen"), ref frame);
        ImGui.SameLine();
        ImGui.Checkbox(L("Time on button", "Zeit auf Taste"), ref buttonTime);
        ImGui.SameLine();
        ImGui.Checkbox(L("Pop-up", "Pop-up"), ref popup);
        if (frame != display.Frame || buttonTime != display.ButtonTime || popup != display.Popup)
        {
            display = display with { Frame = frame, ButtonTime = buttonTime, Popup = popup };
            if (!popup)
                overlay.Stop();
            Try(SaveDisplay);
        }
        if (display.Popup)
        {
            if (Button(overlay.Moving ? L("Done moving", "Fertig") : L("Move pop-up", "Pop-up verschieben")))
            {
                if (overlay.Moving)
                {
                    overlay.Stop();
                    Try(SaveDisplay);
                }
                else
                    overlay.Play(skill ?? Actions.Find("Feint", Level)!, display, true);
            }
            ImGui.SameLine();
            if (Button(L("Reset position", "Zurücksetzen")))
            {
                display = display with { X = .5f, Y = .35f };
                Try(SaveDisplay);
            }
            if (overlay.Moving)
                Label(L("Drag the preview or move it with the arrow keys.", "Ziehe die Vorschau oder nutze die Pfeiltasten."), Muted, true);
        }
        ImGui.EndDisabled();

        if (!frame && !buttonTime && !popup)
        {
            Label(L("All reminders are hidden.", "Alle Hinweise sind ausgeblendet."), Warning);
            return;
        }
        if (skill == null)
            return;

        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var a = p + new Vector2(8, 8) * S;
        var b = a + new Vector2(54, 54) * S;
        dl.AddRectFilled(a, b, U(Back), 7 * S);
        dl.AddRect(a, b, U(Edge), 7 * S);
        if (frame)
            Overlay.Frame(dl, a, b);
        var key = buttonTime ? $"{(display.LeadMs + 999) / 1000} s" : draft?.Slot ?? Slot;
        dl.AddText((a + b - ImGui.CalcTextSize(key)) / 2, U(buttonTime ? Warning : Text), key);
        ImGui.Dummy(new Vector2(72, 72) * S);
        ImGui.SameLine();
        ImGui.BeginGroup();
        Label($"{L(skill.Name, skill.De)} · {Seconds(display.LeadMs)} s" + L(" to press", " bis Einsatz"), Accent, true);
        Label(German ? $"St. {Level} · {Seconds(skill.DurationMs)} s Dauer · {Seconds(skill.RecastMs)} s Abklingzeit" :
            $"Lv. {Level} · {Seconds(skill.DurationMs)} s effect · {Seconds(skill.RecastMs)} s recast", Muted, true);
        if (Button(overlay.Preview != null ? L("Stop preview", "Vorschau stoppen") : L("Play preview", "Vorschau starten"), enabled: !combat && !overlay.Moving))
        {
            if (overlay.Preview != null)
                overlay.Stop();
            else
                overlay.Play(skill, display, false);
        }
        ImGui.EndGroup();
        if (overlay.Preview != null && !overlay.Moving && !hasButton && (frame || buttonTime))
            Label(L("No matching visible button. Check the active bar, job and direct action. Macros are skipped.", "Keine passende Taste sichtbar. Prüfe Leiste, Job und direkte Aktion. Makros werden übersprungen."), Warning, true);
    }
}
