using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.UI;

/// <summary>
/// The Cosmic Exploration plan on the Plan page: per ticked class, the mission it takes and why, the pace, and the
/// food suggestion. It leads the page: with no order the page is this plan, with its own status and buttons.
/// </summary>
internal sealed class CosmicPlanSection : IPlanLead
{
    private readonly CoreContext core;
    private readonly CosmicModule module;
    private readonly HashSet<uint> openSkipped = new();

    public CosmicPlanSection(CoreContext core, CosmicModule module)
    {
        this.core = core;
        this.module = module;
    }

    private Configuration Config => core.Config;
    private PlanService Plans => core.Plans;
    private string WaitingForPreview => Config.Cosmic.Goal == CosmicGoal.Tools && !module.ToolJournal.Live
        ? L("Visit a Cosmic Exploration planet to update your tool and research readings.")
        : L("Working out the missions…");

    /// <summary>Shown when classes are ticked for Cosmic Exploration and the order is empty, or while the loop runs.</summary>
    public bool Shows => Config.Cosmic.Classes.Any(c => c is >= 8 and <= 18) && (Config.Order.IsEmpty || module.Loop.Active);

    /// <summary>Why the loop didn't start from here, shown above the plan.</summary>
    private string? cosmicStartProblem;

    /// <summary>To the Cosmic Exploration page, where the loop shows what it does.</summary>
    private void ShowLoop() => core.Main.Select<CosmicPage>();

    public (string Text, Vector4 Color) Status
    {
        get
        {
            var loop = module.Loop;
            if (loop.Active) return (L($"Cosmic Exploration: {loop.Status}"), Palette.Accent);
            var plan = module.Planner.RequestClassPreview();
            if (plan == null) return (L($"Cosmic Exploration: {WaitingForPreview}"), Palette.TextMuted);
            if (!plan.Settled) return (L("Cosmic Exploration: working out the missions"), Palette.TextMuted);
            if (plan.AllDone) return (L("Cosmic Exploration: every ticked class is at the goal"), Palette.Accent);
            return plan.Best is { Ranking.Best: { } } best
                ? (L($"Cosmic Exploration: about {plan.CreditsPerHour:N0} {Unit(Config.Cosmic.Goal)} an hour with {CosmicPlanner.JobName(best.ClassJob)}"), Palette.Accent)
                : (L("Cosmic Exploration: no class has a mission it can do yet"), Palette.Warn);
        }
    }

    public IEnumerable<FooterAction> Actions
    {
        get
        {
            var loop = module.Loop;
            if (loop.Active)
            {
                yield return new FooterAction(L("Show the loop"), Ui.Kind.Ghost, FontAwesomeIcon.Rocket, ShowLoop);
                foreach (var a in CosmicPage.CosmicRunActions(loop)) yield return a;
                yield break;
            }
            yield return new FooterAction(L("Clear"), Ui.Kind.Ghost, FontAwesomeIcon.Times, () =>
                {
                    Config.Cosmic.Classes.Clear();
                    cosmicStartProblem = null;
                    Config.Save();
                },
                Tooltip: L("Unticks the crafters and gatherers on the Cosmic Exploration page, so this page goes back to the order. The goal, extras and shopping list stay."));
            yield return new FooterAction(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => Services.Framework.RunOnFrameworkThread(() =>
                {
                    cosmicStartProblem = loop.Start();
                    if (cosmicStartProblem == null) ShowLoop();
                }),
                Tooltip: L("Starts the Cosmic Exploration loop with this plan: the missions each class reliably golds, until the goal is met."));
        }
    }

    public void Draw(GameCatalog catalog)
    {
        var s = Ui.S;
        var w = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * s);
        var plan = module.Planner.RequestClassPreview(hints: true);
        var cs = Config.Cosmic;
        Ui.Heading(L("Cosmic Exploration"), plan == null ? WaitingForPreview : plan.Planet is { } p ? L($"On {p.Name()}: {GoalLine(cs)}.") : null);
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (cosmicStartProblem != null && !module.Loop.Active)
        {
            Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
            ImGui.SameLine(0, 8 * s);
            Ui.Wrapped(L($"Can't start: {cosmicStartProblem}"), Palette.Warn, w);
            ImGui.Dummy(new Vector2(0, 2 * s));
        }
        if (plan == null) return;
        if (plan.Problem != null)
        {
            Ui.BeginCard(Palette.WithAlpha(Palette.Warn, 0.08f), width: w);
            Ui.Wrapped(plan.Problem, Palette.Warn);
            Ui.EndCard();
            if (plan.Order != null) DrawCosmicOrder(plan, w);
            return;
        }
        if (plan.AllDone)
        {
            Ui.BeginCard(width: w);
            Ui.Wrapped(cs.Goal == CosmicGoal.ClassLevel ? L($"Every selected class has reached level {cs.LevelTarget}.") : cs.Goal == CosmicGoal.Tools
                ? L($"Every ticked class's tool is at {Run.CosmicRun.ToolName(cs.ToolTarget)} or past it.")
                : L($"Every ticked class has {cs.ScoreTarget:N0} class score or more."), Palette.Accent);
            Ui.EndCard();
            DrawCosmicOrder(plan, w);
            return;
        }

        if (!plan.Settled)
        {
            DrawPlanning(plan, w);
            return;
        }

        // The pace and the time to the goal.
        Ui.BeginCard(width: w);
        if (plan.Best is { Ranking.Best: { } top } best)
        {
            using (Ui.F.Strong.Push()) Ui.Text(cs.Goal == CosmicGoal.ClassLevel ? L($"Experience for {CosmicPlanner.JobName(best.ClassJob)}")
                : L($"About {plan.CreditsPerHour:N0} {Unit(cs.Goal)} an hour"));
            var line = plan.ToGoal is { } t
                ? plan.CreditsNeeded > 0
                    ? L($"with {CosmicPlanner.JobName(best.ClassJob)} on {top.Mission.Label}, so about {CosmicPage.Duration(t)} for the {plan.CreditsNeeded:N0} still to earn.")
                    : L($"with {CosmicPlanner.JobName(best.ClassJob)} on {top.Mission.Label}, for {CosmicPage.Duration(t)}.")
                : L($"with {CosmicPlanner.JobName(best.ClassJob)} on {top.Mission.Label}.");
            Ui.Wrapped(line, Palette.TextMuted);
            if (cs.Goal == CosmicGoal.Tools)
                using (Ui.F.Small.Push())
                    Ui.Wrapped(L("Useful research: what fits under the tool's cap, research for the next stage in full and research only needed for later stages at a tenth."), Palette.TextFaint);
            using (Ui.F.Small.Push())
                Ui.Wrapped(L("Estimates until the missions have been done a few times; after that they go by what runs of them paid and took."), Palette.TextFaint);
        }
        else Ui.Wrapped(L("No ticked class has a mission it can do yet; see below."), Palette.TextMuted);
        if (!plan.RanksKnown)
            using (Ui.F.Small.Push())
                Ui.Wrapped(L("Which mission classes you've opened is read once you're on a planet; until then it goes by level."), Palette.TextFaint);
        var workedOut = module.Planner.WorkedOutAt;
        if (workedOut != default)
        {
            using (Ui.F.Small.Push()) Ui.Text(L($"Worked out at {workedOut:HH:mm}."), Palette.TextFaint);
            ImGui.SameLine(0, 8 * s);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 4 * s);
        }
        if (Ui.LinkButton(L("Work it out again"), Palette.TextMuted, FontAwesomeIcon.Redo,
                L("Judges the missions again, with what Provenance has worked out since (the plan otherwise stays as it is until the planet, crafters, gear or food change)."),
                "##replan"))
            Services.Framework.RunOnFrameworkThread(module.Planner.Replan);
        // Where the missions are crafted: a note when the planet has no crafting place (the run crafts where it stands).
        if (plan.Planet is { } planet && cs.Classes.Any(Core.Logic.Character.ClassJobs.IsCrafter)
            && Core.Workers.PlaceChooser.CraftNote(core, planet.Territory(), cosmic: true) is { } placeNote)
            Core.UI.Pages.PlacesPage.DrawCraftNote(core, placeNote, "##cosmicplaces");
        if (!cs.UseConsumables && cs.EatsConsumables && CosmicPlanner.InUse(core) != null)
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Icon(FontAwesomeIcon.Utensils, Palette.Accent, small: true);
            ImGui.SameLine(0, 8 * s);
            Ui.Wrapped(L("Using the food and medicine picked on the Character page, from your bags, while they last."), Palette.Text);
        }
        if (cs.UseConsumables)
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Icon(FontAwesomeIcon.Utensils, Palette.Accent, small: true);
            ImGui.SameLine(0, 8 * s);
            Ui.Text(L("Using food and medicine from your bags while they last."), Palette.Text);
            ImGui.SameLine(0, 10 * s);
            if (Ui.LinkButton(L("Stop using them"), Palette.TextMuted, null, L("Judge and craft without food and medicine again."), "##noconsumables"))
            {
                cs.UseConsumables = false;
                Config.Save();
            }
        }
        Ui.EndCard();

        foreach (var c in plan.Classes) DrawCosmicClass(c, w);
        if (plan.Order != null) DrawCosmicOrder(plan, w);
    }

    /// <summary>The tool and score goals: every ticked class in the order the run takes them, with where each stands.</summary>
    private void DrawCosmicOrder(CosmicPlan plan, float w)
    {
        var s = Ui.S;
        var cs = Config.Cosmic;
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Order"));
        using (Ui.F.Small.Push())
            Ui.Wrapped(L("Highest weight first; classes of the same weight take turns, the one furthest behind first."), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 2 * s));
        foreach (var c in plan.Order!.OrderBy(c => c.Done).ThenByDescending(c => c.Weight).ThenBy(c => c.Progress))
        {
            var name = CosmicPlanner.JobName(c.ClassJob);
            var where = cs.Goal == CosmicGoal.ClassLevel ? L($"Level {c.Progress} of {cs.LevelTarget}") : cs.Goal == CosmicGoal.Tools
                ? c.Progress >= 0 ? Run.CosmicRun.ToolName((int)c.Progress) : L("no tool")
                : c.Progress >= 0 ? L($"{c.Progress:N0} class score") : L("score not read yet");
            var (note, color) = c.Done ? (L("at the goal"), Palette.Accent)
                : c.ClassJob == plan.Focus ? (plan.Planet is { } p ? L($"next, on {p.Name()}") : L("next"), Palette.Accent)
                : c.Blocked != null ? (c.Blocked, Palette.TextMuted)
                : (L("waits its turn"), Palette.TextMuted);
            Ui.Chip(name, Palette.ClassJobColor(c.ClassJob), job: c.ClassJob);
            ImGui.SameLine(0, 10 * s);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6 * s);
            using (Ui.F.Small.Push()) Ui.Wrapped(L($"{where}, weight {c.Weight}: {note}."), color);
        }
        Ui.EndCard();
    }

    /// <summary>What the pace counts in, by goal.</summary>
    private string Unit(CosmicGoal goal) => goal switch
    {
        CosmicGoal.Tools => L("useful research"),
        CosmicGoal.ClassScore => L("class score"),
        CosmicGoal.ClassLevel => L("relative EXP"),
        CosmicGoal.ShoppingList when core.Plans.Catalog is { } catalog && Game.Cosmic.CurrentPlanet is { } p =>
            catalog.ItemNamePlural(module.Planner.ShoppingCurrency(Config.Cosmic, catalog.Cosmic(), p)),
        _ => L("Cosmocredits"),
    };

    /// <summary>
    /// While Raphael works the rotations out: a small orbit, what's done of what, and how long until the best found so far
    /// is taken. With Reduce motion the orbit stands still.
    /// </summary>
    private static void DrawPlanning(CosmicPlan plan, float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w, padding: 22);
        var start = ImGui.GetCursorScreenPos();
        var size = 64 * s;
        var c = start + new Vector2(size / 2);
        var dl = ImGui.GetWindowDrawList();
        // A planet with a moon going round it.
        var orbit = 26 * s;
        dl.AddCircle(c, orbit, Palette.U32(Palette.Line), 48, 1.2f * s);
        dl.AddCircleFilled(c, 11 * s, Palette.U32(Palette.Raised));
        dl.AddCircle(c, 11 * s, Palette.U32(Palette.WithAlpha(Palette.Accent, 0.45f)), 32, 1.5f * s);
        var angle = Ui.ReduceMotion ? -MathF.PI / 2 : (float)(ImGui.GetTime() * 2.4) - MathF.PI / 2;
        for (var i = 3; i >= 1; i--)
        {
            // A short fading trail behind the moon.
            var a = angle - i * 0.22f;
            if (Ui.ReduceMotion) break;
            dl.AddCircleFilled(c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * orbit, (4.5f - i) * s, Palette.U32(Palette.WithAlpha(Palette.Accent, 0.35f - i * 0.08f)));
        }
        dl.AddCircleFilled(c + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * orbit, 5 * s, Palette.U32(Palette.Accent));
        ImGui.Dummy(new Vector2(size));

        ImGui.SameLine(0, 18 * s);
        ImGui.BeginGroup();
        var textW = Ui.CardInnerWidth - size - 18 * s;
        using (Ui.F.Strong.Push()) Ui.Text(L("Working out the best missions"));
        Ui.Wrapped(L($"Provenance works out how each mission goes with your classes' gear. The best it finds within {Core.Game.Raphael.ThinkSeconds} seconds is used, and the plan stays as it is after that."), Palette.TextMuted, textW);
        ImGui.Dummy(new Vector2(0, 2 * s));
        var fraction = plan.Total == 0 ? 0f : (float)plan.Judged / plan.Total;
        Ui.Bar("##cosmicplanning", fraction, Palette.Accent, MathF.Min(textW, 360 * s));
        using (Ui.F.Small.Push())
            Ui.Muted(plan.Total == 1 ? L($"{plan.Judged} of {plan.Total} mission worked out, {Math.Ceiling(plan.SecondsLeft):0} seconds at most") : L($"{plan.Judged} of {plan.Total} missions worked out, {Math.Ceiling(plan.SecondsLeft):0} seconds at most"));
        ImGui.EndGroup();
        Ui.EndCard();
    }

    private void DrawCosmicClass(CosmicClassPlan c, float w)
    {
        var s = Ui.S;
        var name = CosmicPlanner.JobName(c.ClassJob);
        Ui.BeginCard(width: w);
        Ui.Chip(c.Level > 0 ? L($"{name}, level {c.Level}") : name, Palette.ClassJobColor(c.ClassJob), job: c.ClassJob);
        if (c.Problem != null)
        {
            Ui.Wrapped(c.Problem, Palette.Warn);
            Ui.EndCard();
            return;
        }
        if (c.Ranking.Best is { } best)
        {
            var tier = best.Judgement.Tier;
            Ui.Text(best.Mission.Label, Palette.Text);
            ImGui.SameLine(0, 10 * s);
            Ui.Chip(best.Mission.Mastery ? L("Tool Mastery") : tier.Name(), tier == Tier.Gold ? Palette.Warn : Palette.TextMuted);
            var unit = Unit(Config.Cosmic.Goal);
            Ui.Wrapped(Config.Cosmic.Goal == CosmicGoal.ClassLevel ? L($"Best estimated experience for this class. {Capital(best.Judgement.Reason)}.")
                : L($"About {best.ValuePerHour:N0} {unit} an hour ({best.Value:N0} a mission). {Capital(best.Judgement.Reason)}."), Palette.TextMuted);
            if (c.Ranking.SilverOnly)
                using (Ui.F.Small.Push()) Ui.Wrapped(L("No mission reaches gold reliably with this gear, so the loop takes silver ones for now."), Palette.Warn);
        }
        else if (c.Ranking.Skipped.Any(x => x.Reason == CosmicPlanner.StillWorking))
            Ui.Wrapped(L($"Provenance didn't finish working out these missions within {Core.Game.Raphael.ThinkSeconds} seconds. \"Work it out again\" in a moment: the ones it finished meanwhile are kept."), Palette.TextMuted);
        else
            Ui.Wrapped(L("No mission it can open reaches silver with this gear."), Palette.Warn);

        if (!Config.Cosmic.UseConsumables && c.Hint is { } hint) DrawHint(hint);

        // The missions it won't take, with why: folded away.
        var skipped = c.Ranking.Skipped.Where(x => x.Reason != CosmicPlanner.StillWorking).ToList();
        if (skipped.Count > 0)
        {
            var open = openSkipped.Contains(c.ClassJob);
            if (Ui.LinkButton(open ? L("Hide the ones it skips") : L($"Why not the others ({skipped.Count})"), Palette.TextMuted,
                    open ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown, null, "##skipped" + c.ClassJob))
            {
                if (open) openSkipped.Remove(c.ClassJob);
                else openSkipped.Add(c.ClassJob);
            }
            if (open)
                foreach (var x in skipped.Take(30))
                    using (Ui.F.Small.Push()) Ui.Wrapped(L($"{x.Mission.Label}: {x.Reason}."), Palette.TextMuted);
        }
        Ui.EndCard();
    }

    /// <summary>"With 4× Rroneek Steak and 8× Cunning Craftsman's Draught, Weaver reliably golds B: … instead: about 40 min sooner."</summary>
    private void DrawHint(ConsumableHint hint)
    {
        var s = Ui.S;
        var catalog = Plans.Catalog!;
        ImGui.Dummy(new Vector2(0, 2 * s));
        var things = new List<string>();
        if (hint.FoodCount > 0) things.Add($"{hint.FoodCount}× {catalog.ItemName(hint.Food)}{(hint.FoodHq ? L(" (HQ)") : "")}");
        if (hint.MedicineCount > 0) things.Add($"{hint.MedicineCount}× {catalog.ItemName(hint.Medicine)}{(hint.MedicineHq ? L(" (HQ)") : "")}");
        var gain = hint.MinutesSaved is > 1 and var m ? L($"about {CosmicPage.Duration(TimeSpan.FromMinutes(m))} sooner to the goal")
            : L($"about {hint.ExtraPerHour:N0} more Cosmocredits an hour");
        var thingList = string.Join(L(" and "), things);
        Ui.Icon(FontAwesomeIcon.Lightbulb, Palette.Accent, small: true);
        ImGui.SameLine(0, 8 * s);
        Ui.Wrapped(L($"With {thingList}, {CosmicPlanner.JobName(hint.ClassJob)} reliably reaches {hint.With.Judgement.Tier.Word()} on {hint.With.Mission.Label} instead of {hint.Without.Mission.Label}: {gain}. When they run out, it goes back to the missions it reaches without them."), Palette.Text);
        if (Ui.Button(L("Use them"), Ui.Kind.Secondary, FontAwesomeIcon.Utensils, id: "##useconsumables" + hint.ClassJob,
                tooltip: L("Eats and takes medicine as set under Settings, Crafting, from your bags, while they last.")))
        {
            Config.Cosmic.UseConsumables = true;
            Config.Save();
        }
    }

    private static string GoalLine(CosmicSettings s) => s.Goal switch
    {
        CosmicGoal.Cosmocredits => L($"up to {s.CreditsTarget:N0} Cosmocredits"),
        CosmicGoal.ShoppingList => L("the shopping list"),
        CosmicGoal.Tools => L($"cosmic tools up to {Run.CosmicRun.ToolName(s.ToolTarget)}"),
        CosmicGoal.ClassScore => L($"class score up to {s.ScoreTarget:N0}"),
        CosmicGoal.ClassLevel => L($"class levels up to {s.LevelTarget}"),
        _ => L("until stopped"),
    } + (s.TimeLimitMinutes > 0 ? L($", for at most {CosmicPage.Duration(TimeSpan.FromMinutes(s.TimeLimitMinutes))}") : "");

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
