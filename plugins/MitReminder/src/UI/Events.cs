using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window
{
    private Mechanic? pendingHit;
    private string eventName = "";
    private string eventTime = "";
    private string branch = "";

    private void NewEvent()
    {
        var current = editor.Selected?.Hit;
        BeginEvent(new Mechanic("custom-" + Guid.NewGuid().ToString("N"), current?.Phase ?? "P1",
            current?.AtMs ?? 0, "", "custom", "unknown", "unknown"));
    }

    private void BeginEvent(Mechanic hit)
    {
        pendingHit = hit;
        eventName = hit.Name;
        eventTime = $"{hit.AtMs / 60000:00}:{hit.AtMs / 1000 % 60:00}.{hit.AtMs % 1000:000}";
        branch = hit.Branch ?? "";
        pane = Pane.Event;
    }

    private void EditEvent()
    {
        if (pendingHit is not { } hit)
        {
            ReturnToRow();
            return;
        }
        bool exists = Plan.Events.Any(e => e.Id == hit.Id);
        Title(exists ? "Edit event" : "New event");
        Label("Name", Muted);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##eventName", "Name of the mechanic", ref eventName, 481);
        Label("Phase and time (mm:ss.fff)", Muted);
        var origins = Plan.PhaseStarts?.Keys.AsEnumerable() ?? [];
        if (Choice("phase", hit.Phase, origins.Prepend("P1").Distinct(), out var phase, 86 * S))
            hit = hit with { Phase = phase };
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##time", ref eventTime, 16);
        Label(Plan.PhaseStarts?.GetValueOrDefault(hit.Phase) ?? "Confirmed pull", Muted, true);
        var data = EncounterData.For(Plan.Fight);
        if (!data.UsesOrigin(Plan, hit.Phase))
        {
            var known = data.Phases.FirstOrDefault(p => p.Id == hit.Phase);
            if (known == null)
                Label("This phase has no timing data. Choose a supported phase.", Warning, true);
            else
            {
                Label("Check all event times in " + hit.Phase + " against the expected origin.", Warning, true);
                Label(known.Origin, Muted, true);
                if (Button("Use this origin for all of " + hit.Phase))
                    Try(() => editor.Change(Plan with { PhaseStarts = new(Plan.PhaseStarts ?? []) { [hit.Phase] = known.Origin } }));
            }
        }
        Label("Event type", Muted);
        if (Choice("kind", hit.Kind, PlanRules.Kinds, out var kind))
            hit = hit with { Kind = kind };
        if (hit.Kind is "cast" or "preparation")
        {
            hit = hit with { DamageType = "none", Area = "none" };
            if (hit.Kind == "preparation")
                eventTime = "00:00.000";
        }
        else
        {
            Label("Damage", Muted);
            if (Choice("damage", hit.DamageType ?? "unknown", PlanRules.DamageTypes, out var damage))
                hit = hit with { DamageType = damage };
            if (hit.Kind == "raidwide")
                hit = hit with { Area = "aoe" };
            else
            {
                Label("Area", Muted);
                if (Choice("area", hit.Area ?? "unknown", PlanRules.Areas, out var area))
                    hit = hit with { Area = area };
            }
        }
        Label("Branch (optional)", Muted);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##branch", "e.g. left", ref branch, 65);
        if (branch.Length != 0)
            Label("Branch-specific assignments stay off until the variant is certain.", Warning, true);
        Label("ID · " + hit.Id, Muted, true);
        pendingHit = hit;
        if (Button(exists ? "Apply event" : "Add event", true))
            Try(() =>
            {
                if (!Import.TryTime(eventTime.Trim(), out int time))
                    throw new InvalidDataException("Enter a time from 00:00.000 to 60:00.000.");
                editor.Edit(hit with { Name = eventName.Trim(), AtMs = time, Branch = branch.Length == 0 ? null : branch });
                ReturnToRow();
                Report("Event updated in the draft.");
            });
        ImGui.SameLine();
        if (Button("Cancel"))
            ReturnToRow();
        if (exists)
        {
            ImGui.SameLine();
            if (Button("Remove"))
                ConfirmChange("Remove event?", "Remove", () => Try(() =>
                {
                    editor.RemoveEvent(hit.Id);
                    ReturnToRow();
                    Report("Event removed from the draft.");
                }));
        }
    }
}
