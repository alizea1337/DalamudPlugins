using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window
{
    private string groupName = "";
    private string newName = "";
    private string? ProfileLock => combat ? "Wait until combat ends to change profiles or settings." :
        profiles.ReadOnly ? "Check the saved profile file or restore a backup first." : null;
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
        Title("New profile");
        Label($"Start with the {Plan.Fight} timeline and no planned jobs or assignments.", Muted, true);
        Label("Profile name", Muted);
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##fresh", "e.g. Sunday group", ref newName, 481);
        string name = newName.Trim();
        string? problem = !PlanRules.IsValidLabel(name)
            ? "Enter a name of up to 120 printable characters."
            : profiles.NameTaken(Plan.Fight, name)
                ? "This name is already in use for this duty."
                : null;
        var blocked = ProfileLock ?? problem;
        if (Button("Create profile", true, enabled: blocked == null))
            Switch(() => CreateProfile(name), applyingName: groupName == Plan.Profile || groupName.Trim() == name);
        if (blocked != null)
            Hint(blocked);
        ImGui.SameLine();
        if (Button("Cancel"))
            pane = Pane.Group;
        if (problem != null && name.Length > 0)
            Label(problem, Warning, true);
        else if (raid.ProfileId != null)
            Label("Your confirmed profile stays active. Use the role button in the toolbar to switch.", Muted, true);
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
            Report("Profile created.");
        });
    }

    private void DeleteProfile()
    {
        var entry = profiles.For(Plan.Fight).FirstOrDefault(p => p.Id == saved);
        if (entry == null || ProfileLock != null || showRole)
        {
            pane = Pane.Group;
            return;
        }

        Title("Delete profile?", Danger);
        Label($"{entry.Plan.Fight}  ·  {profiles.DisplayName(entry.Id, entry.Plan.Profile)}", Text, true);
        Label("This removes the saved profile and its assignments from this device.", Muted, true);
        bool active = raid.ProfileId == entry.Id;
        if (active)
            Label("Reminders will stop until you confirm another profile.", Warning, true);
        if (editor.Dirty || Unapplied)
            Label("This will also discard your unsaved edits.", Warning, true);
        if (Button("Cancel"))
            pane = Pane.Group;
        ImGui.SameLine();
        if (DeleteButton("Delete profile"))
            Try(() =>
            {
                profiles.Delete(entry.Id);
                if (active)
                    Stop();
                if (roleProfileId == entry.Id)
                    roleProfileId = null;
                var next = DefaultProfile(entry.Plan.Fight);
                Load(entry.Plan.Fight, next);
                Report("Profile deleted." + (active ? " Reminders are off." : "") +
                    (next == null ? " No saved profiles left for this duty." : ""));
            });
    }

    private void Group()
    {
        var create = "Add profile";
        var blocked = ProfileLock;
        var top = ImGui.GetCursorScreenPos();
        float right = top.X + Space;
        ImGui.SetCursorScreenPos(top + new Vector2(0, 6 * S));
        Title("Group profile");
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
        Label("Profile name", Muted);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##name", ref groupName, 481);
        if (Button("Rename", enabled: groupName != Plan.Profile))
            Try(() => editor.Change(Plan with { Profile = groupName.Trim() }));
        if (groupName == Plan.Profile)
            Hint("Enter a different name first.");
        ImGui.SameLine();
        if (Button("Save a copy", enabled: blocked == null))
            Try(() =>
            {
                if (groupName != Plan.Profile)
                    editor.Change(Plan with { Profile = groupName.Trim() });
                Save(true);
            });
        if (blocked != null)
            Hint(blocked);
        ImGui.SameLine();
        if (Button("Back"))
            Navigate(ReturnToRow);
        var deleteBlocked = blocked ?? (saved == null ? "Select a saved profile first." :
            showRole ? "Finish choosing your position first." : null);
        const string deleteLabel = "Delete profile...";
        float deleteWidth = ImGui.CalcTextSize(deleteLabel).X + ImGui.GetStyle().FramePadding.X * 2;
        if (right - ImGui.GetItemRectMax().X >= deleteWidth + ImGui.GetStyle().ItemSpacing.X)
        {
            ImGui.SameLine();
            ImGui.SetCursorScreenPos(new Vector2(right - deleteWidth, ImGui.GetCursorScreenPos().Y));
        }
        if (DeleteButton(deleteLabel, deleteBlocked == null))
        {
            Report("");
            pane = Pane.DeleteProfile;
            return;
        }
        Hint(deleteBlocked ?? "Check which saved profile will be deleted.");

        Label("Planned jobs", Muted);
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
        Label("All eight positions are shared. Your actual job and level decide which reminders you can see.", Muted, true);
        if (profiles.ReadOnly)
        {
            Label("The saved profile file is unreadable. Restoring keeps the damaged file for recovery.", Warning, true);
            if (Button("Restore last backup", enabled: !combat))
                Try(() =>
                {
                    profiles.RestoreBackup();
                    display = profiles.Display;
                    Report("Backup restored. Select a saved profile in the toolbar.");
                });
            Hint(combat ? "Wait until combat ends to restore the backup." : null);
        }
        ImGui.Separator();
        bool useAct = display.UseAct;
        ImGui.BeginDisabled(combat || profiles.ReadOnly);
        if (ImGui.Checkbox("Sync via ACT or IINACT", ref useAct))
        {
            Try(() => profiles.SetDisplay(display with { UseAct = useAct }));
            display = profiles.Display;
        }
        ImGui.EndDisabled();
        Hint(ProfileLock);
        Label("Optional. Start the WebSocket server in OverlayPlugin or IINACT. Boss casts work on their own.", Muted, true);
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
        Label("My reminders");
        ImGui.SameLine();
        if (!InDuty)
        {
            RightAlign(184 * S);
            ImGui.AlignTextToFramePadding();
            Label("Preview job", Muted);
            ImGui.SameLine();
            if (Choice("previewjob", previewJob, Jobs, out var job, 88 * S))
                previewJob = job;
            Hint($"Simulate a job for {Slot}. Choose Plan to use the group's job.");
        }
        else
            Label($"{Slot} / {MyJob}" + (raid.Visit.FakeMelee ? " · Fake Melee" : ""), Accent);
        ImGui.BeginDisabled(combat || profiles.ReadOnly);
        bool frame = display.Frame, buttonTime = display.ButtonTime, popup = display.Popup;
        ImGui.Checkbox("Frame", ref frame);
        Hint(ProfileLock);
        ImGui.SameLine();
        ImGui.Checkbox("Time on button", ref buttonTime);
        Hint(ProfileLock);
        ImGui.SameLine();
        ImGui.Checkbox("Pop-up", ref popup);
        Hint(ProfileLock);
        if (frame != display.Frame || buttonTime != display.ButtonTime || popup != display.Popup)
        {
            display = display with { Frame = frame, ButtonTime = buttonTime, Popup = popup };
            if (!popup)
                overlay.Stop();
            Try(SaveDisplay);
        }
        if (display.Popup)
        {
            if (Button(overlay.Moving ? "Done moving" : "Move pop-up"))
            {
                if (overlay.Moving)
                {
                    overlay.Stop();
                    Try(SaveDisplay);
                }
                else
                    overlay.Play(skill ?? Actions.Find("Feint", Level)!, display, true);
            }
            Hint(ProfileLock);
            ImGui.SameLine();
            if (Button("Reset position"))
            {
                display = display with { X = .5f, Y = .35f };
                Try(SaveDisplay);
            }
            Hint(ProfileLock);
            if (overlay.Moving)
                Label("Drag the preview or move it with the arrow keys.", Muted, true);
        }
        ImGui.EndDisabled();

        if (!frame && !buttonTime && !popup)
        {
            Label("All reminders are hidden.", Warning);
            return;
        }
        if (skill == null)
            return;

        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var a = p + new Vector2(4, 4) * S;
        var b = a + new Vector2(54, 54) * S;
        dl.AddRectFilled(a, b, U(Back), 7 * S);
        art.Draw(dl, skill, a + new Vector2(3 * S), 48 * S);
        dl.AddRect(a, b, U(Edge), 7 * S);
        if (frame)
            Overlay.Frame(dl, a, b);
        if (buttonTime)
        {
            string key = $"{(display.LeadMs + 999) / 1000} s";
            var size = ImGui.CalcTextSize(key);
            var pos = (a + b - size) / 2;
            var padding = new Vector2(4, 1) * S;
            dl.AddRectFilled(pos - padding, pos + size + padding, U(Back, .9f), 3 * S);
            dl.AddText(pos, U(Warning), key);
        }
        ImGui.Dummy(new Vector2(64, 62) * S);
        ImGui.SameLine();
        ImGui.BeginGroup();
        Label($"{skill.Name} · {Seconds(display.LeadMs)} s to press", Accent, true);
        Label($"{(InDuty ? "Lv." : "Plan Lv.")} {Level} · {Seconds(skill.DurationMs)} s effect · {Seconds(skill.RecastMs)} s recast", Muted, true);
        var clicked = Button(overlay.Preview != null ? "Stop preview" : "Play preview", enabled: !combat && !overlay.Moving);
        if (clicked)
        {
            if (overlay.Preview != null)
                overlay.Stop();
            else
                overlay.Play(skill, display, false);
        }
        Hint(combat ? "Wait until combat ends to preview." :
            overlay.Moving ? "Finish moving the pop-up first." : null);
        ImGui.EndGroup();
        if (!clicked && overlay.Preview is { } playing && !overlay.Moving && !hasButton && (frame || buttonTime))
            Label(MissingButtonHint(playing, playerJob, playerLevel), Warning, true);
    }

    internal static string MissingButtonHint(Skill action, string? job, int level)
    {
        if (!action.Direct)
            return $"{action.Name} replaces another button. Use Pop-up to preview it.";
        if (job == null || !action.Available(job, level))
            return $"Check your equipped job and level. {action.Name} is unavailable.";
        return $"Place {action.Name} directly on a visible hotbar or cross hotbar. Macros are skipped.";
    }
}
