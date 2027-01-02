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
using Provenance.Core.Game;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Logbook.Logic;
using Provenance.Modules.Logbook.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.UI;

internal sealed class LogbookPage(CoreContext core, LogbookModule module) : Page(core), ICompactView, IPlanSection
{
    private string[] Tabs => Vistas == null ? [L("Crafting"), L("Gathering"), L("Fishing"), L("Hunting")]
        : [L("Crafting"), L("Gathering"), L("Fishing"), L("Hunting"), L("Sightseeing")];

    /// <summary>
    /// Another module's page shown as the last tab (the root hands over the Sightseeing Log; modules don't know each other).
    /// Its run status and buttons show while that tab is open.
    /// </summary>
    public Page? Vistas { get; set; }

    private bool OnVistas => Vistas != null && tab == 4;
    private const int ListStep = 25;
    private int tab, shownCount = ListStep;
    private int huntingSlot = -1;
    private IReadOnlyList<DropdownItem>? huntingBooks;
    private string filter = "";
    private LogProgress? lastSnapshot;
    private IReadOnlyList<LogEntry> filtered = [];
    private int filteredFor = -1;
    private string? startProblem;
    private LogbookRun Run => module.Run;
    private LogKind Selected => (LogKind)tab;
    private List<uint> PickedJobs => Config.LogbookCraftJobs;

    public override string Title => "Logbook";
    public override FontAwesomeIcon Icon => FontAwesomeIcon.BookOpen;
    public override (Vector4 Color, bool Pulse)? Live => Run.Active ? (Run.Paused ? Palette.Warn : Palette.Accent, Run.Working) : Vistas?.Live;
    public override (string Text, Vector4 Color)? Status => Run.Active
        ? (Run.Paused ? L("Paused") : Run.Pausing ? L("Pausing") : L("Running"), Run.Paused ? Palette.Warn : Palette.Accent) : Vistas?.Status;

    public override IEnumerable<FooterAction> Actions => OnVistas ? Vistas!.Actions : ActionsFor(Selected);

    private IEnumerable<FooterAction> ActionsFor(LogKind kind)
    {
        if (!Run.Active)
        {
            if (kind == LogKind.Hunting)
            {
                var view = HuntingSelection();
                var huntable = view == null ? 0 : HuntingPlan.Huntable(view.Open, view.Rank, view.Job, view.Level).Count;
                yield return new(L("Hunt every target"), Ui.Kind.Primary, FontAwesomeIcon.Crosshairs, () => OnFramework(() =>
                {
                    startProblem = view == null ? L("Check the Hunting Log before setting out.") : module.StartHuntAll(view);
                    if (startProblem != null) Services.Chat.PrintError("[Provenance] " + startProblem);
                }), Enabled: huntable > 0 && !Context.Activities.AnyActive,
                    Tooltip: view == null ? L("Open your Hunting Log in game to check this rank.")
                    : huntable > 0 ? L($"Hunt the {huntable} targets of this rank one after another as {JobNames.Of(view.Job)}. Dungeon and FATE targets stay with you.")
                    : view.Job == 0 ? L("Equip a suitable combat job or save a gearset for it.")
                    : L("No target in this log can be hunted now."));
                yield break;
            }
            var progress = module.Preview(kind);
            var picked = kind == LogKind.Crafting ? PickedJobs : [];
            var canStart = progress != null && LogJobs.CanStart(progress, picked);
            var hint = !module.LoggedIn ? L("Log in to read your log.")
                : progress == null ? L("Reading your log.")
                : canStart ? kind == LogKind.Crafting && picked.Count > 0
                    ? L($"Work through the missing entries of {JobList(picked)}.")
                    : kind switch
                    {
                        LogKind.Crafting => L("Work through the missing crafting entries."),
                        LogKind.Gathering => L("Work through the missing gathering entries."),
                        _ => L("Work through the missing fishing entries."),
                    }
                : kind == LogKind.Crafting && picked.Count > 0 && progress.CanStart ? L("The picked jobs have nothing missing. Pick other jobs, or clear the choice for all of them.")
                : progress.MissingElsewhere > 0 ? L("The remaining catches need an Ocean Fishing voyage.")
                : progress.Unread > 0 || progress.Total == 0 ? L("The game has supplied no missing entries to work on.")
                : (kind == LogKind.Gathering ? LogJobs.DoneText(Config.LogbookGatheringJobs) : null) ?? L("This log is complete.");
            yield return new(L("Start missing entries"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => OnFramework(() =>
            {
                startProblem = Run.Start(kind);
                if (startProblem != null) Services.Chat.PrintError("[Provenance] " + startProblem);
            }), Enabled: canStart, Tooltip: hint);
            yield break;
        }
        yield return new(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop, () => OnFramework(() => Run.Stop()));
        if (Run.Paused) yield return new(L("Resume"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => OnFramework(Run.Resume));
        else yield return new(L("Pause"), Ui.Kind.Secondary, FontAwesomeIcon.Pause, () => OnFramework(Run.Pause),
            Enabled: !Run.Pausing, Tooltip: Run.Pausing ? L("Finishing the current action.") : L("Pause after the current action."));
    }

    private static string[] Crafters => [L("Carpenter"), L("Blacksmith"), L("Armorer"), L("Goldsmith"), L("Leatherworker"), L("Weaver"), L("Alchemist"), L("Culinarian")];
    private static string CrafterName(uint job) => job is >= 8 and <= 15 ? Crafters[job - 8] : ClassJobs.Abbreviation(job);

    private static string JobList(IEnumerable<uint> jobs) => string.Join(", ", jobs.Select(ClassJobs.Abbreviation));

    private static void OnFramework(Action action) => Services.Framework.RunOnFrameworkThread(action);

    public override void Draw()
    {
        var s = Ui.S;
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * s);
        Ui.Heading(L("Logbook"), Vistas == null ? L("Fill missing crafting, gathering and fishing entries or choose a Hunting Log target.")
            : L("Fill missing crafting, gathering and fishing entries, choose a Hunting Log target or visit a vista."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (Ui.Collecting) { DrawGatheringJobs(); DrawOptions(width); return; }
        using (Ui.Anchor(LogTabs))
            if (Ui.Segmented("Logbook logs", Tabs, ref tab, MathF.Min(width, (Vistas == null ? 580 : 720) * s))) ResetList();
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (OnVistas)
        {
            Vistas!.Draw();
            return;
        }
        module.Watch(Selected);
        OtherPluginsNotice.Draw(Context, width);
        if (startProblem != null && !Run.Active)
        {
            Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
            ImGui.SameLine(0, 8 * s);
            Ui.Wrapped(L($"Can't start: {startProblem}"), Palette.Warn, width);
            ImGui.Dummy(new Vector2(0, 2 * s));
        }
        if (Run.Status.Length > 0) DrawRun(width);
        if (Selected == LogKind.Hunting) { DrawHunting(width); return; }
        var snapshot = module.Preview(Selected);
        DrawProgress(snapshot, width);
        DrawOptions(width);
        if (Selected == LogKind.Crafting && !Run.Active) DrawNeeds(width);
        if (snapshot is { Missing.Count: > 0 }) DrawMissing(snapshot, width);
    }

    private bool allNeeds;

    /// <summary>Before the start: what the run can't get, so the player can, and which entries stay open without it.</summary>
    private void DrawNeeds(float width)
    {
        var needs = module.Needs;
        if (needs.Count == 0 || Plans.Catalog is not { } catalog) return;
        const int shownFirst = 5;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Get these yourself before starting"));
        ImGui.SameLine(0, 10 * Ui.S);
        Ui.Chip($"{needs.Count:N0}", Palette.Warn);
        Ui.Wrapped(Config.Stock.Inventory ? L("The run can't get these by itself. Put them in your bags first, or it leaves out the entries that need them.")
            : L("The run can't get these by itself, and what's in your bags isn't counted. Turn on Inventory and crystals in General and put these in your bags first, or it leaves out the entries that need them."),
            Config.Stock.Inventory ? Palette.TextMuted : Palette.Warn);
        ImGui.Dummy(new Vector2(0, 4 * Ui.S));
        foreach (var (need, missing) in needs.Take(allNeeds ? needs.Count : shownFirst))
        {
            var name = catalog.ItemName(need.ItemId);
            var entries = need.Entries == 1 ? L("for 1 entry") : L($"for {need.Entries:N0} entries");
            var at = Ui.ListRow(RowLead.Item(catalog.ItemIcon(need.ItemId)), name, $"{need.Reason.TrimEnd('.')} · {entries}", null, $"{missing:N0}×", actions: 38 * Ui.S);
            Ui.AtRowEnd(at, () =>
            {
                if (Ui.IconButton("##needcopy" + need.ItemId, FontAwesomeIcon.Copy, L("Copy item name"), Ui.Kind.Secondary)) ImGui.SetClipboardText(name);
            });
        }
        if (needs.Count > shownFirst && Ui.LinkButton(allNeeds ? L("Show fewer") : L($"Show all {needs.Count:N0}"), Palette.Accent,
                allNeeds ? FontAwesomeIcon.AngleUp : FontAwesomeIcon.AngleDown)) allNeeds = !allNeeds;
        Ui.EndCard();
    }

    /// <summary>The book the Hunting tab shows (the picked one, else the current job's).</summary>
    private HuntingView? HuntingSelection()
    {
        var views = module.Hunting.Views;
        if (views.Count == 0) return null;
        var selected = huntingSlot < 0 ? module.Hunting.CurrentSlot : huntingSlot;
        return views.FirstOrDefault(v => v.Book.Slot == selected) ?? views[0];
    }

    private void DrawHunting(float width)
    {
        var views = module.Hunting.Views;
        Ui.BeginCard(width: width);
        if (views.Count == 0)
        {
            Ui.Wrapped(module.LoggedIn ? L("Reading your log…") : L("Log in to see your progress."));
            Ui.EndCard();
            return;
        }
        var selected = huntingSlot < 0 ? module.Hunting.CurrentSlot : huntingSlot;
        var index = 0;
        for (var i = 0; i < views.Count; i++)
            if (views[i].Book.Slot == selected) index = i;
        if (Ui.DropdownField("##huntingbook", views[index].Book.Name, L("Class or Grand Company"), Ui.CardInnerWidth, FontAwesomeIcon.BookOpen))
            huntingBooks = views.Select(v => new DropdownItem(v.Book.Name, Job: v.Book.Class)).ToList();
        var pick = Ui.DropdownList("##huntingbook", huntingBooks, index, "");
        if (pick >= 0 && pick < views.Count) index = pick;
        var view = views[index];
        huntingSlot = view.Book.Slot;
        ImGui.Dummy(new Vector2(0, 4 * Ui.S));
        if (view.Rank is not { } rank)
            Ui.Wrapped(L("Open your Hunting Log in game to check this rank."), Palette.Warn);
        else if (rank == view.Book.Ranks)
        {
            Ui.Icon(FontAwesomeIcon.Check, Palette.Accent);
            ImGui.SameLine(0, 8 * Ui.S);
            Ui.Text(L("Every entry in this log is complete."), Palette.Accent);
        }
        else
        {
            using (Ui.F.Strong.Push()) Ui.Text(L($"Rank {rank + 1} of {view.Book.Ranks}"));
            ImGui.SameLine(0, 10 * Ui.S);
            Ui.Muted(L($"{view.Open.Sum(m => m.Remaining):N0} kills to go"));
            if (view.Job != 0 && view.Open.Any(m => m.Target.Areas.Any(area => area.CanHunt(rank, view.Level))))
                using (Ui.F.Small.Push())
                    Ui.Wrapped(L($"The map pin travels to the area. The crosshair also fights as {JobNames.Of(view.Job)} until that target is complete."), Palette.TextMuted);
        }
        Ui.EndCard();
        if (view.Open.Count == 0) return;

        var byArea = view.Open.SelectMany(mark => mark.Target.Areas.DefaultIfEmpty(new(L("Location unknown"), HuntingPlace.Unknown)),
            (mark, area) => (mark, area)).GroupBy(pair => pair.area.Name).OrderBy(g => g.Key);
        foreach (var group in byArea)
        {
            Ui.BeginCard(width: width);
            Ui.Icon(FontAwesomeIcon.MapMarkerAlt, Palette.TextMuted, small: true);
            ImGui.SameLine(0, 8 * Ui.S);
            using (Ui.F.Strong.Push()) Ui.Text(group.Key);
            ImGui.Dummy(new Vector2(0, 2 * Ui.S));
            foreach (var (mark, area) in group) DrawHuntingTarget(view, mark, area);
            Ui.EndCard();
        }
    }

    private void DrawHuntingTarget(HuntingView view, HuntingMark mark, HuntingArea area)
    {
        var s = Ui.S;
        var target = mark.Target;
        var rank = view.Rank!.Value;
        var why = area.Place switch
        {
            HuntingPlace.Duty => L("In a dungeon. Complete this entry in the duty."),
            HuntingPlace.Fate => L("Only seen in a FATE. Hunt this one yourself."),
            HuntingPlace.Flag => L("Rough location. Check the monster's level before fighting."),
            _ when !area.CanVisit => L("Location unknown"),
            _ when view.Job == 0 => L("Equip a suitable combat job or save a gearset for it."),
            _ when !area.CanHunt(rank, view.Level) => L($"{JobNames.Of(view.Job)} needs level {area.Minimum(rank)} for this hunt."),
            _ => null,
        };
        var free = !Context.Activities.AnyActive;
        var hunt = area.CanVisit && why == null;
        var room = (area.CanVisit ? 30 * s : 0) + (hunt ? 38 * s : 0);
        var at = Ui.ListRow(RowLead.Of(FontAwesomeIcon.Paw, Palette.ClassJobColor(view.Job)), target.Name,
            why ?? target.Entry, null, $"{mark.Kills} / {target.Needed}", Palette.Text, room,
            detailColor: why != null && area.Place is HuntingPlace.Duty or HuntingPlace.Fate ? Palette.Warn : null);
        if (!area.CanVisit) return;
        var id = $"##hunt{target.Row}-{target.Index}-{area.Territory}";
        Ui.AtRowEnd(at, () =>
        {
            if (Ui.IconButton(id, FontAwesomeIcon.MapMarkerAlt, free ? L("Take me there") : L("Wait until the current run ends."), Ui.Kind.Secondary, enabled: free))
                SetOut(false);
            if (!hunt) return;
            ImGui.SameLine(0, 8 * s);
            if (Ui.IconButton(id + "fight", FontAwesomeIcon.Crosshairs,
                    free ? L($"Hunt as {JobNames.Of(view.Job)}: switch job if needed, travel and fight until this target is complete.")
                        : L("Wait until the current run ends."), Ui.Kind.Secondary, enabled: free))
                SetOut(true);
        });

        void SetOut(bool fight) => OnFramework(() =>
        {
            startProblem = module.StartHunt(view, target, area, fight);
            if (startProblem != null) Services.Chat.PrintError("[Provenance] " + startProblem);
        });
    }

    // ------------------------------------------------------------------ under way

    private void DrawRun(float width)
    {
        var s = Ui.S;
        var catalog = Plans.Catalog;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(Run.Active ? L("Under way") : L("Last expedition"));
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (Run.Active && Run.Kind != LogKind.Hunting && Run.Current is { } entry && catalog != null)
        {
            var start = ImGui.GetCursorScreenPos();
            var dl = ImGui.GetWindowDrawList();
            var d = 40 * s;
            Ui.DrawItemIcon(dl, catalog.ItemIcon(entry.ItemId), start, d);
            using (Ui.F.Strong.Push())
                dl.AddText(start + new Vector2(d + 12 * s, 2 * s), Palette.U32(Palette.Text), Ui.Fit(entry.Name, Ui.CardInnerWidth - d - 12 * s));
            dl.AddText(start + new Vector2(d + 12 * s, 2 * s + ImGui.GetTextLineHeight() + 3 * s), Palette.U32(Run.Paused || Run.Problem ? Palette.Warn : Palette.TextMuted),
                Ui.Fit(Run.Status, Ui.CardInnerWidth - d - 12 * s));
            ImGui.Dummy(new Vector2(Ui.CardInnerWidth, d));
        }
        else Ui.Wrapped(Run.Status, Run.Paused || Run.Problem ? Palette.Warn : Palette.Text);
        ImGui.Dummy(new Vector2(0, 2 * s));
        var chipsLeft = ImGui.GetCursorScreenPos().X;
        Ui.Chip(Run.Kind switch { LogKind.Crafting => L("Crafting log"), LogKind.Gathering => L("Gathering log"), LogKind.Hunting => L("Hunting"), _ => L("Fish Guide") }, Palette.Accent, FontAwesomeIcon.BookOpen);
        if (Run.Planned.Count > 1)
        {
            var planned = L($"{Run.Planned.Count} entries planned together");
            NextChip(chipsLeft, Ui.ChipWidth(planned, FontAwesomeIcon.ListUl));
            Ui.Chip(planned, Palette.TextMuted, FontAwesomeIcon.ListUl);
        }
        if (Run.Added > 0)
        {
            var added = L($"{Run.Added:N0} recorded");
            NextChip(chipsLeft, Ui.ChipWidth(added, FontAwesomeIcon.Check));
            Ui.Chip(added, Palette.Good, FontAwesomeIcon.Check);
        }
        var lines = Run.Lines;
        if (lines.Count > 0)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            foreach (var (at, text, problem) in lines.Reverse().Take(5))
                using (Ui.F.Small.Push())
                {
                    Ui.Text(at.ToLocalTime().ToString("HH:mm"), Palette.TextMuted);
                    ImGui.SameLine(0, 10 * s);
                    Ui.Wrapped(text, problem ? Palette.Warn : Palette.TextMuted);
                }
        }
        Ui.EndCard();
    }

    // Beside the chip before it, or on a new line when the rest of the card is too narrow for it.
    private static void NextChip(float left, float chipWidth)
    {
        ImGui.SameLine(0, 6 * Ui.S);
        if (ImGui.GetCursorScreenPos().X - left + chipWidth > Ui.CardInnerWidth) ImGui.NewLine();
    }

    // ------------------------------------------------------------------ progress and jobs

    private static Ui.SettingRef LogTabs => new(L("Logbook"));

    private void DrawGatheringJobs()
    {
        using var visible = Ui.Reveal(Selected == LogKind.Gathering, LogTabs, L("Select Gathering to choose your gathering class."));
        if (!visible) return;
        using var setting = Ui.Setting(L("Gathering log"), L("Choose Miner, Botanist or both."));
        if (Ui.Collecting) return;
        var jobs = Enum.IsDefined(Config.LogbookGatheringJobs) ? (int)Config.LogbookGatheringJobs : 0;
        string[] labels = [L("Both"), L("Miner"), L("Botanist")];
        if (Run.Active)
        {
            Ui.Text(labels[jobs]);
            Ui.Wrapped(L("Stop Logbook before changing jobs."), Palette.TextMuted);
            return;
        }
        if (!Ui.Choice("##logbookGatherers", labels, ref jobs)) return;
        ResetList();
        OnFramework(() =>
        {
            if (Run.Active) return;
            Config.LogbookGatheringJobs = (GatheringLogJobs)jobs;
            Config.Save();
            module.Rescan(LogKind.Gathering);
        });
    }

    private void DrawProgress(LogProgress? snapshot, float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(Selected switch
        {
            LogKind.Crafting => L("Crafting log"),
            LogKind.Gathering => L("Gathering log"),
            _ => L("Fish Guide, rod and spearfishing"),
        });
        DrawGatheringJobs();
        if (snapshot == null || snapshot.Total == 0)
        {
            Ui.Wrapped(!module.LoggedIn ? L("Log in to see your progress.") : snapshot == null ? L("Reading your log…") : L("The game has supplied no entries for this log."));
            Ui.EndCard();
            return;
        }
        ImGui.Dummy(new Vector2(0, 2 * s));
        var done = snapshot.Completed == snapshot.Total;
        var fraction = (float)snapshot.Completed / snapshot.Total;
        string summary = L($"{snapshot.Completed:N0} of {snapshot.Total:N0} complete"), percent = $"{fraction * 100:0}%";
        float pw;
        using (Ui.F.Strong.Push()) pw = ImGui.CalcTextSize(percent).X;
        var row = ImGui.GetCursorScreenPos();
        Ui.Text(summary);
        using (Ui.F.Strong.Push())
            ImGui.GetWindowDrawList().AddText(new Vector2(row.X + Ui.CardInnerWidth - pw, row.Y), Palette.U32(done ? Palette.Accent : Palette.Text), percent);
        Ui.Bar("##logbookbar" + tab, fraction, Palette.Accent, Ui.CardInnerWidth, 8);
        if (Selected == LogKind.Crafting)
        {
            // The counts above leave housing recipes out, so the card says so rather than disagree with the game's log.
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Wrapped(L("Housing items are left out."), Palette.TextMuted);
        }
        if (snapshot.Unread > 0)
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Wrapped(L($"{snapshot.Unread:N0} records could not be read."), Palette.Warn);
        }
        if (snapshot.MissingElsewhere > 0)
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Wrapped(snapshot.MissingElsewhere == 1 ? L($"{snapshot.MissingElsewhere:N0} missing catch needs an Ocean Fishing voyage.") : L($"{snapshot.MissingElsewhere:N0} missing catches need an Ocean Fishing voyage."));
            if (!Context.Activities.AnyActive && Ui.LinkButton(L("Start a Fish Guide voyage"), Palette.Accent, FontAwesomeIcon.Ship,
                L("Choose a sailing for missing fish and give them priority at each stop.")))
                OnFramework(() => startProblem = module.StartVoyage());
        }
        if (done) Ui.Wrapped((Selected == LogKind.Gathering ? LogJobs.DoneText(Config.LogbookGatheringJobs) : null) ?? L("Every entry in this log is complete."), Palette.TextMuted);
        if (Selected == LogKind.Crafting) DrawJobs();
        Ui.EndCard();
    }

    /// <summary>
    /// The eight crafters, two columns of a toggle chip, a bar and a count. Picked chips are the logs Start works
    /// through; with none picked it works through all of them.
    /// </summary>
    private void DrawJobs()
    {
        var s = Ui.S;
        var tally = module.CraftTally();
        if (tally.Count == 0) return;
        ImGui.Dummy(new Vector2(0, 8 * s));
        using (Ui.Setting(L("Jobs to work through"), L("Pick crafters whose crafting logs Start works through")))
        {
            using (Ui.F.Strong.Push()) Ui.Text(L("Jobs to work through"));
            Ui.Wrapped(PickedJobs.Count == 0 ? L("None picked, so Start works through every crafter's log. Pick one or more to work only on theirs.")
                : L($"Start works through the logs of {JobList(PickedJobs)}."), Palette.TextMuted);
        }
        ImGui.Dummy(new Vector2(0, 4 * s));
        var inner = Ui.CardInnerWidth;
        var gap = 24 * s;
        var colW = (inner - gap) / 2;
        float chipW;
        using (Ui.F.Strong.Push()) chipW = LogJobs.Crafters.Max(j => Ui.ToggleChipWidth(ClassJobs.Abbreviation(j), j));
        var origin = ImGui.GetCursorScreenPos();
        var rowH = 38 * s;
        var dl = ImGui.GetWindowDrawList();
        uint? toggled = null;
        ImGui.BeginDisabled(Run.Active);
        for (var i = 0; i < tally.Count; i++)
        {
            var t = tally[i];
            var at = origin + new Vector2(i % 2 * (colW + gap), i / 2 * rowH);
            var color = Palette.ClassJobColor(t.JobId);
            var on = PickedJobs.Contains(t.JobId);
            ImGui.SetCursorScreenPos(at);
            if (Ui.ToggleChip("##logjob" + t.JobId, ClassJobs.Abbreviation(t.JobId), color, on, t.JobId)) toggled = t.JobId;
            Ui.Tooltip(on ? L($"Picked: Start works through the {CrafterName(t.JobId)} log.") : L($"Pick to work through the {CrafterName(t.JobId)} log."));
            var count = t.Total == 0 ? L("no entries") : t.Complete ? L("complete") : t.Missing == 0 ? L("not read") : L($"{t.Missing:N0} missing");
            float cw;
            using (Ui.F.Small.Push()) cw = ImGui.CalcTextSize(count).X;
            var barX = at.X + chipW + 10 * s;
            var barW = MathF.Max(30 * s, colW - chipW - 10 * s - cw - 10 * s);
            ImGui.SetCursorScreenPos(new Vector2(barX, at.Y + 12 * s));
            Ui.Bar("##logjobbar" + t.JobId, t.Total == 0 ? 0 : (float)t.Completed / t.Total, t.Complete ? Palette.Accent : color, barW);
            using (Ui.F.Small.Push())
                dl.AddText(new Vector2(at.X + colW - cw, at.Y + 15 * s - ImGui.GetTextLineHeight() / 2), Palette.U32(t.Complete || t.Total == 0 ? Palette.Accent : Palette.TextMuted), count);
        }
        ImGui.EndDisabled();
        ImGui.SetCursorScreenPos(origin + new Vector2(0, (tally.Count + 1) / 2 * rowH));
        ImGui.Dummy(new Vector2(inner, 0));
        if (PickedJobs.Count > 0 && !Run.Active && Ui.LinkButton(L("Work through every crafter's log"), Palette.Accent, FontAwesomeIcon.Undo))
        {
            PickedJobs.Clear();
            Config.Save();
            filteredFor = -1;
        }
        if (toggled is { } job && !Run.Active)
        {
            if (!PickedJobs.Remove(job)) PickedJobs.Add(job);
            PickedJobs.Sort();
            Config.Save();
            filteredFor = -1;
            shownCount = ListStep;
        }
    }

    // ------------------------------------------------------------------ options

    private void DrawOptions(float width)
    {
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Options"));
        var sell = Config.LogbookSellWhenLow;
        if (Ui.Checkbox(L("Sell spare Logbook items"), ref sell,
                Selected switch
                {
                    LogKind.Crafting => L("Sell spare items after each group of ten levels or with fewer than 10 bag slots free. Logbook can craft a recipe that frees space first. It only sells what it made, gathered, caught or bought for gil since login, including crafted gear in the Armoury Chest. It keeps materials for your order, the current levels and recipes waiting for timed nodes."),
                    LogKind.Gathering => L("Sell spare items after gathering the available items or with fewer than 10 bag slots free. Logbook only sells what it made, gathered, caught or bought for gil since login, including crafted gear in the Armoury Chest. It keeps materials for your order."),
                    _ => L("Sell spare items after each group of ten levels or with fewer than 10 bag slots free. Logbook only sells what it made, gathered, caught or bought for gil since login, including crafted gear in the Armoury Chest. It keeps materials for your order."),
                }))
        {
            Config.LogbookSellWhenLow = sell;
            Config.Save();
        }
        if (Selected == LogKind.Fishing)
        {
            var voyages = Config.LogbookLeaveOutVoyages;
            if (Ui.Checkbox(L("Leave out Ocean Fishing catches"), ref voyages,
                    L("The fishing log's count and list skip fish caught only on a voyage.")))
            {
                Config.LogbookLeaveOutVoyages = voyages;
                Config.Save();
                OnFramework(() => module.Rescan(LogKind.Fishing));
            }
        }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ missing entries

    private void ResetList()
    {
        filter = "";
        shownCount = ListStep;
        lastSnapshot = null;
        filteredFor = -1;
        startProblem = null;
    }

    private void DrawMissing(LogProgress progress, float width)
    {
        var s = Ui.S;
        var picked = Selected == LogKind.Crafting ? PickedJobs : [];
        var key = HashCode.Combine(tab, string.Join(",", picked), filter);
        if (!ReferenceEquals(progress, lastSnapshot) || key != filteredFor)
        {
            lastSnapshot = progress;
            filteredFor = key;
            var pool = LogJobs.Pick(progress.Missing, picked);
            filtered = filter.Length == 0 ? pool : pool.Where(e => e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Missing entries"));
        ImGui.SameLine(0, 10 * s);
        Ui.Chip($"{filtered.Count:N0}", Palette.TextMuted);
        if (picked.Count > 0)
        {
            ImGui.SameLine(0, 6 * s);
            Ui.Chip(JobList(picked), Palette.Accent, FontAwesomeIcon.Filter);
        }
        ImGui.Dummy(new Vector2(0, 2 * s));
        ImGui.SetNextItemWidth(Ui.CardInnerWidth);
        using (Ui.F.Body.Push())
            if (ImGui.InputTextWithHint("##logbookFilter", L("Find a missing entry by name"), ref filter, 100)) shownCount = ListStep;
        ImGui.Dummy(new Vector2(0, 4 * s));
        var catalog = Plans.Catalog;
        var dl = ImGui.GetWindowDrawList();
        var inner = Ui.CardInnerWidth;
        var rowH = 40 * s;
        var d = 30 * s;
        for (var i = 0; i < Math.Min(shownCount, filtered.Count); i++)
        {
            var entry = filtered[i];
            var at = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##logrow" + i, new Vector2(inner, rowH - 4 * s));
            var hovered = ImGui.IsItemHovered();
            var fade = Ui.Fade(ImGui.GetID("##logrowhover" + i), hovered ? 1f : 0f, 22f);
            if (fade > 0.01f)
                dl.AddRectFilled(at - new Vector2(6 * s, 2 * s), at + new Vector2(inner + 6 * s, rowH - 2 * s), Palette.U32(Palette.WithAlpha(Palette.Raised, 0.7f * fade)), 8 * s);
            var iy = at.Y + (rowH - 4 * s - d) / 2;
            if (catalog != null) Ui.DrawItemIcon(dl, catalog.ItemIcon(entry.ItemId), new Vector2(at.X, iy), d);
            var tx = at.X + d + 12 * s;
            // The job chip(s) at the right, the expedition after the name.
            var chipText = ClassJobs.Abbreviation(entry.JobId) + (entry.OtherJobId != 0 ? " / " + ClassJobs.Abbreviation(entry.OtherJobId) : "") + L($" Lv. {entry.Level}");
            var chipW = Ui.ChipWidth(chipText, job: entry.JobId);
            ImGui.SetCursorScreenPos(new Vector2(at.X + inner - chipW, at.Y + (rowH - 4 * s - 20 * s) / 2));
            Ui.Chip(chipText, Palette.ClassJobColor(entry.JobId), job: entry.JobId);
            var room = inner - d - 12 * s - chipW - 12 * s;
            var lh = ImGui.GetTextLineHeight();
            var twoLines = entry.Expedition != null;
            var ocean = L("Ocean Fishing");
            var nameY = twoLines ? at.Y + (rowH - 4 * s) / 2 - lh : at.Y + (rowH - 4 * s - lh) / 2;
            using (Ui.F.Strong.Push()) dl.AddText(new Vector2(tx, nameY), Palette.U32(Palette.Text), Ui.Fit(entry.Name, room));
            if (twoLines)
                using (Ui.F.Small.Push())
                    dl.AddText(new Vector2(tx, nameY + lh + 1 * s), Palette.U32(Palette.TextMuted), Ui.Fit(L($"Needs {ocean}"), room));
            ImGui.SetCursorScreenPos(new Vector2(at.X, at.Y + rowH));
        }
        ImGui.Dummy(new Vector2(inner, 0));
        if (filtered.Count == 0) Ui.Wrapped(filter.Length > 0 ? L("No missing entries match your search. Try a shorter word.") : L("Nothing missing for the picked jobs."));
        else if (filtered.Count > shownCount)
        {
            var more = Math.Min(ListStep, filtered.Count - shownCount);
            if (Ui.LinkButton(L($"Show {more} more ({filtered.Count - shownCount:N0} not shown)"), Palette.Accent, FontAwesomeIcon.AngleDown)) shownCount += ListStep;
        }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ compact card

    Page? ICompactView.Home => this;
    CompactClaim ICompactView.Claim => new(Run.Active, false, LogbookRun.Key, false);
    private (LogKind Kind, bool SameRun) CompactLog => LogJobs.Compact(OnVistas ? null : Selected, Run.Kind, Run.Active,
        Config.LogbookGatheringJobs, Run.GatheringJobs);
    CompactState ICompactView.State
    {
        get
        {
            var (kind, sameRun) = CompactLog;
            module.Watch(kind);
            var progress = module.Preview(kind);
            var title = kind switch { LogKind.Crafting => L("Crafting log"), LogKind.Gathering => L("Gathering log"), LogKind.Hunting => L("Hunting"), _ => L("Fishing log") };
            var status = sameRun ? Run.Status : "";
            var added = sameRun && Run.Added > 0 ? L($", {Run.Added:N0} this run") : "";
            // The crafting log counts the class being worked on (else the first picked), not every crafter together.
            if (kind == LogKind.Crafting && progress != null
                && LogJobs.Shown(module.CraftTally(), sameRun ? Run.Current?.JobId ?? 0 : 0, PickedJobs) is { Total: > 0 } job)
                return new(Run.Paused ? Palette.Warn : Palette.Accent, title, status, (float)job.Completed / job.Total,
                    L($"{CrafterName(job.JobId)}: {job.Completed:N0} of {job.Total:N0} complete") + added);
            return new(Run.Paused ? Palette.Warn : Palette.Accent, title, status,
                progress is { Total: > 0 } ? (float)progress.Completed / progress.Total : null,
                progress == null ? "" : L($"{progress.Completed:N0} of {progress.Total:N0} complete") + added);
        }
    }
    IReadOnlyList<FooterAction> ICompactView.Actions => ActionsFor(CompactLog.Kind).ToArray();

    /// <summary>The entry worked on, the next missing entries of the picked jobs, and the run's log.</summary>
    CompactDetails ICompactView.Details
    {
        get
        {
            if (!Run.Active) return CompactDetails.Empty with { Glyph = Icon };
            var catalog = Plans.Catalog;
            var log = RunFeed.Latest(Run.Lines);
            CompactNow? current = null;
            if (Run.Current is { } entry)
                current = new(entry.Name, Run.Status, entry.ItemId == 0 ? 0 : catalog?.ItemIcon(entry.ItemId) ?? 0,
                    catalog == null || entry.ItemId == 0 ? entry.JobId : 0);
            CompactStep Step(LogEntry e) => new(e.Name, L($"{ClassJobs.Abbreviation(e.JobId)} Lv. {e.Level}"), catalog?.ItemIcon(e.ItemId) ?? 0, catalog == null ? e.JobId : 0);
            // The run's own order when it has one (the batch under way, then the entries retried alone).
            if (Run.Upcoming is { Count: > 0 } upcoming)
                return new(Icon, current, CompactText.First(upcoming.Select(Step), RunFeed.NextSteps), log, "");
            // Otherwise the run picks its next entry as it goes: show what is still missing, not a promise of order.
            IReadOnlyList<CompactStep> missing = [];
            if (module.Preview(Run.Kind) is { } progress)
            {
                var pool = LogJobs.Pick(progress.Missing, Run.Kind == LogKind.Crafting ? PickedJobs : []);
                var planned = Run.Planned.Select(e => e.Id).ToHashSet();
                missing = CompactText.First(pool.Where(e => e.Expedition == null && e.Id != Run.Current?.Id && !planned.Contains(e.Id)).Select(Step), RunFeed.NextSteps);
            }
            return new(Icon, current, missing, log, "", L("Still missing"));
        }
    }

    // ------------------------------------------------------------------ plan page

    bool IPlanSection.Shows => Run.Active;
    void IPlanSection.Draw(GameCatalog catalog)
    {
        Ui.BeginCard(width: MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S));
        using (Ui.F.Strong.Push()) Ui.Text(Run.Kind switch { LogKind.Crafting => L("Logbook, crafting log"), LogKind.Gathering => L("Logbook, gathering log"), LogKind.Hunting => L("Hunting"), _ => L("Logbook, fishing log") });
        Ui.Wrapped(Run.Status, Run.Paused ? Palette.Warn : Palette.Text);
        if (Ui.LinkButton(L("Open Logbook"), Palette.Accent, Icon))
        {
            if (Selected != Run.Kind) ResetList();
            tab = (int)Run.Kind;
            Context.Main.Select(this);
        }
        Ui.EndCard();
    }
}
