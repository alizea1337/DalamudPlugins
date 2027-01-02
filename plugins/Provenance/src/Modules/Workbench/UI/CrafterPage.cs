using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Estimating;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Core.Workers;
using Provenance.Modules.Workbench.Data;
using Provenance.Modules.Workbench.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Workbench.UI;

/// <summary>
/// The Crafter page: the recipe open in the game's crafting log, what the solver would do with it, what the bags allow,
/// and how many to craft. It never picks a recipe itself: the crafting log is the picker.
/// </summary>
internal sealed class CrafterPage(CoreContext core, WorkbenchModule module) : Page(core), ICompactView
{
    private string? startProblem;
    private static string[] Amounts => [L("A number"), L("As many as the bags allow")];

    private WorkbenchSettings Settings => Config.Workbench;
    private WorkbenchRun Run => module.Run;
    private WorkbenchPreview Preview => module.Preview;
    private static string ExpertWarning => L("Expert actions can miss and cost materials. Choose Simulate on the Crafting Log to check your chances with this gear.");
    private string? StartWarning => Preview.Solver?.Expert == true ? ExpertWarning
        : Preview.Qualification.Risk ? Crafter.QualityMessage(Preview.Qualification, Plans.Catalog) : null;

    public override string Title => L("Crafter");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Hammer;
    public override (Vector4 Color, bool Pulse)? Live => Run.Active ? (Run.Paused ? Palette.Warn : Palette.Accent, !Run.Paused) : null;
    public override (string Text, Vector4 Color)? Status => Run.Status.Length == 0 ? null : (Run.Status, Run.Problem ? Palette.Warn : Palette.TextMuted);

    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            if (Run.Active)
            {
                yield return new FooterAction(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop, () => OnFramework(() => Run.Stop()),
                    Tooltip: Run.Paused ? L("Ends the crafting.") : L("Stops once the craft under way is finished, so no materials are lost."));
                if (Run.Stopping) yield break;
                if (Run.Paused)
                    yield return new FooterAction(L("Resume"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => OnFramework(Run.Resume), Tooltip: L("Carries on where it paused."));
                else if (Run.Pausing)
                    yield return new FooterAction(L("Keep going"), Ui.Kind.Secondary, FontAwesomeIcon.Play, () => OnFramework(Run.Resume), Tooltip: L("Never mind the pause."));
                else
                    yield return new FooterAction(L("Pause"), Ui.Kind.Secondary, FontAwesomeIcon.Pause, () => OnFramework(Run.Pause),
                        Tooltip: L("Pauses after the craft under way."));
                yield break;
            }
            var why = StartBlocker();
            yield return new FooterAction(L("Start crafting"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => OnFramework(() =>
            {
                // The log or the risk settings can change between drawing either Start button and its click.
                startProblem = StartBlocker() ?? Run.Start(WorkbenchPreview.RecipeFor(Plans.Catalog, Settings.Recipe),
                    Settings.AsManyAsPossible ? null : Settings.Crafts, Settings.AimForHq);
                if (startProblem != null) Services.Chat.PrintError("[Provenance] " + startProblem);
            }), Enabled: why == null, Tooltip: why ?? StartWarning ?? (Preview.Cosmic ? L("Crafts the mission's recipe in the Cosmic crafting log, for full quality.") : L("Crafts the recipe from your bags, the parts it needs first.")));
        }
    }

    private static void OnFramework(Action action) => Services.Framework.RunOnFrameworkThread(action);

    /// <summary>Why Start is greyed out, as far as the page can see; the run checks again when pressed.</summary>
    private string? StartBlocker()
    {
        if (Context.Activities.AnyActive) return L("Stop what's running first.");
        if (Plans.Catalog == null) return L("Wait for the game data to load.");
        if (Settings.Recipe == 0) return L("Open the recipe in the game's crafting log first.");
        if (!Preview.Current) return L("Working out the rotation…");
        if (Preview.Recipe == null) return L("Provenance can't craft this recipe.");
        if (Preview.Blocker is { } blocker) return blocker;
        if (Preview.BagsUnknown) return L("Wait for your bags to finish loading.");
        if (Preview.Most == 0) return L("Your bags don't hold enough for one craft.");
        if (!Settings.AsManyAsPossible && Settings.Crafts > Preview.Most)
            return Preview.Most == 1 ? L("Your bags hold enough for only 1 craft.") : L($"Your bags hold enough for only {Preview.Most} crafts.");
        return Preview.Qualification.State == FloorState.Ready ? null : Crafter.QualityMessage(Preview.Qualification, Plans.Catalog);
    }

    public override void Draw()
    {
        var s = Ui.S;
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * s);
        Ui.Heading(L("Crafter"), L("Crafts the recipe open in the game's crafting log, or in the Cosmic crafting log during a mission, as often as you like, from what's in your bags. Nothing is gathered, bought or fetched from retainers."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (Ui.Collecting)
        {
            DrawChoices(width);
            return;
        }
        module.Watch();
        OtherPluginsNotice.Draw(Context, width, startProblem != null && !Run.Active);
        if (!Run.Active && startProblem != null)
        {
            Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
            ImGui.SameLine(0, 8 * s);
            Ui.Wrapped(L($"Can't start: {startProblem}"), Palette.Warn, width);
            ImGui.Dummy(new Vector2(0, 2 * s));
        }
        if (Plans.Catalog is not { } catalog) { Ui.Wrapped(L("Reading the game data…"), Palette.TextMuted, width); return; }
        if (Run.Active || Run.Lines.Count > 0) DrawRun(catalog, width);
        if (Run.Active) return;
        if (!Preview.Current && Settings.Recipe != 0 && Preview.Recipe?.RecipeId != Settings.Recipe)
        {
            Ui.Wrapped(L("Working out the rotation…"), Palette.TextMuted, width);
            return;
        }
        if (!DrawRecipe(catalog, width)) return;
        DrawSolver(width);
        DrawMaterials(catalog, width);
        DrawChoices(width);
    }

    // ------------------------------------------------------------------ the run

    private void DrawRun(GameCatalog catalog, float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(Run.Active ? Run.Paused ? L("Paused") : L("Crafting") : L("Last run"));
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (Run.Target is { } target)
        {
            var dl = ImGui.GetWindowDrawList();
            var start = ImGui.GetCursorScreenPos();
            var d = 40 * s;
            Ui.DrawItemIcon(dl, catalog.ItemIcon(target.ItemId), start, d);
            var room = Ui.CardInnerWidth - d - 12 * s;
            using (Ui.F.Strong.Push()) dl.AddText(start + new Vector2(d + 12 * s, 2 * s), Palette.U32(Palette.Text), Ui.Fit(catalog.ItemName(target.ItemId), room));
            dl.AddText(start + new Vector2(d + 12 * s, 2 * s + ImGui.GetTextLineHeight() + 3 * s), Palette.U32(Run.Problem ? Palette.Warn : Palette.TextMuted), Ui.Fit(Run.Status, room));
            ImGui.Dummy(new Vector2(Ui.CardInnerWidth, d));
            ImGui.Dummy(new Vector2(0, 2 * s));
            var done = Run.Done;
            using (Ui.F.Small.Push()) Ui.Text(Run.Wanted == 1 ? L($"{done} of 1 craft") : L($"{done} of {Run.Wanted} crafts"), Palette.TextMuted);
            Ui.Bar("##workbenchdone", Run.Wanted == 0 ? 0 : Math.Clamp(done / (float)Run.Wanted, 0f, 1f), done >= Run.Wanted ? Palette.Accent : Palette.JobColor(target.Job), Ui.CardInnerWidth);
            var crafter = Run.Crafter;
            if (Run.Active && crafter.Current is { } now)
            {
                ImGui.Dummy(new Vector2(0, 2 * s));
                var craftNumber = Math.Min(crafter.DoneThisRecipe + 1, now.Crafts);
                Ui.Chip(L($"{now.Recipe.Job.Abbreviation()}, {catalog.ItemName(now.Recipe.ItemId)} {craftNumber} of {now.Crafts}"), Palette.JobColor(now.Recipe.Job), job: now.Recipe.Job.ClassJobId());
                if (crafter.CurrentAction.Length > 0)
                {
                    ImGui.SameLine(0, 6 * s);
                    Ui.Chip(L($"{crafter.CurrentAction}, step {crafter.ActionNumber} of {crafter.ActionCount}"), Palette.TextMuted);
                }
            }
        }
        if (Run.Lines.Count > 0)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            foreach (var (at, text, problem) in Run.Lines.Reverse().Take(6))
                using (Ui.F.Small.Push())
                {
                    Ui.Text(at.ToLocalTime().ToString("HH:mm"), Palette.TextMuted);
                    ImGui.SameLine(0, 10 * s);
                    Ui.Wrapped(text, problem ? Palette.Warn : Palette.TextMuted);
                }
        }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ the recipe

    /// <returns>False when there's no recipe to say more about.</returns>
    private bool DrawRecipe(GameCatalog catalog, float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var d = 40 * s;
        var room = Ui.CardInnerWidth - d - 12 * s;
        var recipe = Preview.Recipe;
        if (recipe == null)
        {
            // Nothing seen yet, or a recipe Provenance doesn't know (a quest's, a Cosmic Exploration mission's).
            dl.AddRectFilled(start, start + new Vector2(d, d), Palette.U32(Palette.Raised), 10 * s);
            using (Ui.F.Icon.Push())
            {
                var glyph = FontAwesomeIcon.BookOpen.ToIconString();
                var gs = ImGui.CalcTextSize(glyph);
                dl.AddText(start + (new Vector2(d, d) - gs) / 2, Palette.U32(Palette.TextMuted), glyph);
            }
            var title = Settings.Recipe == 0 ? L("Open a recipe in the crafting log") : L("Provenance can't craft this recipe");
            var line = Settings.Recipe == 0 ? L("Pick it in the game's crafting log and it shows up here.")
                : L("It isn't in Provenance's recipe list. Pick another one in the crafting log.");
            using (Ui.F.Strong.Push()) dl.AddText(start + new Vector2(d + 12 * s, 2 * s), Palette.U32(Palette.Text), Ui.Fit(title, room));
            dl.AddText(start + new Vector2(d + 12 * s, 2 * s + ImGui.GetTextLineHeight() + 3 * s), Palette.U32(Palette.TextMuted), Ui.Fit(line, room));
            ImGui.Dummy(new Vector2(Ui.CardInnerWidth, d));
            Ui.EndCard();
            return false;
        }
        Ui.DrawItemIcon(dl, catalog.ItemIcon(recipe.ItemId), start, d);
        using (Ui.F.Strong.Push()) dl.AddText(start + new Vector2(d + 12 * s, 2 * s), Palette.U32(Palette.Text), Ui.Fit(catalog.ItemName(recipe.ItemId), room));
        dl.AddText(start + new Vector2(d + 12 * s, 2 * s + ImGui.GetTextLineHeight() + 3 * s), Palette.U32(Palette.TextMuted),
            Ui.Fit(Preview.Cosmic ? L("From the Cosmic crafting log. Pick another recipe in either log to change it.")
                : L("Pick another recipe in the crafting log to change it."), room));
        ImGui.Dummy(new Vector2(Ui.CardInnerWidth, d));
        ImGui.Dummy(new Vector2(0, 2 * s));
        Ui.Chip(L($"{recipe.Job.Abbreviation()} level {recipe.Level}"), Palette.JobColor(recipe.Job), job: recipe.Job.ClassJobId());
        if (Preview.Cosmic) { ImGui.SameLine(0, 6 * s); Ui.Chip(L("Cosmic Exploration"), Palette.Accent, FontAwesomeIcon.Rocket); }
        if (recipe.Yield > 1) { ImGui.SameLine(0, 6 * s); Ui.Chip(L($"Makes {recipe.Yield} a craft"), Palette.TextMuted); }
        if (recipe.Expert) { ImGui.SameLine(0, 6 * s); Ui.Chip(L("Expert recipe"), Palette.Warn, FontAwesomeIcon.ExclamationTriangle); }
        if (Preview.Collectable) { ImGui.SameLine(0, 6 * s); Ui.Chip(L("Collectable"), Palette.TextMuted); }
        else if (!recipe.CanHq) { ImGui.SameLine(0, 6 * s); Ui.Chip(L("No high quality"), Palette.TextMuted); }
        if (Preview.Blocker is { } blocker)
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
            ImGui.SameLine(0, 8 * s);
            Ui.Wrapped(blocker, Palette.Warn);
        }
        Ui.EndCard();
        return true;
    }

    // ------------------------------------------------------------------ the solver

    private void DrawSolver(float width)
    {
        var s = Ui.S;
        var column = SolverColumn();
        Ui.BeginCard(width: width);
        Ui.Icon(FontAwesomeIcon.Magic, Palette.Accent);
        ImGui.SameLine(0, 10 * s);
        using (Ui.F.Strong.Push()) Ui.Text(L("What the solver would do"));
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (Preview.Recipe is { RequiredQuality: > 0 } recipe)
            Row(column, L("Required"), L($"{recipe.RequiredQuality:N0} quality to make this item"), Palette.Text);
        if (Preview.Solver is { } solver)
        {
            Row(column, L("Rotation"), solver.Steps == 1 ? L("1 step") : L($"{solver.Steps} steps"), Palette.Text);
            DrawQuality(solver, column);
        }
        else if (Preview.SolverNote is { } note) Ui.Wrapped(note, Palette.TextMuted);
        var check = Preview.Qualification;
        if (check.State == FloorState.Waiting)
        {
            if (Preview.Solver != null) Ui.Wrapped(Crafter.QualityMessage(check, Plans.Catalog), Palette.TextMuted);
        }
        else if (check.State != FloorState.Ready || check.Risk && (Preview.Solver?.Expert != true || check.Recipe != Preview.Recipe))
            Ui.Note(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, Crafter.QualityMessage(check, Plans.Catalog));
        if (Preview.Duration is { } time && Preview.Crafts > 0)
            Row(column, L("Time"), Preview.Crafts == 1 ? L($"About {Estimator.Describe(time)} for 1 craft") : L($"About {Estimator.Describe(time)} for {Preview.Crafts} crafts"), Palette.Text);
        Ui.EndCard();
    }

    /// <summary>The Normal result and the lowest quality found for the same steps without any reactions.</summary>
    private void DrawQuality(SolverView solver, float column)
    {
        if (!solver.AimsForQuality)
        {
            Row(column, L("Quality"), L("The fastest rotation aims only to finish the craft."), Palette.TextMuted);
            return;
        }
        if (Preview.Cosmic) Row(column, L("Aim"), L("Full quality"), Palette.TextMuted);
        if (solver.MaxQuality <= 0 || solver.Quality < 0)
        {
            Row(column, L("Quality"), L("Raphael didn't say how much quality it reaches."), Palette.TextMuted);
            return;
        }
        Row(column, L("Quality"), solver.Fixed.NormalQuality == null
            ? L($"{solver.Quality:N0} of {solver.MaxQuality:N0}")
            : L($"{solver.Quality:N0} of {solver.MaxQuality:N0} on Normal steps"), Palette.Text);
        if (Preview.Cosmic && Preview.Collectable)
            Row(column, L("Collectability"), L($"{Logic.CosmicLogCrafts.Collectability(Math.Min(solver.Quality, solver.MaxQuality)):N0} of {Logic.CosmicLogCrafts.Collectability(solver.MaxQuality):N0}"),
                Palette.Text);
        if (solver.HqPercent is { } hq) Row(column, L("HQ"), HqChance.Describe(hq), Palette.Text);
        if (solver.Fixed.MinimumQuality is { } low && low < solver.Quality)
            Ui.Note(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, L($"With the same steps, quality can fall to {low:N0} as conditions change."));
        else if (solver.Fixed.Verdict == RotationVerdict.AtRisk)
            Ui.Note(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, L("Changing conditions can stop this rotation from finishing."));
        else if ((solver.Fixed.Verdict == RotationVerdict.Unknown || solver.Fixed.NormalQuality == null) && Preview.Qualification.State == FloorState.Ready)
            Ui.Wrapped(L("This rotation could not be checked under changing conditions."), Palette.TextMuted);
        if (solver.Expert && Preview.Qualification.State == FloorState.Ready)
            Ui.Note(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, ExpertWarning);
    }

    private float SolverColumn()
    {
        var widest = 0f;
        void Include(string label) => widest = MathF.Max(widest, ImGui.CalcTextSize(label).X);

        if (Preview.Recipe is { RequiredQuality: > 0 }) Include(L("Required"));
        if (Preview.Solver is { } solver)
        {
            Include(L("Rotation"));
            Include(L("Quality"));
            if (Preview.Cosmic && solver.AimsForQuality) Include(L("Aim"));
            if (solver.AimsForQuality && solver.MaxQuality > 0 && solver.Quality >= 0)
            {
                if (Preview.Cosmic && Preview.Collectable) Include(L("Collectability"));
                if (solver.HqPercent != null) Include(L("HQ"));
            }
        }
        if (Preview.Duration != null && Preview.Crafts > 0) Include(L("Time"));
        return widest + 10 * Ui.S;
    }

    private static void Row(float column, string label, string value, Vector4 color)
    {
        var width = Ui.CardInnerWidth;
        if (column + ImGui.CalcTextSize(value).X > width)
        {
            Ui.Wrapped(label, Palette.TextMuted, width);
            Ui.Wrapped(value, color, width);
            return;
        }
        var at = ImGui.GetCursorScreenPos();
        Ui.Text(label, Palette.TextMuted);
        ImGui.SetCursorScreenPos(new Vector2(at.X + column, at.Y));
        Ui.Text(value, color);
    }

    // ------------------------------------------------------------------ the materials

    private void DrawMaterials(GameCatalog catalog, float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        var head = ImGui.GetCursorScreenPos();
        using (Ui.F.Strong.Push()) Ui.Text(Preview.Cosmic ? L("Materials from your bags and Cosmopouch") : L("Materials from your bags"));
        var after = ImGui.GetCursorScreenPos();
        var (enough, color, icon) = Preview.BagsUnknown ? (L("Bags not read yet"), Palette.TextMuted, FontAwesomeIcon.Clock)
            : Preview.Most == 0 ? (L("Not enough for one craft"), Palette.Warn, FontAwesomeIcon.ExclamationTriangle)
            : Preview.Most >= Logic.BagCrafts.Limit ? (L($"Enough for {Preview.Most:N0}+ crafts"), Palette.Accent, FontAwesomeIcon.Check)
            : Preview.Most == 1 ? (L("Enough for 1 craft"), Palette.Accent, FontAwesomeIcon.Check)
            : (L($"Enough for {Preview.Most:N0} crafts"), Palette.Accent, FontAwesomeIcon.Check);
        var cw = Ui.ChipWidth(enough, icon);
        ImGui.SetCursorScreenPos(new Vector2(head.X + Ui.CardInnerWidth - cw, head.Y));
        Ui.Chip(enough, color, icon);
        ImGui.SetCursorScreenPos(after);
        ImGui.Dummy(new Vector2(0, 2 * s));

        var dl = ImGui.GetWindowDrawList();
        var inner = Ui.CardInnerWidth;
        var d = 28 * s;
        var rowH = 40 * s;
        foreach (var m in Preview.Materials)
        {
            var at = ImGui.GetCursorScreenPos();
            var mid = at.Y + rowH / 2;
            Ui.DrawItemIcon(dl, catalog.ItemIcon(m.ItemId), new Vector2(at.X, mid - d / 2), d);
            var right = Preview.Cosmic ? L($"{m.InBags:N0} held") : L($"{m.InBags:N0} in your bags");
            var made = m.CraftedFirst > 0 ? L($"{m.CraftedFirst:N0} crafted first") : null;
            float rightW;
            using (Ui.F.Small.Push()) rightW = ImGui.CalcTextSize(right).X;
            var madeW = made == null ? 0 : Ui.ChipWidth(made, FontAwesomeIcon.Hammer) + 8 * s;
            var room = inner - d - 12 * s - rightW - madeW - 12 * s;
            var lh = ImGui.GetTextLineHeight();
            using (Ui.F.Strong.Push())
                dl.AddText(new Vector2(at.X + d + 12 * s, mid - lh), Palette.U32(Palette.Text), Ui.Fit(catalog.ItemName(m.ItemId), room));
            using (Ui.F.Small.Push())
            {
                dl.AddText(new Vector2(at.X + d + 12 * s, mid + 1 * s), Palette.U32(Palette.TextMuted), Ui.Fit(L($"{m.PerCraft} a craft"), room));
                var shortOfOne = m.InBags + m.CraftedFirst < m.PerCraft;
                dl.AddText(new Vector2(at.X + inner - rightW, mid - ImGui.GetTextLineHeight() / 2), Palette.U32(shortOfOne ? Palette.Warn : Palette.TextMuted), right);
            }
            if (made != null)
            {
                ImGui.SetCursorScreenPos(new Vector2(at.X + inner - rightW - madeW, mid - 10 * s));
                Ui.Chip(made, Palette.Accent, FontAwesomeIcon.Hammer);
            }
            ImGui.SetCursorScreenPos(new Vector2(at.X, at.Y + rowH));
        }
        ImGui.Dummy(new Vector2(inner, 0));
        if (Preview.Short.Count > 0)
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
            ImGui.SameLine(0, 8 * s);
            var lacks = string.Join(", ", Preview.Short.Take(4).Select(x => x.Reason is { } why
                ? $"{catalog.ItemName(x.ItemId)} ({why})"
                : $"{x.Missing:N0}× {catalog.ItemName(x.ItemId)}"));
            Ui.Wrapped(Preview.Crafts == 1 ? L($"For 1 craft your bags lack {lacks}.") : L($"For {Preview.Crafts:N0} crafts your bags lack {lacks}."), Palette.Warn);
        }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ how many

    private void DrawChoices(float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        using (Ui.Setting(L("How many to craft"), string.Join(", ", Amounts)))
        {
            using (Ui.F.Strong.Push()) Ui.Text(L("How many to craft"));
            var amount = Settings.AsManyAsPossible ? 1 : 0;
            if (Ui.Segmented("##workbenchamount", Amounts, ref amount, MathF.Min(Ui.CardInnerWidth, 420 * s)))
            { Settings.AsManyAsPossible = amount == 1; Config.Save(); }
            ImGui.Dummy(new Vector2(0, 2 * s));
            if (!Settings.AsManyAsPossible)
            {
                var crafts = Settings.Crafts;
                if (Ui.Stepper("##workbenchcrafts", ref crafts, 1, Logic.BagCrafts.Limit, 150)) { Settings.Crafts = crafts; Config.Save(); }
            }
            else if (!Ui.Collecting)
                Ui.Wrapped(Preview.Most > 0 ? Preview.Most == 1 ? L("That's 1 craft with what's in your bags now.") : L($"That's {Preview.Most:N0} crafts with what's in your bags now.")
                    : L("Your bags don't hold enough for one craft yet."), Palette.TextMuted);
        }
        ImGui.Dummy(new Vector2(0, 4 * s));
        var hq = Settings.AimForHq;
        if (Ui.Checkbox(L("Aim for high quality"), ref hq, L("Aim for HQ on the item and its parts. With this off, each recipe still targets its required quality.")))
        { Settings.AimForHq = hq; Config.Save(); }
        if (!Ui.Collecting && Preview.Cosmic) Ui.Wrapped(L("A Cosmic recipe always aims for full quality, whatever this says."), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 2 * s));
        var food = Settings.UseConsumables;
        if (Ui.Checkbox(L("Use food and medicine"), ref food,
                L("Eats and takes medicine before the crafts on this page, Cosmic ones too, from your bags, while they last; the solver counts them. Off: crafted without them.")))
        { Settings.UseConsumables = food; Config.Save(); }
        if (!Ui.Collecting)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
            using (Ui.F.Small.Push()) Ui.Wrapped(ConsumablesNote.CraftingLine(Context), Palette.TextMuted);
        }
        ImGui.Dummy(new Vector2(0, 2 * s));
        Ui.Wrapped(L("Repairs and materia extraction follow your settings under Crafting."), Palette.TextMuted);
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ compact card

    Page? ICompactView.Home => this;
    CompactClaim ICompactView.Claim => new(Run.Active, false, WorkbenchRun.Key, false);

    CompactState ICompactView.State
    {
        get
        {
            var catalog = Plans.Catalog;
            if (!Run.Active)
            {
                module.Watch();
                // What Start would craft now (the recipe picked in the crafting log), not the last run's.
                var next = catalog != null && WorkbenchPreview.RecipeFor(catalog, Settings.Recipe) is { } recipe ? catalog.ItemName(recipe.ItemId) : L("Crafter");
                var planned = Settings.AsManyAsPossible ? L("As many as the bags allow")
                    : Settings.Crafts == 1 ? L("1 craft planned") : L($"{Settings.Crafts} crafts planned");
                if (Preview.Current && Preview.Qualification.State == FloorState.Ready && StartWarning is { } warning)
                    return new(Palette.Warn, next, warning, null, "");
                return new(Run.Problem ? Palette.Warn : Palette.TextMuted, next, planned, null, "");
            }
            var name = Run.Target is { } t && catalog != null ? catalog.ItemName(t.ItemId) : L("Crafter");
            var fraction = Run.Wanted > 0 ? Math.Clamp(Run.Done / (float)Run.Wanted, 0f, 1f) : (float?)null;
            return new(Run.Problem ? Palette.Warn : Run.Paused ? Palette.Warn : Palette.Accent, name, Run.Status, fraction,
                Run.Wanted > 0 ? L($"{Run.Done} of {Run.Wanted} crafted") : "");
        }
    }

    IReadOnlyList<FooterAction> ICompactView.Actions => Actions.ToArray();

    /// <summary>The craft under way, the recipes still to come, and the run's log.</summary>
    CompactDetails ICompactView.Details
    {
        get
        {
            if (!Run.Active || Plans.Catalog is not { } catalog) return CompactDetails.Empty with { Glyph = Icon };
            var crafter = Run.Crafter;
            var current = crafter.Current is { } job
                ? new CompactNow(catalog.ItemName(job.Recipe.ItemId), Run.Status, catalog.ItemIcon(job.Recipe.ItemId), 0, job.Hq)
                : Run.Target is { } t ? new CompactNow(catalog.ItemName(t.ItemId), Run.Status, catalog.ItemIcon(t.ItemId)) : (CompactNow?)null;
            var next = CompactText.First(crafter.Upcoming.Select(j => new CompactStep(catalog.ItemName(j.Recipe.ItemId),
                j.Crafts == 1 ? L("1 craft") : L($"{j.Crafts} crafts"), catalog.ItemIcon(j.Recipe.ItemId))), RunFeed.NextSteps);
            var log = RunFeed.Latest(Run.Lines);
            return new(Icon, current, next, log, CompactText.Timing(null, Run.Elapsed));
        }
    }
}
