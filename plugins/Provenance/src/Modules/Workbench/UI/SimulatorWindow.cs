using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using Provenance.Core;
using Provenance.Core.Logic.Appearance;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Estimating;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.UI;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Workbench.UI;

/// <summary>One read-only simulator for both logs. No worker, order, inventory or job change.</summary>
internal sealed partial class SimulatorWindow : Window, IDisposable
{
    internal SimulatorWindow(CoreContext core) : base("Provenance###ProvenanceSimulator")
    {
        this.core = core;
        Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        RespectCloseHotkey = true;
    }

    public override void PreDraw()
    {
        var config = core.Config.Window;
        Palette.Apply(config);
        Ui.Scale = config.ScaleFactor;
        Ui.TextScale = config.TextScaleFactor;
        Ui.TooltipSize = config.TooltipSize;
        Ui.F.SetScale(Ui.TextScale, Ui.Scale);
        Ui.F.Update();
        Size = new Vector2(700, 660) * Ui.Scale;
        SizeCondition = ImGuiCond.FirstUseEver;
        var minimum = Vector2.Max(new Vector2(440, 340) * Ui.Scale, new Vector2(226, 178) * Ui.TextScale);
        SizeConstraints = new WindowSizeConstraints { MinimumSize = minimum, MaximumSize = new Vector2(4000) };
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(24, 20) * Ui.S);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 16 * Ui.S);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Palette.Window);
    }

    public override void PostDraw()
    {
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);
    }

    public override void Draw()
    {
        ImGui.SetWindowFontScale(Ui.TextScale / Ui.F.Scale);
        using var style = Ui.PushStyle();
        using var body = Ui.F.Body.Push();
        var s = Ui.S;
        var top = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var icon = MathF.Max(30 * s, 24);
        var buttons = icon * 2 + 12 * s;
        using (Ui.F.Title.Push()) Ui.Wrapped(selection.Gathering ? L("Gathering simulator") : L("Crafting simulator"), Palette.Text, width - buttons - 12 * s);
        var after = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(top.X + width - buttons, top.Y));
        var running = Running;
        var choose = L("Select a recipe or a gathering item and choose Simulate on its log.");
        var refreshTip = running ? LockedTip : selection.Id == 0 ? choose : L("Refresh stats and clear results");
        if (Ui.IconButton("##reload", FontAwesomeIcon.Sync, refreshTip, size: icon / s, enabled: !running && selection.Id != 0))
            Refresh();
        ImGui.SameLine(0, 10 * s);
        if (Ui.IconButton("##closesim", FontAwesomeIcon.Times, L("Close"), size: icon / s)) IsOpen = false;
        ImGui.SetCursorScreenPos(new Vector2(after.X, MathF.Max(after.Y, top.Y + icon + 10 * s)));

        var label = L("Trials");
        var action = running ? L("Cancel") : L($"Simulate {trials:N0}");
        var actionWidth = Ui.ButtonWidth(action);
        var labelWidth = ImGui.CalcTextSize(label).X;
        var stepper = StepSize(width, labelWidth);
        var stack = labelWidth + stepper.FieldWidth + 32 * s + actionWidth > width;
        var rowHeight = stepper.FieldHeight + 10 * s;
        var footer = (stack ? 2 : 1) * rowHeight + 2 * s;
        var height = MathF.Max(64 * s, ImGui.GetContentRegionAvail().Y - footer);
        var contentWidth = MathF.Min(width, MathF.Max(760 * s, 396 * s * Ui.TextScale / Ui.Scale));
        ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2((width - contentWidth) / 2, 0));
        var visible = ImGui.BeginChild("##simcontent", new Vector2(contentWidth, height), false);
        var open = Ui.OpenNow;
        try
        {
            if (visible) DrawContent();
        }
        catch
        {
            Ui.Unwind(open);
            throw;
        }
        finally { ImGui.EndChild(); }

        var bottom = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(bottom + new Vector2(0, MathF.Max(0, (stepper.FieldHeight - ImGui.GetTextLineHeight()) / 2)));
        Ui.Text(label);
        ImGui.SetCursorScreenPos(bottom + new Vector2(labelWidth + 12 * s, 0));
        AdjustNumber("##trials", ref trials, 1, SimulationCommand.Maximum, stepper, running);
        ImGui.SetCursorScreenPos(bottom + new Vector2(width - actionWidth, stack ? rowHeight : 0));
        if (running)
        {
            if (Ui.Button(action, Ui.Kind.Secondary, tooltip: L("Keep all completed trials."), id: "##canceltrials", minHeight: stepper.FieldHeight)) Cancel();
        }
        else
        {
            var ready = !showPicker && (node != null || forecast != null || solving != null);
            var tip = showPicker ? L("Choose an item from the Gathering Log")
                : ready ? L("Run estimates without using any materials or GP.")
                : issue ?? (refresh ? L("Reading the log…") : choose);
            if (Ui.Button(action, Ui.Kind.Primary, enabled: ready, tooltip: tip, id: "##starttrials", minHeight: stepper.FieldHeight)) Start();
        }
    }

    private void DrawContent()
    {
        if (message != null) Ui.Wrapped(message, Palette.Warn);
        if (issue != null) Ui.Wrapped(issue, Palette.Warn);
        if (refresh) Ui.Muted(L("Reading the log…"));
        else if (node != null || craft != null)
        {
            if (craft is { } c)
            {
                Title(c.Name, c.Recipe.Job.ClassJobId(), c.Request.Level, c.SavedGear);
                DrawCraft();
            }
            else if (node is { } input)
            {
                Title(input.ItemName, input.Job, input.Level, input.SavedGear);
                if (showPicker)
                {
                    DrawResults();
                    Picker();
                }
                else DrawGather(input);
            }
        }
        else if (selection.Gathering) Picker();
        else if (issue == null) Ui.Wrapped(L("Select a recipe or a gathering item and choose Simulate on its log."));
    }

    private static string LockedTip => L("Wait for the simulation to finish or cancel it to change the inputs.");

    private static void AdjustNumber(string id, ref int value, int lo, int hi, StepperLayout layout, bool running)
    {
        using (Ui.Group())
        {
            ImGui.BeginDisabled(running);
            try { Ui.Stepper(id, ref value, lo, hi, layout: layout); }
            finally { ImGui.EndDisabled(); }
        }
        if (running) Ui.Tooltip(LockedTip);
    }

    private static StepperLayout StepSize(float width, float labelWidth)
    {
        using (Ui.F.Strong.Push())
            return StepperLayout.Fit(width, Ui.S, labelWidth, ImGui.GetTextLineHeight(), ImGui.CalcTextSize("5000").X);
    }

    private static void Title(string name, uint job, int level, bool saved)
    {
        using (Ui.F.Strong.Push()) Ui.Wrapped(name, Palette.Text);
        var stats = saved ? L("Saved gearset") : L("Equipped gear");
        var abbreviation = ClassJobs.Abbreviation(job);
        Ui.Wrapped(L($"{abbreviation} level {level}  ·  {stats}"));
    }

    private void DrawCraft()
    {
        var c = craft!;
        var stats = c.Request;
        if (hints != null && showHints) DrawHint();
        DrawResults();
        Ui.BeginCard();
        var craftsmanship = stats.Craftsmanship.ToString("N0", Culture);
        var control = stats.Control.ToString("N0", Culture);
        var cp = stats.Cp.ToString("N0", Culture);
        bool fits;
        using (Ui.F.Small.Push())
            fits = ImGui.CalcTextSize(L("Craftsmanship")).X <= Ui.CardInnerWidth / 3 - 12 * Ui.S;
        if (fits)
            Ui.StatRow((craftsmanship, L("Craftsmanship"), null), (control, L("Control"), null), (cp, L("CP"), null));
        else
        {
            // Wrapping a sentence can split a number at its thousands separator.
            static void StatLine(string label, string value)
            {
                var start = ImGui.GetCursorScreenPos();
                Ui.Muted(label);
                using (Ui.F.Strong.Push())
                {
                    var x = start.X + Ui.CardInnerWidth - ImGui.CalcTextSize(value).X;
                    ImGui.SetCursorScreenPos(new Vector2(MathF.Floor(x), start.Y));
                    Ui.Text(value);
                }
            }

            StatLine(L("Craftsmanship"), craftsmanship);
            StatLine(L("Control"), control);
            StatLine(L("CP"), cp);
        }
        if (solving != null || replan) Ui.Wrapped(L("Planning the rotation…"));
        if (forecast is { } f)
        {
            var target = c.Recipe.RequiredQuality;
            Ui.Wrapped(target > 0
                ? L($"Starting quality {f.InitialQuality:N0} of {f.Maximum:N0}. This recipe needs {target:N0}.")
                : L($"Starting quality {f.InitialQuality:N0} of {f.Maximum:N0}."));
            var normal = Math.Min(solution!.FinalQuality, f.Maximum);
            if (normal >= 0)
                Ui.Wrapped(L($"The planned rotation reaches {normal:N0} quality in {solution.Actions.Count} actions on Normal."),
                    normal < target ? Palette.Warn : Palette.TextMuted);
            Ui.Wrapped(f.Method switch
            {
                ForecastMethod.Expert => L("Expert actions can miss. Unfinished attempts count as failures."),
                ForecastMethod.Adaptive => L("Uses quick adjustments for conditions. Live replanning can give different results."),
                _ => L("Follows the planned actions through changing conditions."),
            }, f.Method == ForecastMethod.Expert ? Palette.Warn : Palette.TextMuted);
            if (c.Miracle && react && !solution.ReachesMax) Ui.Wrapped(L("Includes an estimated 45 seconds of Material Miracle."));
            if (stats.SteadyHand > 0) Ui.Wrapped(L($"Stellar Steady Hand charges available for this craft — {stats.SteadyHand}"));
            if (c.EnhancedGood) Ui.Wrapped(L("Includes the tool’s extra quality on Good steps."));
        }
        if (!c.IngredientsKnown) Ui.Wrapped(L("Couldn’t confirm the HQ ingredients. Assuming zero starting quality."), Palette.Warn);
        var running = Running;
        if (c.Request.AnyHqIngredients)
        {
            if (Ui.Checkbox(L("Selected HQ ingredients"), ref useHq, enabled: !running, search: false))
            {
                ClearResults();
                ClearRotation();
                issue = null;
                replan = true;
            }
            if (running) Ui.Tooltip(LockedTip);
        }
        if (Ui.Checkbox(L("React to conditions"), ref react, enabled: !running, search: false))
        {
            ClearResults();
            SetForecast();
        }
        if (running) Ui.Tooltip(LockedTip);
        if (hints != null && Ui.Checkbox(L("Manual crafting hints"), ref showHints, search: false) && showHints)
            ImGui.SetScrollY(0);
        Ui.EndCard();
        Ui.Wrapped(L("Uses your current stats or a saved gearset. No extra food, medicine or materials are used."));
    }

    private void DrawHint()
    {
        Ui.BeginCard();
        using (Ui.F.Strong.Push()) Ui.Wrapped(L("Manual crafting"), Palette.Text);
        Ui.Wrapped(advice.Reason switch
        {
            CraftAdviceReason.Ready => L($"Step {advice.Step} — {suggestion}"),
            CraftAdviceReason.Activity => L("Hints pause while an activity is running."),
            CraftAdviceReason.WrongRecipe => L("The open craft is for another recipe."),
            CraftAdviceReason.FirstStep => L("Open hints before the first step of a craft."),
            CraftAdviceReason.Busy => L("Waiting for the step to finish…"),
            CraftAdviceReason.Mismatch => L("The craft no longer matches the plan. Hints will resume on the next craft."),
            CraftAdviceReason.Unsupported => L("This rotation needs actions the hint cannot verify."),
            CraftAdviceReason.Unavailable => L("Couldn’t verify this step or action."),
            CraftAdviceReason.Finished => L("Craft finished."),
            _ => L("Start a manual or trial craft of this recipe. Hints never press an action."),
        }, suggestion != null ? Palette.Good : Palette.TextMuted);
        Ui.EndCard();
    }


    private static string GatherProblem(GatherForecastIssue reason) => reason switch
    {
        GatherForecastIssue.Collectable => L("Collectables need a different gathering plan. Choose a regular item."),
        GatherForecastIssue.Requirements => L("Check the level and perception needed for this item."),
        GatherForecastIssue.WrongJob => L("Equip your miner or botanist gear or run a character check first."),
        GatherForecastIssue.MissingStats => L("This gathering point or gearset has incomplete stats."),
        GatherForecastIssue.Unavailable => L("Couldn’t read this selection. Refresh to try again."),
        _ => L("Choose a miner or botanist item from a normal or timed node. Crystals, hidden items and fish aren’t supported."),
    };

    private void Picker()
    {
        Ui.BeginCard();
        Ui.Wrapped(L("Choose an item from the Gathering Log"), Palette.Text);
        ImGui.SetNextItemWidth(Ui.CardInnerWidth);
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, Palette.TextMuted);
        try { ImGui.InputTextWithHint("##findnode", L("Search by item name"), ref itemSearch, 80); }
        finally { ImGui.PopStyleColor(); }
        if (lastSearch == itemSearch && itemSearch.Trim().Length != 0)
        {
            if (matches.Count == 0) Ui.Wrapped(L("No supported gathering items found."));
            foreach (var item in matches)
            {
                string name;
                using (Ui.F.Small.Push()) name = Ui.Fit(item.Name, Ui.CardInnerWidth - 20 * Ui.S);
                if (!Ui.LinkButton(name, Palette.Accent, tooltip: name == item.Name ? null : item.Name, id: $"##pick{item.ItemId}")) continue;
                OpenGathering(item.ItemId);
                break;
            }
        }
        Ui.EndCard();
    }

    private void DrawGather(GatherForecastInput input)
    {
        var source = input.Timed ? L("Timed node") : L("Regular node");
        Ui.Wrapped(string.IsNullOrEmpty(input.Source) ? source : $"{input.Source}  ·  {source}");
        DrawResults();
        Ui.BeginCard();
        using (Ui.F.Strong.Push()) Ui.Wrapped(L($"One fresh node · {input.MaxGp:N0} maximum GP"), Palette.Text);
        var width = Ui.CardInnerWidth;
        var stepper = StepSize(width, 0);
        var columns = Math.Clamp((int)(width / (stepper.FieldWidth + 18 * Ui.S)), 1, 3);
        var running = Running;
        var column = 0;
        var start = ImGui.GetCursorScreenPos().X;
        int Adjust(string id, string label, int value, int lo, int hi)
        {
            if (column != 0)
            {
                ImGui.SameLine();
                ImGui.SetCursorScreenPos(new Vector2(start + width * column / columns, ImGui.GetCursorScreenPos().Y));
            }
            using (Ui.Group())
            {
                Ui.Wrapped(label, Palette.Text, width / columns - 8 * Ui.S);
                AdjustNumber(id, ref value, lo, hi, stepper, running);
            }
            column = (column + 1) % columns;
            return value;
        }

        var gp = Adjust("##gp", L("Starting GP"), input.Gp, 0, input.MaxGp);
        var hits = Adjust("##hits", L("Attempts"), input.Integrity, 1, GatherForecastInput.MaxIntegrity);
        var yield = Adjust("##yield", L("Items per hit"), input.Yield, 1, GatherForecastInput.MaxYield);
        var success = Adjust("##success", L("Success (%)"), input.SuccessChance, 0, 100);
        var boon = Adjust("##boon", L("Boon (%)"), input.BoonChance, 0, 100);
        if (gp != input.Gp || hits != input.Integrity || yield != input.Yield || success != input.SuccessChance || boon != input.BoonChance)
        {
            node = input with { Gp = gp, Integrity = hits, Yield = yield, SuccessChance = success, BoonChance = boon };
            ClearResults();
        }
        Ui.EndCard();
        Ui.Wrapped(L("Check the chances and bonuses against the node. Estimates include GP recovered on hits, with no active buffs, cordials or revisits."));
    }

    private void DrawResults()
    {
        if (run == null)
        {
            if (cancelled) Ui.Wrapped(L("Cancelled before the first result."));
            return;
        }

        Ui.BeginCard();
        var state = run.State;
        var completed = run.Completed;
        var status = state switch
        {
            SimulationState.Complete => L("Complete"),
            SimulationState.Cancelled => L("Cancelled"),
            SimulationState.Failed => L("Stopped"),
            _ when cancelled => L("Cancelling…"),
            SimulationState.Preparing => L("Preparing…"),
            _ => L("Simulating…"),
        };
        using (Ui.F.Strong.Push()) Ui.Wrapped(L($"{status}  ·  {completed:N0} of {run.Requested:N0} trials"), Palette.Text);
        Ui.Bar("##simulationprogress", (float)completed / run.Requested, Palette.Accent, Ui.CardInnerWidth);
        if (state == SimulationState.Failed)
            Ui.Wrapped(run.Error is TimeoutException
                ? L("The simulation timed out. Try fewer trials.")
                : L("Couldn’t finish the simulation. Check the inputs and try again."), Palette.Warn);
        if (completed > 0)
        {
            if (run is SimulationRun<GatherForecastSample> visits)
            {
                var g = GatherSummary.From(visits.Results[..completed]);
                Ui.StatRow((g.MeanYield.ToString("N2", Culture), L("Items per node"), null),
                    (string.Create(Culture, $"{g.MinYield:N0}–{g.MaxYield:N0}"), L("Observed range"), null));
                Ui.StatRow((g.MeanGpUsed.ToString("N1", Culture), L("Average GP spent"), null),
                    (g.MeanEndGp.ToString("N1", Culture), L("Average GP left"), null));
            }
            else if (run is SimulationRun<CraftSample> attempts && forecast != null && craft != null)
            {
                var f = forecast;
                var r = CraftSummary.From(attempts.Results[..completed], f.Maximum, f.Target);
                string Rate(int n) => string.Create(Culture, $"{100.0 * n / completed:N2}%");
                Ui.StatRow((Rate(r.Made), L("Crafts completed"), r.Made < completed ? Palette.Warn : null),
                    (r.MeanActions.ToString("N1", Culture), L("Actions per trial"), null));
                if (f.Maximum > 0)
                {
                    var mean = r.MeanQuality is { } q ? string.Create(Culture, $"{100 * q / f.Maximum:N2}%") : "—";
                    Ui.StatRow((mean, L("Average quality of items made"), null),
                        (Rate(r.Capped), L("Trials at maximum quality"), null));
                    if (craft.Recipe.CanHq)
                        Ui.Wrapped(L($"Estimated HQ chance per trial is {r.HqPercent:N2}%."));
                }
                if (r.Made != completed) Ui.Wrapped(L($"{completed - r.Made:N0} trials did not produce an item."), Palette.Warn);
                if (r.Risks > 0) Ui.Wrapped(L($"{r.Misses:N0} of {r.Risks:N0} chance-based actions missed."));
            }
        }
        Ui.EndCard();
    }
}
