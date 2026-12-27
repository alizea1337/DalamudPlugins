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
    private int previewDecisions;
    // Saving clones the plan. Row references stay stable until a different plan is loaded.
    // Keep pasted source text local to this editing session, outside the shared profile.
    private readonly Dictionary<string, string> originals = [];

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
            if (preview is { Plan: var plan })
                previewDecisions = Enumerable.Range(0, plan.Review.Count).Count(i => !ReviewItem.From(plan, i).IsNote);
            importError = result.Error;
            if (result.Text != null)
            {
                input = result.Text;
                incompleteInput = false;
            }
        }
        Title("Import a group plan");
        Label("Paste a table, notes or a MitReminder profile. Check every row before saving.", Muted, true);
        string? blocked = combat ? "Wait until combat ends to import a plan." :
            import.Busy ? "Wait for the current import or cancel it first." : null;
        ImGui.BeginDisabled(blocked != null);
        if (Button("Paste"))
            Try(() =>
            {
                var value = ImGui.GetClipboardText() ?? "";
                Exchange.CheckSize(value);
                input = value;
                incompleteInput = false;
                preview = null;
                importError = null;
            });
        Hint(blocked);
        ImGui.SameLine();
        if (Button("Clear"))
        {
            input = link = "";
            incompleteInput = false;
            preview = null;
            importError = null;
        }
        Hint(blocked);
        ImGui.SameLine();
        Label(Plan.Fight, Accent);
        ImGui.SameLine();
        if (Choice("importphase", phase, EncounterData.For(Plan.Fight).Phases.Select(p => p.Id), out var start, 82 * S))
        {
            phase = start;
            preview = null;
        }
        Hint(blocked ?? "Starting phase for rows without a phase.");
        ImGui.SameLine();
        if (Button("Preview", preview == null, enabled: input.Length > 0 && !incompleteInput))
            ReadInput(false);
        Hint(blocked ?? (incompleteInput ? "Use Paste to read the full clipboard." :
            input.Length == 0 ? "Paste a plan or enter a table first." : null));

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
            Hint(blocked);
        }
        else
        {
            if (ImGui.BeginChild("##large", new Vector2(-1, height), true))
            {
                Label("Large plan · showing the first 8,000 characters", Muted, true);
                Label(Short(input, 8000), Text, true);
            }
            ImGui.EndChild();
        }
        Label("Pastebin link", Muted);
        ImGui.SetNextItemWidth(MathF.Max(60 * S, Space - 90 * S));
        ImGui.InputTextWithHint("##link", "https://pastebin.com/...", ref link, 128);
        Hint(blocked);
        ImGui.SameLine();
        if (Button("Fetch", width: Space, enabled: link.Length > 0))
            ReadInput(true);
        Hint(blocked ?? (link.Length == 0 ? "Enter the Pastebin link first." : null));
        Label("Fetch contacts Pastebin and shares your IP with the service. Pasted text stays local.", Muted, true);
        ImGui.EndDisabled();
        if (Button(import.Busy ? "Cancel fetch or preview" : "Back to timeline"))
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
        Title("Import preview");
        if (incompleteInput && !import.Busy)
            Label("Use Paste above for large plans so that the full text is checked.", Warning, true);
        else if (importError != null)
            Label(importError, Warning, true);
        else if (import.Busy)
            Label("Checking the plan...", Muted);
        else if (preview is not { } parsed)
        {
            Label("Check the imported uses here. You can save the plan with open questions and notes.", Muted, true);
            ImGui.Separator();
            Label("Example note", Muted);
            Label("P1 00:12.600 M1 Feint", Accent);
            Label("Include headings for CSV and pasted spreadsheets. Paste a MitReminder profile as JSON to keep event IDs and linked hits.", Muted, true);
        }
        else
        {
            var next = parsed.Plan;
            Label(next.Profile, Accent, true);
            Label($"{Quantity(next.Events.Count, "event")} · {Quantity(next.Uses.Count, "use")}", Muted, true);
            if (next.Review.Count > 0)
                Label($"{ReviewLabel(false, previewDecisions)} · {ReviewLabel(true, next.Review.Count - previewDecisions)}", Muted, true);
            if (Button("Use as new draft", true, enabled: !combat))
                Switch(() =>
                {
                    Load(next.Fight, null);
                    editor = new Editor(next);
                    editor.Change(next);
                    var lines = parsed.Lines.ToLookup(l => l.Ref);
                    foreach (var q in next.Review)
                        if (lines[q.Ref].FirstOrDefault() is { } line && line.Original != (q.Action ?? q.Event ?? "Question"))
                            originals[q.Ref] = line.Original;
                    ResetForms();
                    if (editor.Decisions > 0)
                        StartReview();
                    Report("Imported into a separate draft. Check the assignments, then save.");
                });
            Hint(combat ? "Wait until combat ends to open the draft." : null);
            ImGui.Separator();
            if (ImGui.BeginTable("##report", 2, ImGuiTableFlags.SizingStretchSame |
                ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY))
            {
                ImGui.TableSetupColumn("Original");
                ImGui.TableSetupColumn("Result");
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
}
