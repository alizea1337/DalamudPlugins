using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window
{
    private string groupName = "";
    private static readonly string[] Jobs = ["Plan", .. PlanRules.Jobs];
    private static readonly string[] GroupJobs = ["Unassigned", .. PlanRules.Jobs];

    private void ShowGroup()
    {
        CancelPaste();
        groupName = Plan.Profile;
        pane = Pane.Group;
    }

    private void Group()
    {
        Title("Group profile");
        Label("Profile name", Muted);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##name", ref groupName, 481);
        if (Button("Rename", enabled: groupName != Plan.Profile))
            Try(() => editor.Change(Plan with { Profile = groupName.Trim() }));
        ImGui.SameLine();
        if (Button("Save a copy", true, enabled: !combat && !profiles.ReadOnly))
            Try(() =>
            {
                if (groupName != Plan.Profile)
                    editor.Change(Plan with { Profile = groupName.Trim() });
                Save(true);
            });
        ImGui.SameLine();
        if (Button("Back"))
            Navigate(ReturnToRow);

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
        }
        ImGui.Separator();
        bool useAct = display.UseAct;
        ImGui.BeginDisabled(combat || profiles.ReadOnly);
        if (ImGui.Checkbox("Use local ACT logs for sync", ref useAct))
        {
            Try(() => profiles.SetDisplay(display with { UseAct = useAct }));
            display = profiles.Display;
        }
        ImGui.EndDisabled();
        Label("Optional. Reads new FFXIV network log lines during combat. Boss casts work without ACT.", Muted, true);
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
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, Space - 184 * S));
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
        ImGui.SameLine();
        ImGui.Checkbox("Time on button", ref buttonTime);
        ImGui.SameLine();
        ImGui.Checkbox("Pop-up", ref popup);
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
            ImGui.SameLine();
            if (Button("Reset position"))
            {
                display = display with { X = .5f, Y = .35f };
                Try(SaveDisplay);
            }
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
        Label($"{skill.Name} · {Seconds(display.LeadMs)} s to press", Accent, true);
        Label($"Lv. {Level} · {Seconds(skill.DurationMs)} s effect · {Seconds(skill.RecastMs)} s recast", Muted, true);
        if (Button(overlay.Preview != null ? "Stop preview" : "Play preview", enabled: !combat && !overlay.Moving))
        {
            if (overlay.Preview != null)
                overlay.Stop();
            else
                overlay.Play(skill, display, false);
        }
        ImGui.EndGroup();
        if (overlay.Preview != null && !overlay.Moving && !hasButton && (frame || buttonTime))
            Label("No matching visible button. Check the active bar, job and direct action. Macros are skipped.", Warning, true);
    }
}
