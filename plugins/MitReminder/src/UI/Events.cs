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
        Title(exists ? L("Edit event", "Bearbeiten") : L("New event", "Neues Ereignis"));
        Label("Name", Muted);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##eventName", L("Name of the mechanic", "Name der Mechanik"), ref eventName, 481);
        Label(L("Phase and time (mm:ss.fff)", "Phase und Zeit (mm:ss.fff)"), Muted);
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
                Label(L("This phase has no timing data. Choose a supported phase.", "Für diese Phase fehlen Zeitdaten. Wähle eine unterstützte Phase."), Warning, true);
            else
            {
                Label(L("Check all event times in ", "Prüfe alle Zeiten in ") + hit.Phase + L(" against the expected origin.", " anhand des erwarteten Phasenbeginns."), Warning, true);
                Label(known.Origin, Muted, true);
                if (Button(L("Use this origin for all of ", "Phasenbeginn übernehmen für ") + hit.Phase))
                    Try(() => editor.Change(Plan with { PhaseStarts = new(Plan.PhaseStarts ?? []) { [hit.Phase] = known.Origin } }));
            }
        }
        Label(L("Event type", "Ereignistyp"), Muted);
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
            Label(L("Damage", "Schaden"), Muted);
            if (Choice("damage", hit.DamageType ?? "unknown", PlanRules.DamageTypes, out var damage))
                hit = hit with { DamageType = damage };
            if (hit.Kind == "raidwide")
                hit = hit with { Area = "aoe" };
            else
            {
                Label(L("Area", "Bereich"), Muted);
                if (Choice("area", hit.Area ?? "unknown", PlanRules.Areas, out var area))
                    hit = hit with { Area = area };
            }
        }
        Label(L("Branch (optional)", "Variante (optional)"), Muted);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##branch", L("e.g. left", "z. B. links"), ref branch, 65);
        if (branch.Length != 0)
            Label(L("Branch-specific assignments stay off until the variant is certain.", "Die Einsätze bleiben deaktiviert, bis die Variante feststeht."), Warning, true);
        Label("ID · " + hit.Id, Muted, true);
        pendingHit = hit;
        if (Button(exists ? L("Apply event", "Übernehmen") : L("Add event", "Hinzufügen"), true))
            Try(() =>
            {
                if (!Import.TryTime(eventTime.Trim(), out int time))
                    throw new InvalidDataException(L("Enter a time from 00:00.000 to 60:00.000.", "Gib eine Zeit von 00:00.000 bis 60:00.000 ein."));
                editor.Edit(hit with { Name = eventName.Trim(), AtMs = time, Branch = branch.Length == 0 ? null : branch });
                ReturnToRow();
                Report(L("Event updated in the draft.", "Ereignis im Entwurf aktualisiert."));
            });
        ImGui.SameLine();
        if (Button(L("Cancel", "Abbrechen")))
            ReturnToRow();
        if (exists)
        {
            ImGui.SameLine();
            if (Button(L("Remove", "Entfernen")))
                ConfirmChange(L("Remove event?", "Ereignis entfernen?"), L("Remove", "Entfernen"), () => Try(() =>
                {
                    editor.RemoveEvent(hit.Id);
                    ReturnToRow();
                    Report(L("Event removed from the draft.", "Ereignis aus dem Entwurf entfernt."));
                }));
        }
    }
}
