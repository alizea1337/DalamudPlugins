using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Logbook.Logic;
using Provenance.Modules.Logbook.Run;

namespace Provenance.Modules.Logbook.UI;

internal sealed class LogbookPage(CoreContext core, LogbookModule module) : Page(core), ICompactView, IPlanSection
{
    private static readonly string[] Tabs = ["Crafting", "Gathering", "Fishing"];
    private const int PageSize = 10;
    private int tab, page;
    private string filter = "";
    private LogProgress? lastSnapshot;
    private IReadOnlyList<LogEntry> filtered = [];
    private string? startProblem;
    private LogbookRun Run => module.Run;
    private LogKind Selected => (LogKind)tab;

    public override string Title => "Logbook";
    public override FontAwesomeIcon Icon => FontAwesomeIcon.BookOpen;
    public override (Vector4 Color, bool Pulse)? Live => Run.Active ? (Run.Paused ? Palette.Warn : Palette.Accent, Run.Working) : null;
    public override (string Text, Vector4 Color)? Status => Run.Active
        ? (Run.Paused ? "Paused" : Run.Pausing ? "Pausing" : "Running", Run.Paused ? Palette.Warn : Palette.Accent) : null;

    public override IEnumerable<FooterAction> Actions => ActionsFor(Selected);

    private IEnumerable<FooterAction> ActionsFor(LogKind kind)
    {
        if (!Run.Active)
        {
            var progress = module.Preview(kind);
            var hint = !module.LoggedIn ? "Log in to read your log."
                : progress == null ? "Reading your log."
                : progress.CanStart ? $"Work on missing {Tabs[(int)kind].ToLowerInvariant()} entries available to Logbook."
                : progress.MissingElsewhere > 0 ? "The remaining catches require an Ocean Fishing voyage."
                : progress.Unread > 0 || progress.Total == 0 ? "The game has supplied no missing entries to work on." : "This log is complete.";
            yield return new("Start missing entries", Ui.Kind.Primary, FontAwesomeIcon.Play, () => OnFramework(() =>
            {
                startProblem = Run.Start(kind);
                if (startProblem != null) Services.Chat.PrintError("[Provenance] " + startProblem);
            }), Enabled: progress?.CanStart == true, Tooltip: hint);
            yield break;
        }
        yield return new("Stop", Ui.Kind.Danger, FontAwesomeIcon.Stop, () => OnFramework(() => Run.Stop()));
        if (Run.Paused) yield return new("Resume", Ui.Kind.Primary, FontAwesomeIcon.Play, () => OnFramework(Run.Resume));
        else yield return new("Pause", Ui.Kind.Secondary, FontAwesomeIcon.Pause, () => OnFramework(Run.Pause),
            Enabled: !Run.Pausing, Tooltip: Run.Pausing ? "Finishing the current action." : "Pause after the current action.");
    }

    private static void OnFramework(Action action) => Services.Framework.RunOnFrameworkThread(action);

    public override void Draw()
    {
        if (Ui.Collecting) { DrawSaleSetting(); return; }
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S);
        Ui.Heading(Title);
        if (Ui.Segmented("Logbook logs", Tabs, ref tab)) ResetList();
        module.Watch(Selected);
        OtherPluginsNotice.Draw(Context, width);
        if (Run.Status.Length > 0)
        {
            Ui.BeginCard(width: width);
            using (Ui.F.Strong.Push()) Ui.Text($"{Run.Kind} · {(Run.Active ? "Expedition" : "Last expedition")}");
            Ui.Wrapped(Run.Status, Run.Paused || Run.Problem ? Palette.Warn : Palette.Text);
            if (Run.Added > 0) Ui.Muted($"{Run.Added:N0} recorded this run");
            Ui.EndCard();
        }
        if (startProblem != null && !Run.Active) Ui.Wrapped(startProblem, Palette.Warn, width);
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(Selected switch
        {
            LogKind.Crafting => "Crafting Log",
            LogKind.Gathering => "Gathering Log · Miner and Botanist",
            _ => "Fish Guide · Rod and spearfishing",
        });
        var snapshot = module.Preview(Selected);
        if (snapshot == null || snapshot.Total == 0)
            Ui.Wrapped(!module.LoggedIn ? "Log in to see your progress." : snapshot == null ? "Reading your log…" : "The game has supplied no entries for this log.");
        else
        {
            Ui.Text($"{snapshot.Completed:N0} of {snapshot.Total:N0} complete");
            if (snapshot.Unread > 0) Ui.Wrapped($"{snapshot.Unread:N0} records could not be read.", Palette.Warn);
            if (snapshot.MissingElsewhere > 0)
            {
                Ui.Wrapped($"{snapshot.MissingElsewhere:N0} missing {(snapshot.MissingElsewhere == 1 ? "catch requires" : "catches require")} an Ocean Fishing voyage.");
                if (!Context.Activities.AnyActive && Ui.LinkButton("Start a Fish Guide voyage", Palette.Accent, FontAwesomeIcon.Ship,
                    "Choose a sailing for missing fish and give them priority at each stop."))
                    OnFramework(() => startProblem = module.StartVoyage());
            }
            if (snapshot.Completed == snapshot.Total) Ui.Wrapped("Every entry in this log is complete.");
        }
        DrawSaleSetting();
        Ui.EndCard();
        if (snapshot is { Missing.Count: > 0 }) DrawMissing(snapshot, width);
    }

    private void DrawSaleSetting()
    {
        var sell = Config.LogbookSellWhenLow;
        if (Ui.Checkbox("Sell spare Logbook items", ref sell,
                "With fewer than 10 bag slots free, sell items from this run to a vendor. Keep materials for future crafts."))
        {
            Config.LogbookSellWhenLow = sell;
            Config.Save();
        }
    }

    private void ResetList()
    {
        filter = "";
        page = 0;
        lastSnapshot = null;
        startProblem = null;
    }

    private void DrawMissing(LogProgress progress, float width)
    {
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text($"Missing entries ({progress.Missing.Count:N0})");
        var changed = false;
        if (progress.Missing.Count > PageSize || filter.Length != 0)
        {
            ImGui.SetNextItemWidth(Ui.CardInnerWidth);
            using (Ui.F.Body.Push()) changed = ImGui.InputTextWithHint("##logbookFilter", "Find a missing entry", ref filter, 100);
        }
        if (changed || !ReferenceEquals(progress, lastSnapshot))
        {
            lastSnapshot = progress;
            filtered = filter.Length == 0 ? progress.Missing
                : progress.Missing.Where(e => e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (changed) page = 0;
        }
        var pages = Math.Max(1, (filtered.Count + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 0, pages - 1);
        for (var i = page * PageSize; i < Math.Min(filtered.Count, (page + 1) * PageSize); i++)
        {
            var entry = filtered[i];
            var job = ClassJobs.Abbreviation(entry.JobId);
            if (entry.OtherJobId != 0) job += " / " + ClassJobs.Abbreviation(entry.OtherJobId);
            var source = entry.Expedition == null ? "" : $"   ·   {entry.Expedition}";
            Ui.Wrapped($"{entry.Name}   ·   {job} Lv. {entry.Level}{source}", Palette.Text);
        }
        if (filtered.Count == 0) Ui.Wrapped("No missing entries match your search.");
        if (pages > 1)
        {
            const float buttonSize = 30;
            var buttonHeight = buttonSize * Ui.S;
            var textHeight = ImGui.GetTextLineHeight();
            var centreY = ImGui.GetCursorPosY() + MathF.Max(buttonHeight, textHeight) / 2;
            var buttonY = centreY - buttonHeight / 2;

            ImGui.SetCursorPosY(buttonY);
            if (Ui.IconButton("##logbookPrev", FontAwesomeIcon.ChevronLeft, "Previous page", size: buttonSize, enabled: page > 0)) page--;
            ImGui.SameLine();
            ImGui.SetCursorPosY(centreY - textHeight / 2);
            Ui.Muted($"Page {page + 1:N0} of {pages:N0}");
            ImGui.SameLine();
            ImGui.SetCursorPosY(buttonY);
            if (Ui.IconButton("##logbookNext", FontAwesomeIcon.ChevronRight, "Next page", size: buttonSize, enabled: page + 1 < pages)) page++;
        }
        Ui.EndCard();
    }

    CompactClaim ICompactView.Claim => new(Run.Active, false, LogbookRun.Key, false);
    private LogKind CompactKind => Run.Status.Length == 0 ? Selected : Run.Kind;
    CompactState ICompactView.State
    {
        get
        {
            var kind = CompactKind;
            module.Watch(kind);
            var progress = module.Preview(kind);
            return new(Run.Paused ? Palette.Warn : Palette.Accent, $"{kind} log", Run.Status,
                progress is { Total: > 0 } ? (float)progress.Completed / progress.Total : null,
                progress == null ? "" : $"{progress.Completed:N0} of {progress.Total:N0} complete");
        }
    }
    IReadOnlyList<FooterAction> ICompactView.Actions => ActionsFor(CompactKind).ToArray();

    bool IPlanSection.Shows => Run.Active;
    void IPlanSection.Draw(GameCatalog catalog)
    {
        Ui.BeginCard(width: MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S));
        using (Ui.F.Strong.Push()) Ui.Text($"Logbook · {Run.Kind}");
        Ui.Wrapped(Run.Status, Run.Paused ? Palette.Warn : Palette.Text);
        if (Ui.LinkButton("Open Logbook", Palette.Accent, Icon))
        {
            if (Selected != Run.Kind) ResetList();
            tab = (int)Run.Kind;
            Context.Main.Select(this);
        }
        Ui.EndCard();
    }
}
