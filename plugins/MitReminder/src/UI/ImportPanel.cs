using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitReminder.Logic;
using static MitReminder.UI.Kit;

namespace MitReminder.UI;

internal sealed partial class Window
{
    private readonly ImportSession import = new();
    private ImportPreview? preview;
    private string input = "";
    private bool incompleteInput;
    private string link = "";
    private string phase = "P1";
    private string? importError;
    private int question;
    private Assignment reviewUse = new("", "", "", 0);
    private readonly Dictionary<Question, string> originals = new(ReferenceEqualityComparer.Instance);

    private void OpenImport()
    {
        CancelPaste();
        overlay.Stop();
        pane = Pane.Import;
        phase = editor.Selected?.Hit.Phase ?? "P1";
        preview = null;
        importError = null;
        Report("");
    }

    private void CancelPaste() => import.Cancel();

    private void ImportBox()
    {
        if (import.Take() is { } result)
        {
            preview = result.Preview;
            importError = result.Error;
            if (result.Text != null)
            {
                input = result.Text;
                incompleteInput = false;
            }
        }
        Title(L("Import a group plan", "Gruppenplan importieren"));
        Label(L("Paste a table, notes or a MitReminder profile. Check every row before saving.", "Füge eine Tabelle, Notizen oder ein MitReminder-Profil ein. Prüfe jede Zeile vor dem Speichern."), Muted, true);
        ImGui.BeginDisabled(combat || import.Busy);
        if (Button(L("Paste", "Einfügen")))
            Try(() =>
            {
                var value = ImGui.GetClipboardText() ?? "";
                Exchange.CheckSize(value);
                input = value;
                incompleteInput = false;
                preview = null;
                importError = null;
            });
        ImGui.SameLine();
        if (Button(L("Clear", "Leeren")))
        {
            input = link = "";
            incompleteInput = false;
            preview = null;
            importError = null;
        }
        ImGui.SameLine();
        Label(Plan.Fight, Accent);
        ImGui.SameLine();
        if (Choice("importphase", phase, EncounterData.For(Plan.Fight).Phases.Select(p => p.Id), out var start, 82 * S))
        {
            phase = start;
            preview = null;
        }
        Hint(L("Starting phase for rows without a phase.", "Startphase für Zeilen ohne Phasenangabe."));
        ImGui.SameLine();
        if (Button(L("Preview", "Vorschau"), preview == null, enabled: input.Length > 0 && !incompleteInput))
            ReadInput(false);

        // A separate paste button checks the full untruncated clipboard, including large shared profiles.
        float height = MathF.Max(96 * S, ImGui.GetContentRegionAvail().Y - 149 * S);
        if (input.Length <= 16000)
        {
            if (ImGui.InputTextMultiline("##sheet", ref input, 65536, new Vector2(-1, height)))
            {
                preview = null;
                importError = null;
                incompleteInput = System.Text.Encoding.UTF8.GetByteCount(input) >= 65530;
            }
        }
        else
        {
            if (ImGui.BeginChild("##large", new Vector2(-1, height), true))
            {
                Label(L("Large plan · showing the first 8,000 characters", "Großer Plan · die ersten 8.000 Zeichen"), Muted, true);
                Label(Short(input, 8000), Text, true);
            }
            ImGui.EndChild();
        }
        Label(L("Pastebin link", "Pastebin-Link"), Muted);
        ImGui.SetNextItemWidth(MathF.Max(60 * S, Space - 90 * S));
        ImGui.InputTextWithHint("##link", "https://pastebin.com/...", ref link, 128);
        ImGui.SameLine();
        if (Button(L("Fetch", "Abrufen"), width: Space, enabled: link.Length > 0))
            ReadInput(true);
        Label(L("Fetch contacts Pastebin and shares your IP with the service. Pasted text stays local.", "Beim Abruf erhält Pastebin deine IP-Adresse. Eingefügter Text bleibt lokal."), Muted, true);
        ImGui.EndDisabled();
        if (Button(import.Busy ? L("Cancel fetch or preview", "Abruf oder Vorschau abbrechen") : L("Back to timeline", "Zurück zum Zeitplan")))
        {
            if (import.Busy)
                CancelPaste();
            else
                ReturnToRow();
        }
    }

    private void ReadInput(bool remote)
    {
        preview = null;
        importError = null;
        _ = import.Begin(remote ? link : input, Plan.Fight, phase, remote ? pastebin.Fetch : null);
    }

    private void PreviewImport()
    {
        Title(L("Import preview", "Importvorschau"));
        if (incompleteInput && !import.Busy)
            Label(L("Use Paste above for large plans so that the full text is checked.", "Nutze bei großen Plänen Einfügen, damit der ganze Text geprüft wird."), Warning, true);
        else if (importError != null)
            Label(importError, Warning, true);
        else if (import.Busy)
            Label(L("Checking the plan...", "Plan wird geprüft..."), Muted);
        else if (preview is not { } parsed)
        {
            Label(L("Each recognised use appears here beside its source. Uncertain rows stay in review.", "Erkannte Einsätze stehen hier neben ihrer Quelle. Unklare Zeilen bleiben zur Prüfung offen."), Muted, true);
            ImGui.Separator();
            Label(L("Example note", "Beispielnotiz"), Muted);
            Label("P1 00:12.600 M1 Feint", Accent);
            Label(L("Include headings for CSV and pasted spreadsheets. Paste a MitReminder profile as JSON to keep event IDs and linked hits.", "Füge CSV und Tabellen mit Überschriften ein. JSON erhält Ereignis-IDs und verknüpfte Treffer."), Muted, true);
        }
        else
        {
            var next = parsed.Plan;
            Label(next.Profile, Accent, true);
            Label($"{Quantity(next.Events.Count, "event")} · {Quantity(next.Uses.Count, "use")} · {next.Review.Count}" + L(" for review", " zu prüfen"), Muted, true);
            if (Button(L("Use as new draft", "Als Entwurf übernehmen"), true, enabled: !combat))
                Switch(() =>
                {
                    Load(next.Fight, null);
                    editor = new Editor(next);
                    editor.Change(next);
                    var lines = parsed.Lines.ToLookup(l => l.Ref);
                    foreach (var q in next.Review)
                        if (lines[q.Ref].FirstOrDefault() is { } line)
                            originals[q] = line.Original;
                    ResetForms();
                    if (next.Review.Count > 0)
                        StartReview();
                    Report(L("Imported into a separate draft. Check the assignments, then save.", "Als eigenen Entwurf importiert. Prüfe die Einsätze und speichere den Plan."));
                });
            ImGui.Separator();
            if (ImGui.BeginTable("##report", 2, ImGuiTableFlags.SizingStretchSame |
                ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY))
            {
                ImGui.TableSetupColumn("Original");
                ImGui.TableSetupColumn(L("Result", "Ergebnis"));
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableHeadersRow();
                foreach (var line in parsed.Lines)
                {
                    ImGui.TableNextColumn();
                    Label(line.Ref, Accent, true);
                    Label(Short(line.Original, 320), Text, true);
                    ImGui.TableNextColumn();
                    Label(line.Result, Muted, true);
                }
                ImGui.EndTable();
            }
        }
    }

    private void StartReview(int index = 0)
    {
        CancelPaste();
        pane = Pane.Review;
        if (Plan.Review.Count == 0)
            return;
        question = Math.Clamp(index, 0, Plan.Review.Count - 1);
        var q = Plan.Review[question];
        reviewUse = new(q.Event ?? "", q.Slot ?? "", q.Action ?? "", q.OffsetMs ?? -3000, q.Target, Covers: q.Covers);
        if (q.Event != null)
            editor.Select(q.Event);
    }

    private void Review()
    {
        Title(L("Review", "Prüfen"));
        if (Button(L("Back", "Zurück")))
            ReturnToRow();
        if (Plan.Review.Count == 0)
        {
            Label(L("No open questions.", "Keine offenen Fragen."), Accent);
            return;
        }
        ImGui.SameLine();
        if (Button(L("Previous", "Zurück"), enabled: question > 0))
            StartReview(question - 1);
        ImGui.SameLine();
        if (Button(L("Next", "Weiter"), enabled: question + 1 < Plan.Review.Count))
            StartReview(question + 1);
        ImGui.SameLine();
        Label($"{question + 1} / {Plan.Review.Count}", Muted);
        var q = Plan.Review[question];
        Label(q.Ref, Accent, true);
        if (originals.TryGetValue(q, out var original))
            Label(Short(original, 480), Text, true);
        Label(q.Reason, Warning, true);
        if (q.Action != null)
            Label(q.Action, Muted, true);

        var selected = editor.Rows.FirstOrDefault(e => e.Hit.Id == reviewUse.Event);
        static string Describe(EventRow e) => $"{e.Hit.Phase} / {e.Time} · {e.Hit.Name}";
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##event", selected == null ? L("Choose an event", "Ereignis wählen") : Describe(selected)))
        {
            foreach (var row in editor.Rows)
            {
                ImGui.PushID(row.Hit.Id);
                if (ImGui.Selectable(Describe(row).Replace("##", "# #"), row == selected))
                {
                    selected = row;
                    editor.Select(row.Hit.Id);
                    reviewUse = reviewUse with { Event = row.Hit.Id, Covers = null };
                }
                Hint(row.Hit.Id);
                ImGui.PopID();
            }
            ImGui.EndCombo();
        }
        if (selected == null)
        {
            Label(L("Choose the matching event, or add an event in the timeline and return here.", "Wähle das passende Ereignis oder lege zuerst eins im Zeitplan an."), Muted, true);
        }
        else
        {
            Timing(selected.Hit, reviewUse.OffsetMs);
            reviewUse = Fields(reviewUse, selected.Hit, Actions.Find(reviewUse.Action, Level));
            if (LinkEarlier(selected.Hit))
                return;
            if (q.OffsetMs == null)
                Label(L("Check the proposed offset before confirming.", "Prüfe den Versatz vor dem Bestätigen."), Warning, true);
            if (Button(L("Confirm use", "Einsatz bestätigen"), true, enabled: reviewUse.Action.Length > 0 && reviewUse.Slot.Length > 0))
            {
                Resolve(reviewUse);
                return;
            }
        }
        if (Button(L("Dismiss question", "Frage verwerfen")))
            ConfirmChange(L("Dismiss question?", "Frage verwerfen?"), L("Dismiss", "Verwerfen"), () => Resolve(null));
        Hint(L("Remove this question without adding a use.", "Frage ohne neuen Einsatz entfernen."));
    }

    private bool LinkEarlier(Mechanic hit)
    {
        if (reviewUse.Slot == "" || hit.Kind is "cast" or "preparation")
            return false;
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##linkToUse", L("Link to an earlier use", "Mit früherem Einsatz verbinden")))
            return false;
        int selected = -1;
        int count = 0;
        for (int i = 0; i < editor.Checks.Length; i++)
        {
            var origin = editor.Checks[i];
            if (!origin.Active || origin.Use.Slot != reviewUse.Slot || !PlanRules.CanCover(origin.Hit, hit) ||
                (reviewUse.Action.Length != 0 && origin.Use.Action != reviewUse.Action))
                continue;
            count++;
            ImGui.PushID(i);
            if (ImGui.Selectable($"{DisplayTerm(origin.Use.Action)} · {Seconds(origin.Press)} s · {origin.Hit.Name.Replace("##", "# #")}"))
                selected = i;
            ImGui.PopID();
        }
        if (count == 0)
            Label(L("No matching earlier use.", "Kein passender früherer Einsatz."), Muted);
        ImGui.EndCombo();
        if (selected < 0)
            return false;
        Try(() =>
        {
            editor.ResolveLink(question, selected, hit.Id);
            AfterReview();
        });
        return true;
    }

    private void Resolve(Assignment? assignment) => Try(() =>
    {
        editor.Resolve(question, assignment);
        AfterReview();
    });

    private void AfterReview()
    {
        if (Plan.Review.Count == 0)
            ReturnToRow();
        else
            StartReview(question);
        Report(L("Review updated. Save the draft to keep the change.", "Prüfung aktualisiert. Speichere den Entwurf, um die Änderung zu behalten."));
    }
}
