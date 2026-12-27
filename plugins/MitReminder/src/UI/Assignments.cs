using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window
{
    private Assignment? draft;
    private int editing = -1;
    private string previewJob = "Plan";
    private (Plan Plan, int Index, string Slot, string? Job, int Level)? checkedFor;
    private Planned? personal;
    private bool hasTarget;
    private Skill? alternative;

    private bool InDuty => raid.Visit.Fight?.Code == Plan.Fight && raid.Visit.Slot != null;
    private int Level => InDuty ? Math.Min(Encounter.Find(Plan.Fight)!.Level, raid.Level) : Encounter.Find(Plan.Fight)!.Level;
    private string? MyJob => InDuty ? raid.Job : previewJob != "Plan" ? previewJob : Plan.Jobs?.GetValueOrDefault(Slot);

    private void ResetForms()
    {
        editing = editor.UseIndex;
        draft = editor.SelectedUse;
        checkedFor = null;
        pendingHit = null;
        groupName = Plan.Profile;
    }

    private void NewUse(string slot)
    {
        if (editor.Selected is not { } row)
            return;
        var job = slot == Slot ? MyJob : Plan.Jobs?.GetValueOrDefault(slot);
        var skill = Actions.PartyMitigation(job) ?? slot switch
        {
            "MT" or "OT" when job == null => "Reprisal",
            "M1" or "M2" when job == null => "Feint",
            _ => ""
        };
        editing = -1;
        draft = new(row.Hit.Id, slot, skill, row.Hit.Kind is "custom" or "cast" ? 0 : -3000);
    }

    private void Details()
    {
        if (editor.Selected is not { } row)
        {
            Title("Assignments");
            Label("Select an event or add a new one to plan your mitigation.", Muted, true);
            if (Button("+ Event"))
                NewEvent();
            DisplayOptions(null);
            return;
        }

        Label($"{row.Hit.Phase} / {row.Time}", Accent);
        ImGui.SameLine();
        Label(row.Damage, DamageMarks.ColourFor(row.Icon));
        ImGui.SameLine();
        Label(row.Hit.Kind == "cast" ? "Cast" : row.Type == "—" ? Dash : row.Type, Muted);
        var afterTitle = ImGui.GetCursorPosY();
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, Space - 90 * S));
        if (Button("Edit event"))
        {
            Navigate(() => BeginEvent(row.Hit));
            return;
        }
        ImGui.SetCursorPosY(afterTitle - 4 * S);
        Title(Short(row.Hit.Name, Math.Max(12, (int)((Space - 95 * S) / (ImGui.GetFontSize() * .78f)))));
        Hint(row.Hit.Name);
        UseTabs(row);
        if (row.Pending > 0 || row.Notes > 0)
            ReviewButtons(row);
        if (draft == null)
        {
            Label("Select a position in this row or add an assignment.", Muted, true);
            if (Button("Add for " + Slot, true))
                NewUse(Slot);
            DisplayOptions(null);
            return;
        }

        Timing(row.Hit, draft.OffsetMs);
        if (editing >= 0 && draft == editor.SelectedUse)
            Advice();
        draft = Fields(draft, row.Hit);
        var skill = Actions.Find(draft.Action, Level);
        string? missing = MissingField(draft, skill);
        if (missing != null)
            Label(missing, Warning, true);
        bool enabled = draft.Enabled != false;
        if (ImGui.Checkbox("Enabled", ref enabled))
            draft = draft with { Enabled = enabled };
        if (editing < 0 || draft != editor.SelectedUse)
        {
            ImGui.SameLine();
            if (Button(editing < 0 ? "Add use" : "Apply", true, enabled: missing == null))
                Try(() =>
                {
                    editor.Assign(draft, editing);
                    ResetForms();
                    Report("Assignment updated. Save the profile to keep it.");
                });
            if (missing != null) Hint(missing);
            ImGui.SameLine();
            if (Button("Cancel"))
                ResetForms();
        }
        else
        {
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, Space - 83 * S));
            if (Button("Remove"))
                ConfirmChange("Remove assignment?", "Remove", () => Try(() =>
                {
                    editor.RemoveUse(editing);
                    ResetForms();
                    Report("Assignment removed from the draft.");
                }));
        }
        DisplayOptions(skill);
    }

    private void UseTabs(EventRow row)
    {
        if (ImGui.BeginTabBar("##assigned", ImGuiTabBarFlags.FittingPolicyScroll))
        {
            foreach (var index in row.Uses)
            {
                var use = Plan.Uses[index];
                ImGui.PushStyleColor(ImGuiCol.Text, Colour(Role(use.Slot)));
                if (ImGui.TabItemButton($"{use.Slot}  {use.Action}##{index}"))
                    Navigate(() =>
                    {
                        editor.SelectUse(index);
                        ResetForms();
                    });
                ImGui.PopStyleColor();
                if (index == editing)
                {
                    var a = ImGui.GetItemRectMin();
                    var b = ImGui.GetItemRectMax();
                    ImGui.GetWindowDrawList().AddLine(new(a.X, b.Y), b, U(Accent), 2 * S);
                }
            }
            if (ImGui.TabItemButton("+##use", ImGuiTabItemFlags.Trailing))
                Navigate(() => NewUse(Slot));
            Hint("Add an assignment to this event.");
            ImGui.EndTabBar();
        }
    }

    private void Advice()
    {
        var key = (Plan, editing, Slot, MyJob, Level);
        if (checkedFor != key)
        {
            checkedFor = key;
            var mine = Plan.Uses[editing].Slot == Slot && MyJob != null;
            personal = mine ? Planner.Check(Plan, Slot, MyJob, Level)[editing] : editor.Checks[editing];
            hasTarget = EncounterData.For(Plan.Fight).HasTarget(personal);
            alternative = mine && personal.Problem != null ? Planner.Suggest(Plan, editing, MyJob!, Level) : null;
        }
        if (personal?.Problem is { } problem)
            Label(problem, Warning, true);
        else if (personal?.CheckRecast == true && hasTarget)
            Label("Recast after the phase change is unconfirmed. The reminder checks it in combat.", Warning, true);
        else if (!hasTarget)
            Label("Planning only. The damage source is uncertain, so this enemy action cannot trigger a reminder.", Warning, true);
        else if (personal is { Active: true, Job: not null } && !ReminderQueue.CanRemind(personal))
            Label("Planning only. This use needs a verified timing, action or target.", Warning, true);
        if (alternative is not { } skill)
            return;
        var note = skill.Name == "Addle" ? " Stronger against magic than physical damage." : " Protects nearby party members.";
        Label($"{skill.Name} · {Seconds(skill.DurationMs)} s effect · {Seconds(skill.RecastMs)} s recast.{note}", Muted, true);
        if (Button($"Confirm {skill.Name} in a copy", true, enabled: !combat && !profiles.ReadOnly))
            Try(() =>
            {
                var copy = editor.Adapt(editing, MyJob!, Level);
                var index = editing;
                var id = profiles.Add(copy with { Profile = Short(Plan.Profile, 102) + " · " + Slot + " " + MyJob });
                Load(copy.Fight, profiles.For(copy.Fight).Single(p => p.Id == id));
                editor.SelectUse(index);
                ResetForms();
                Report("Copy saved. Confirm it under Role to use it for this visit.");
            });
        Hint("Changes this action and the position's job in a separate profile. Your original stays intact.");
    }

    private static string? MissingField(Assignment item, Skill? skill)
    {
        if (item.Event.Length == 0)
            return "Choose the matching event.";
        if (item.Action.Length == 0)
            return "Choose an action.";
        if (item.Slot.Length == 0)
            return "Choose who uses the action.";
        if (skill == null || skill.ValidTarget(item))
            return null;
        return skill.Target switch
        {
            "other" => "Choose another party member as the target.",
            "ally" => "Choose who receives the action. You can also choose yourself.",
            _ => "Clear the party target for this action."
        };
    }

    private static Assignment TargetPicker(Assignment item, Skill? skill)
    {
        if (skill?.Target is "ally" or "other")
        {
            if (Choice("target", item.Target ?? "Choose target",
                Visit.Slots.Where(s => skill.Target == "ally" || s != item.Slot), out var target))
                return item with { Target = target };
        }
        else if (item.Target != null)
        {
            if (Button("Clear target"))
                return item with { Target = null };
        }
        else
            Label(skill?.Target switch { "enemy" => "Enemy", "nearbyEnemies" => "Enemies",
                "party" => "Party", "self" => "Self", _ => Dash }, Muted);
        return item;
    }

    private Assignment Fields(Assignment item, Mechanic hit)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6, 5) * S);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6, 4) * S);
        float width = LabelWidth(FieldNames);
        void Field(string name)
        {
            ImGui.TableNextColumn();
            FieldLabel(name, width, Muted);
        }
        if (ImGui.BeginTable("##fields", Space >= 2 * (width + 128 * S) ? 2 : 1, ImGuiTableFlags.SizingStretchSame))
        {
            Field("Action");
            if (Choice("action", item.Action.Length == 0 ? "Choose action" : item.Action, ActionNames, out var action))
                item = item with { Action = action, Target = null };
            var skill = Actions.Find(item.Action, Level);
            Field("Position");
            if (Choice("position", item.Slot.Length == 0 ? "Choose position" : item.Slot, Visit.Slots, out var slot))
                item = item with { Slot = slot, Target = skill?.Target == "other" && slot == item.Target ? null : item.Target };
            Field("Offset (s)");
            if (SecondsInput("offset", item.OffsetMs, -60000, 0, out var offset))
                item = item with { OffsetMs = offset };
            Hint("Seconds before the event. Use a negative number or zero.");
            if (pane != Pane.Review)
            {
                Field("Warn (s)");
                ImGui.BeginDisabled(combat || profiles.ReadOnly);
                if (SecondsInput("warn", display.LeadMs, 0, 10000, out var lead))
                    display = display with { LeadMs = lead };
                if (ImGui.IsItemDeactivatedAfterEdit())
                    Try(SaveDisplay);
                ImGui.EndDisabled();
                Hint("Local warning time before the planned press, for every profile.");
            }
            Field("Target");
            item = TargetPicker(item, skill);
            Field("Also covers");
            item = Covers(item, hit);
            ImGui.EndTable();
        }
        ImGui.PopStyleVar(2);
        return item;
    }

    private static readonly string[] ActionNames = Actions.All.Select(s => s.Name).Order().ToArray();

    private static readonly string[] FieldNames = ["Action", "Position", "Offset (s)", "Warn (s)", "Target", "Also covers"];

    private Assignment Covers(Assignment item, Mechanic hit)
    {
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##covers", item.Covers == null ? "None" : $"{item.Covers.Length}" + " linked"))
            return item;
        int eligible = 0;
        foreach (var candidate in editor.Rows)
        {
            var next = candidate.Hit;
            if (!PlanRules.CanCover(hit, next))
                continue;
            eligible++;
            bool check = item.Covers?.Contains(next.Id) == true;
            ImGui.PushID(next.Id);
            if (ImGui.Checkbox(candidate.Time + " · " + next.Name.Replace("##", "# #"), ref check))
            {
                var links = item.Covers?.ToList() ?? [];
                if (check)
                    links.Add(next.Id);
                else
                    links.Remove(next.Id);
                item = item with { Covers = links.Count > 0 ? links.ToArray() : null };
            }
            ImGui.PopID();
        }
        if (eligible == 0)
            Label("No later hits on this path.", Muted);
        ImGui.EndCombo();
        return item;
    }

    private static bool SecondsInput(string id, int value, int min, int max, out int ms)
    {
        float seconds = value / 1000f;
        ImGui.SetNextItemWidth(-1);
        var changed = ImGui.InputFloat("##" + id, ref seconds, .1f, 1, "%.3f");
        ms = float.IsFinite(seconds) ? (int)Math.Clamp(MathF.Round(seconds * 1000), min, max) : value;
        return changed && ms != value;
    }

    private static string Seconds(int ms) => (ms / 1000m).ToString("0.###");

    private void Timing(Mechanic hit, int offset)
    {
        int press = hit.AtMs + offset;
        var p = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var end = p.X + Space;
        var centre = (p.X + end) / 2;
        float y = p.Y + 6 * S;
        dl.AddLine(new(p.X + 7 * S, y), new(centre, y), U(Accent), 1.6f * S);
        dl.AddLine(new(centre, y), new(end - 7 * S, y), U(Warning), 1.6f * S);
        dl.AddCircleFilled(new(p.X + 7 * S, y), 5 * S, U(0x9FCAFF));
        dl.AddCircleFilled(new(end - 7 * S, y), 5 * S, U(Warning));
        dl.AddQuadFilled(new(centre, y - 7 * S), new(centre + 7 * S, y),
            new(centre, y + 7 * S), new(centre - 7 * S, y), U(Accent));
        string first = "Warn" + $"  {Seconds(press - display.LeadMs)} s";
        string middle = "Press" + $"  {Seconds(press)} s";
        string endLabel = hit.Kind switch { "cast" => "Cast", "preparation" or "custom" => "Event", _ => "Hit" };
        string last = $"{endLabel}  {Seconds(hit.AtMs)} s";
        if (ImGui.CalcTextSize(first + middle + last).X + 30 * S >= Space)
        {
            first = "Warn\n" + Seconds(press - display.LeadMs) + " s";
            middle = "Press\n" + Seconds(press) + " s";
            last = "Event\n" + Seconds(hit.AtMs) + " s";
        }
        dl.AddText(new(p.X, y + 10 * S), U(Text), first);
        dl.AddText(new(centre - ImGui.CalcTextSize(middle).X / 2, y + 10 * S), U(Accent), middle);
        dl.AddText(new(end - ImGui.CalcTextSize(last).X, y + 10 * S), U(Text), last);
        ImGui.Dummy(new Vector2(Space, 18 * S + ImGui.CalcTextSize(first).Y));
    }
}
