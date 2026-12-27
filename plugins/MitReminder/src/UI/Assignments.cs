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
            Title(L("Assignments", "Einsätze"));
            Label(L("Select an event or add a new one to plan your mitigation.", "Wähle ein Ereignis oder füge eins hinzu."), Muted, true);
            if (Button(L("+ Event", "+ Ereignis")))
                NewEvent();
            if (Plan.Review.Count > 0 && Button(L("Review questions", "Offene Fragen")))
                StartReview();
            DisplayOptions(null);
            return;
        }

        Label($"{row.Hit.Phase} / {row.Time}", Accent);
        ImGui.SameLine();
        Label(row.DamageLabel(German), DamageMarks.ColourFor(row.Icon));
        ImGui.SameLine();
        Label(row.Hit.Kind == "cast" ? "Cast" : row.Type == "—" ? Dash : row.Type, Muted);
        var afterTitle = ImGui.GetCursorPosY();
        ImGui.SameLine();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, Space - 90 * S));
        if (Button(L("Edit event", "Bearbeiten")))
        {
            Navigate(() => BeginEvent(row.Hit));
            return;
        }
        ImGui.SetCursorPosY(afterTitle - 4 * S);
        Title(Short(row.Hit.Name, Math.Max(12, (int)((Space - 95 * S) / (ImGui.GetFontSize() * .78f)))));
        Hint(row.Hit.Name);
        UseTabs(row);
        if (draft == null)
        {
            Label(L("Select a position in this row or add an assignment.", "Wähle einen Platz in der Zeile oder füge einen Einsatz hinzu."), Muted, true);
            if (Button(L("Add for ", "Hinzufügen für ") + Slot, true))
                NewUse(Slot);
            if (row.Pending != 0 && Button(German ? $"Offene Fragen prüfen ({row.Pending})" : $"Review {row.Pending} open question(s)"))
                StartReview(Plan.Review.FindIndex(q => q.Event == row.Hit.Id));
            DisplayOptions(null);
            return;
        }

        Timing(row.Hit, draft.OffsetMs);
        if (editing >= 0 && draft == editor.SelectedUse)
            Advice();
        var skill = Actions.Find(draft.Action, Level);
        draft = Fields(draft, row.Hit, skill);
        bool enabled = draft.Enabled != false;
        if (ImGui.Checkbox(L("Enabled", "Aktiv"), ref enabled))
            draft = draft with { Enabled = enabled };
        if (editing < 0 || draft != editor.SelectedUse)
        {
            ImGui.SameLine();
            if (Button(editing < 0 ? L("Add use", "Hinzufügen") : L("Apply", "Übernehmen"), true, enabled: draft.Action != ""))
                Try(() =>
                {
                    editor.Assign(draft, editing);
                    ResetForms();
                    Report(L("Assignment updated. Save the profile to keep it.", "Einsatz aktualisiert. Speichere das Profil, um die Änderung zu behalten."));
                });
            ImGui.SameLine();
            if (Button(L("Cancel", "Abbrechen")))
                ResetForms();
        }
        else
        {
            ImGui.SameLine();
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, Space - 83 * S));
            if (Button(L("Remove", "Entfernen")))
                ConfirmChange(L("Remove assignment?", "Einsatz entfernen?"), L("Remove", "Entfernen"), () => Try(() =>
                {
                    editor.RemoveUse(editing);
                    ResetForms();
                    Report(L("Assignment removed from the draft.", "Einsatz aus dem Entwurf entfernt."));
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
                if (ImGui.TabItemButton($"{use.Slot}  {DisplayTerm(use.Action)}##{index}"))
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
            Hint(L("Add an assignment to this event.", "Diesem Ereignis einen Einsatz zuweisen."));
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
            Label(L("Recast after the phase change is unconfirmed. The reminder checks it in combat.", "Die Verfügbarkeit nach dem Phasenwechsel wird im Kampf geprüft."), Warning, true);
        else if (!hasTarget)
            Label(L("Planning only. The damage source is uncertain, so this enemy action cannot trigger a reminder.", "Nur zur Planung. Die Schadensquelle ist unklar. Für diese Aktion erscheint kein Hinweis."), Warning, true);
        else if (personal is { Active: true, Job: not null } && !ReminderQueue.CanRemind(personal))
            Label(L("Planning only. This use needs a verified timing, action or target.", "Nur zur Planung. Zeitpunkt, Aktion oder Ziel müssen noch geprüft werden."), Warning, true);
        if (alternative is not { } skill)
            return;
        var note = skill.Name == "Addle" ? L(" Stronger against magic than physical damage.", " Wirkt stärker gegen Magie als gegen physischen Schaden.") : L(" Protects nearby party members.", " Schützt Gruppenmitglieder in der Nähe.");
        Label((German ? $"{skill.De} · {Seconds(skill.DurationMs)} s Dauer · {Seconds(skill.RecastMs)} s Abklingzeit." :
            $"{skill.Name} · {Seconds(skill.DurationMs)} s effect · {Seconds(skill.RecastMs)} s recast.") + note, Muted, true);
        if (Button(German ? $"{skill.De} in Kopie übernehmen" : $"Confirm {skill.Name} in a copy", true, enabled: !combat && !profiles.ReadOnly))
            Try(() =>
            {
                var copy = editor.Adapt(editing, MyJob!, Level);
                var index = editing;
                var id = profiles.Add(copy with { Profile = Short(Plan.Profile, 102) + " · " + Slot + " " + MyJob });
                Load(copy.Fight, profiles.For(copy.Fight).Single(p => p.Id == id));
                editor.SelectUse(index);
                ResetForms();
                Report(L("Copy saved. Confirm it under Role to use it for this visit.", "Kopie gespeichert. Bestätige sie unter Rolle für diesen Besuch."));
            });
        Hint(L("Changes this action and the position's job in a separate profile. Your original stays intact.", "Ändert die Aktion und den Job des Platzes in einer Kopie. Das Original bleibt erhalten."));
    }

    private Assignment Fields(Assignment item, Mechanic hit, Skill? skill)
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
            Field("Position");
            if (Choice("position", item.Slot.Length == 0 ? "Choose position" : item.Slot, Visit.Slots, out var slot))
                item = item with { Slot = slot };
            Field("Offset (s)");
            if (SecondsInput("offset", item.OffsetMs, -60000, 0, out var offset))
                item = item with { OffsetMs = offset };
            Hint(L("Seconds before the event. Use a negative number or zero.", "Sekunden vor dem Ereignis. Nutze eine negative Zahl oder null."));
            Field("Warn (s)");
            ImGui.BeginDisabled(combat || profiles.ReadOnly);
            if (SecondsInput("warn", display.LeadMs, 0, 10000, out var lead))
                display = display with { LeadMs = lead };
            if (ImGui.IsItemDeactivatedAfterEdit())
                Try(SaveDisplay);
            ImGui.EndDisabled();
            Hint(L("Local warning time before the planned press, for every profile.", "Lokaler Vorlauf vor dem Einsatz für alle Profile."));
            Field("Target");
            if (skill?.Target is "ally" or "other")
            {
                if (Choice("target", item.Target ?? "Choose target",
                    Visit.Slots.Where(s => skill.Target == "ally" || s != item.Slot), out var target))
                    item = item with { Target = target };
            }
            else
                Label(skill?.Target switch { "enemy" => L("Enemy", "Gegner"), "nearbyEnemies" => L("Enemies", "Gegner"),
                    "party" => L("Party", "Gruppe"), "self" => L("Self", "Selbst"), _ => Dash }, Muted);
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
        if (!ImGui.BeginCombo("##covers", item.Covers == null ? L("None", "Keine") : $"{item.Covers.Length}" + L(" linked", " verknüpft")))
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
            Label(L("No later hits on this path.", "Keine späteren Treffer in dieser Variante."), Muted);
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
        string first = L("Warn", "Hinweis") + $"  {Seconds(press - display.LeadMs)} s";
        string middle = L("Press", "Einsatz") + $"  {Seconds(press)} s";
        string endLabel = hit.Kind switch { "cast" => "Cast", "preparation" or "custom" => L("Event", "Ereignis"), _ => L("Hit", "Treffer") };
        string last = $"{endLabel}  {Seconds(hit.AtMs)} s";
        if (ImGui.CalcTextSize(first + middle + last).X + 30 * S >= Space)
        {
            first = L("Warn\n", "Hinweis\n") + Seconds(press - display.LeadMs) + " s";
            middle = L("Press\n", "Einsatz\n") + Seconds(press) + " s";
            last = L("Event\n", "Ereignis\n") + Seconds(hit.AtMs) + " s";
        }
        dl.AddText(new(p.X, y + 10 * S), U(Text), first);
        dl.AddText(new(centre - ImGui.CalcTextSize(middle).X / 2, y + 10 * S), U(Accent), middle);
        dl.AddText(new(end - ImGui.CalcTextSize(last).X, y + 10 * S), U(Text), last);
        ImGui.Dummy(new Vector2(Space, 18 * S + ImGui.CalcTextSize(first).Y));
    }
}
