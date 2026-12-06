using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.UI;

/// <summary>
/// Cosmic Exploration (Expeditions): the planet and the crafters the loop works with, the goal and time limit, the
/// extras it may take on, the shopping list, and the loop's progress. The plan itself is on the Plan page.
/// </summary>
internal sealed class CosmicPage : Page
{
    private string? startProblem;

    private readonly CosmicModule module;

    public CosmicPage(CoreContext core, CosmicModule module) : base(core) => this.module = module;

    public override string Title => L("Cosmic Exploration");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Rocket;

    private Run.CosmicRun Loop => module.Loop;
    private CosmicSettings S => Config.Cosmic;

    public override (string Text, Vector4 Color)? Status
        => Loop.Active ? (Loop.Status, Palette.Accent)
            : Loop.Problem != null ? (L("The loop stopped with a problem; see below"), Palette.Warn)
            : (L("Changes are saved as you make them"), Palette.TextFaint);

    public override (Vector4 Color, bool Pulse)? Live => Loop.Active ? (Palette.Accent, true) : null;

    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            if (Loop.Active)
            {
                foreach (var a in CosmicRunActions(Loop)) yield return a;
                yield break;
            }
            yield return new FooterAction(L("See the plan"), Ui.Kind.Secondary, FontAwesomeIcon.ListUl, Context.ShowPlan,
                Tooltip: L("Which mission each class would take, what it pays an hour, and how long the goal takes."));
            yield return new FooterAction(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play,
                () => Services.Framework.RunOnFrameworkThread(() => { startProblem = Loop.Start(); }));
        }
    }


    /// <summary>The Cosmic loop's buttons while it runs: Stop, and Pause / Resume.</summary>
    public static IEnumerable<FooterAction> CosmicRunActions(Run.CosmicRun loop)
    {
        yield return new FooterAction(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop, () => Services.Framework.RunOnFrameworkThread(() => loop.Stop()),
            Tooltip: loop.Paused ? L("Ends the loop. A mission under way stays as it is.") : L("Stops once the item being crafted is finished. A mission under way stays as it is."));
        if (loop.Paused)
            yield return new FooterAction(L("Resume"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => Services.Framework.RunOnFrameworkThread(loop.Resume), Tooltip: L("Carries on where it paused."));
        else if (loop.Pausing)
            yield return new FooterAction(L("Keep going"), Ui.Kind.Secondary, FontAwesomeIcon.Play, () => Services.Framework.RunOnFrameworkThread(loop.Resume), Tooltip: L("Never mind the pause."));
        else
            yield return new FooterAction(L("Pause"), Ui.Kind.Secondary, FontAwesomeIcon.Pause, () => Services.Framework.RunOnFrameworkThread(loop.Pause),
                Tooltip: L("Pauses after the item being crafted, otherwise right away (a trip, buying, fortunes or gathering stop where they are; fishing reels in). A mission's own time limit keeps running meanwhile."));
    }

    public override void Draw()
    {
        var s = Ui.S;
        var w = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * s);
        Ui.Heading(L("Cosmic Exploration"), L("Stellar missions on the planets. The loop takes the mission that brings the goal the most among those each ticked class reliably golds with its gear (silver when none does), crafts, gathers or fishes it and reports it, until the goal is met."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        // Read unseen by the search: the settings alone.
        if (!Ui.Collecting)
        {
            OtherPluginsNotice.Draw(Context, w);
            if (startProblem != null && !Loop.Active)
            {
                Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
                ImGui.SameLine(0, 8 * s);
                Ui.Wrapped(L($"Can't start: {startProblem}"), Palette.Warn, w);
                ImGui.Dummy(new Vector2(0, 2 * s));
            }
            if (Loop.Active || Loop.Lines.Count > 0) DrawProgress(w);
        }
        DrawWhere(w);
        DrawGoal(w);
        using (var byClass = Ui.Reveal(CosmicPlanner.ByClass(S.Goal), GoalRef))
            if (byClass) DrawClasses(w);
        DrawExtras(w);
        DrawShopping(w);
    }

    // ------------------------------------------------------------------ progress

    private void DrawProgress(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(Loop.Active ? L("Under way") : L("Last run"));
        if (Loop.Active) Ui.Wrapped(Loop.Status, Palette.Text);
        if (Loop.Mission is { } m)
        {
            Ui.Chip(m.Label, Palette.Accent, FontAwesomeIcon.Rocket);
            if (Loop.CraftStatus.Length > 0) { ImGui.SameLine(0, 8 * s); Ui.Muted(Loop.CraftStatus); }
        }
        var parts = new List<string> { Loop.Missions == 1 ? L($"{Loop.Missions} mission") : L($"{Loop.Missions} missions") };
        if (Loop.Golds > 0) parts.Add(L($"{Loop.Golds} gold"));
        if (Loop.Active) parts.Add(L($"+{Loop.Earned:N0} Cosmocredits"));
        if (Loop.Active) parts.Add(Duration(Loop.Elapsed));
        using (Ui.F.Small.Push()) Ui.Muted(string.Join(", ", parts));
        ImGui.Dummy(new Vector2(0, 2 * s));
        foreach (var (at, text, problem) in Loop.Lines.Reverse().Take(8))
        {
            using (Ui.F.Small.Push())
            {
                Ui.Text(at.ToString("HH:mm"), Palette.TextFaint);
                ImGui.SameLine(0, 10 * s);
                Ui.Wrapped(text, problem ? Palette.Warn : Palette.TextMuted);
            }
        }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ planet and crafters

    private List<DropdownItem>? planetItems;

    private void DrawWhere(float w)
    {
        Ui.BeginCard(width: w);
        var here = Game.Cosmic.CurrentPlanet;
        if (S.Goal == CosmicGoal.Tools)
        {
            using (Ui.F.Strong.Push()) Ui.Text(L("Planet"));
            Ui.Wrapped(L("For the cosmic tools the loop picks the planet itself: whichever open planet's missions bring the class it's on the most research it still needs."), Palette.TextMuted);
            if (here is { } now)
                using (Ui.F.Small.Push()) Ui.Wrapped(L($"You're on {now.Name()}: {module.Planner.Currency(Planets.Cosmocredit):N0} of {Planets.CosmocreditCap:N0} Cosmocredits."), Palette.TextMuted);
        }
        // The planet to pick and the classes to switch between: not for the cosmic tools, which pick both themselves.
        using (var picking = Ui.Reveal(S.Goal != CosmicGoal.Tools, GoalRef))
            if (picking) DrawPlanet(here);
        Ui.EndCard();
    }

    /// <summary>The planet picked, what's at hand there, and (for goals that aren't by class) the classes and missions.</summary>
    private void DrawPlanet(Planet? here)
    {
        using (Ui.Section(L("Planet")))
            DrawPlanetPicker(here);
        using (var crafters = Ui.Reveal(!CosmicPlanner.ByClass(S.Goal), GoalRef))
            if (crafters) DrawCrafters();
    }

    private void DrawPlanetPicker(Planet? here)
    {
        var s = Ui.S;
        var shown = S.Planet is >= 0 and <= 3 ? ((Planet)S.Planet).Name() : L("Where you are");
        var detail = S.Planet < 0 ? CosmicPlanner.TargetPlanet(S) is { } t ? t.Name() : null : null;
        if (Ui.DropdownField("##planet", shown, L("Pick a planet"), 320 * s, FontAwesomeIcon.GlobeAmericas, detail: detail))
        {
            planetItems = new List<DropdownItem> { new(L("Where you are"), Sub: L("The planet you're on, else the newest you've opened")) };
            foreach (var p in Planets.All)
            {
                var open = Game.Cosmic.Unlocked(p);
                planetItems.Add(new DropdownItem(p.Name(), here == p ? L("you're here") : null,
                    Sub: open ? null : L($"Opens with the quest \"{Game.Cosmic.UnlockQuestName(p)}\""), Disabled: !open,
                    Tooltip: open ? null : L($"{p.Name()} isn't open yet: it opens with the quest \"{Game.Cosmic.UnlockQuestName(p)}\".")));
            }
        }
        var pick = Ui.DropdownList("##planet", planetItems, S.Planet + 1, "");
        if (pick >= 0) { S.Planet = pick - 1; Config.Save(); }
        // What's at hand against the caps: Cosmocredits everywhere, the planet's own credits, and dronebits where there are any.
        if (!Ui.Collecting && CosmicPlanner.TargetPlanet(S) is { } at)
        {
            var parts = new List<string>
            {
                L($"{module.Planner.Currency(Planets.Cosmocredit):N0} of {Planets.CosmocreditCap:N0} Cosmocredits"),
                L($"{module.Planner.Currency(at.CreditItem()):N0} of {Planets.PlanetCreditCap:N0} {at.Name()} credits"),
            };
            if (at.Dronebit() is var bit and not 0) parts.Add(L($"{module.Planner.Currency(bit):N0} of {Planets.DronebitCap:N0} dronebits"));
            using (Ui.F.Small.Push()) Ui.Wrapped(L($"{string.Join(", ", parts)}."), Palette.TextMuted);
        }
    }

    /// <summary>The crafters (and gatherers) the loop switches between, and the missions it leaves out.</summary>
    private void DrawCrafters()
    {
        var s = Ui.S;
        ImGui.Dummy(new Vector2(0, 4 * s));
        using (Ui.Section(L("Classes"), L("The loop switches gearsets between the ticked ones, to whichever has the best mission on the board."), small: true))
            DrawClassChips();
        ImGui.Dummy(new Vector2(0, 2 * s));
        var noEx = S.NoExMissions;
        if (Ui.Checkbox(L("Leave out EX and EX+ missions"), ref noEx,
                L("Takes nothing above class A, even when EX or EX+ missions would reliably reach gold. Classes that haven't opened class A yet take their own class as usual. Sinus Ardorum's two-class missions are all EX or EX+, so they're left out too.")))
        {
            S.NoExMissions = noEx;
            Config.Save();
        }
    }

    /// <summary>
    /// Food and medicine for the crafting missions: the setting the plan's suggestion also ticks, with what's picked on the
    /// Character page and how many are in the bags.
    /// </summary>
    private void DrawConsumables()
    {
        var use = S.UseConsumables;
        if (Ui.Checkbox(L("Use food and medicine"), ref use,
                L("Eats and takes medicine for the crafting missions, from your bags, while they last; missions are judged with them too. Off: judged and crafted without them, except that Selected missions still uses them for a ticked mission whose gold needs them.")))
        {
            S.UseConsumables = use;
            Config.Save();
        }
        if (Ui.Collecting) return;
        var s = Ui.S;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
        using (Ui.F.Small.Push()) Ui.Wrapped(ConsumablesLine(), Palette.TextMuted);
        if (!S.UseConsumables && S.EatsConsumables)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
            using (Ui.F.Small.Push()) Ui.Wrapped(L("The tool and class score goals use them either way."), Palette.TextMuted);
        }
    }

    /// <summary>"Picked on the Character page: Rroneek Steak, 12 in your bags; …", or where to pick them.</summary>
    private string ConsumablesLine()
    {
        var (food, medicine) = Config.Consumables.For(Core.Logic.Character.Discipline.Hand);
        if (food.ItemId == 0 && medicine.ItemId == 0 || Plans.Catalog is not { } catalog)
            return L("No crafting food or medicine is picked yet: pick them on the Character page.");
        var parts = new[] { food, medicine }.Where(c => c.ItemId != 0)
            .Select(c => GameState.BagCount(c.ItemId) is var n and > 0 ? L($"{catalog.ItemName(c.ItemId)}, {n} in your bags") : L($"{catalog.ItemName(c.ItemId)}, none in your bags"));
        return L($"Picked on the Character page: {string.Join("; ", parts)}.");
    }

    /// <summary>A chip for each class to tick, in rows; Miner, Botanist and Fisher say on hover how they take part.</summary>
    private void DrawClassChips()
    {
        var s = Ui.S;
        ImGui.Dummy(new Vector2(0, 2 * s));
        var start = ImGui.GetCursorScreenPos();
        var inner = Ui.CardInnerWidth;
        var x = 0f;
        var y = 0f;
        var gap = 8 * s;
        var rowH = 30 * s + gap;
        void Place(float chipW)
        {
            if (x > 0 && x + chipW > inner) { x = 0; y += rowH; }
            ImGui.SetCursorScreenPos(start + new Vector2(x, y));
            x += chipW + gap;
        }
        for (uint job = 8; job <= 15; job++)
        {
            var name = CosmicPlanner.JobName(job);
            Place(Ui.ToggleChipWidth(name, job));
            var on = S.Classes.Contains(job);
            if (Ui.ToggleChip("##cj" + job, name, Palette.ClassJobColor(job), on, job))
            {
                if (on) S.Classes.Remove(job);
                else S.Classes.Add(job);
                Config.Save();
            }
            Ui.Found(name, L("Tick it and the loop takes this class's missions too."));
        }
        // Miner, Botanist and Fisher: their own missions, and two-class ones.
        for (uint job = 16; job <= 18; job++)
        {
            var name = CosmicPlanner.JobName(job);
            Place(Ui.ToggleChipWidth(name, job));
            var on = S.Classes.Contains(job);
            if (Ui.ToggleChip("##cj" + job, name, Palette.ClassJobColor(job), on, job))
            {
                if (on) S.Classes.Remove(job);
                else S.Classes.Add(job);
                Config.Save();
            }
            var tip = job == 18
                ? L($"{name} takes its own missions: it fishes at the mission's fishing hole and reports as soon as the mission is gold, or when its time is nearly up or its bait runs out. If it hasn't reached bronze by then, the mission is given up. With \"Two-class missions\" on under Extras it takes those too on Sinus Ardorum, when the crafter it pairs with is ticked.")
                : L($"{name} takes its own missions: it gathers in the mission's area and reports as soon as the mission is gold, or when its time is nearly up. If it hasn't reached bronze by then, the mission is given up. With \"Two-class missions\" on under Extras it takes those too on Sinus Ardorum, when the crafter it pairs with is ticked.");
            Ui.Tooltip(tip);
            Ui.Found(name, tip);
        }
        ImGui.SetCursorScreenPos(start + new Vector2(0, y + 30 * s));
        ImGui.Dummy(new Vector2(inner, 0));
    }

    // ------------------------------------------------------------------ goal

    private static string[] Goals => [L("Cosmocredits"), L("Shopping list"), L("Until stopped"), L("Cosmic tools"), L("Class score"), L("Class levels"), L("Selected missions")];

    private static string Goal => L("Goal");

    /// <summary>The goal, for the search: the settings that only show with some goals are hidden under it.</summary>
    private static Ui.SettingRef GoalRef => new(Goal);
    private List<DropdownItem>? goalItems;

    private void DrawGoal(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        var goal = (int)S.Goal;
        var goals = Goals;
        using (Ui.Setting(Goal, string.Join(", ", goals)))
        {
            using (Ui.F.Strong.Push()) Ui.Text(Goal);
            // Five goals side by side when they fit; a list in a narrow window or at a large text size.
            float wide;
            using (Ui.F.Strong.Push()) wide = goals.Sum(g => ImGui.CalcTextSize(g).X + 28 * s) + 8 * s;
            if (wide <= Ui.CardInnerWidth)
            {
                if (Ui.Segmented("##cosmicgoal", goals, ref goal)) { S.Goal = (CosmicGoal)goal; Config.Save(); }
            }
            else
            {
                if (Ui.DropdownField("##cosmicgoallist", goals[Math.Clamp(goal, 0, goals.Length - 1)], L("Pick a goal"), 260 * s, FontAwesomeIcon.Flag))
                    goalItems = goals.Select(g => new DropdownItem(g)).ToList();
                var picked = Ui.DropdownList("##cosmicgoallist", goalItems, goal, "");
                if (picked >= 0) { S.Goal = (CosmicGoal)picked; Config.Save(); }
            }
        }
        ImGui.Dummy(new Vector2(0, 2 * s));
        // What each goal asks for; the search reads them all.
        using (var credits = Ui.Reveal(S.Goal == CosmicGoal.Cosmocredits, GoalRef))
        {
            if (credits)
            {
                using (Ui.Setting(L("Cosmocredits to stop at"), L("The loop stops once you have this many Cosmocredits.")))
                {
                    Ui.Text(L("Stop at"));
                    ImGui.SameLine(0, 10 * s);
                    var target = S.CreditsTarget;
                    ImGui.SetNextItemWidth(150 * s);
                    if (ImGui.InputInt("##creditstarget", ref target, 500, 5000)) { S.CreditsTarget = Math.Clamp(target, 100, Planets.CosmocreditCap); Config.Save(); }
                    ImGui.SameLine(0, 10 * s);
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6 * s);
                    Ui.Muted(L($"Cosmocredits (you have {module.Planner.Currency(Planets.Cosmocredit):N0}; they cap at {Planets.CosmocreditCap:N0})"));
                }
            }
        }
        if (S.Goal == CosmicGoal.ShoppingList)
            Ui.Wrapped(L("Earns the currencies on your list, visits the planetary exchanges and stops after the last purchase."), Palette.TextMuted);
        using (var tools = Ui.Reveal(S.Goal == CosmicGoal.Tools, GoalRef))
            if (tools) DrawToolGoal();
        using (var score = Ui.Reveal(S.Goal == CosmicGoal.ClassScore, GoalRef))
        {
            if (score)
            {
                var title = L($"{CosmicTools.ScoreTitle:N0} earns a class its \"of the Stars\" title. Each class is raised in turn, by the weights below, on the missions that bring it the most score an hour.");
                using (Ui.Setting(L("Class score to stop at"), title))
                {
                    Ui.Text(L("Stop at"));
                    ImGui.SameLine(0, 10 * s);
                    var target = S.ScoreTarget;
                    ImGui.SetNextItemWidth(170 * s);
                    if (ImGui.InputInt("##scoretarget", ref target, 10000, 50000)) { S.ScoreTarget = Math.Clamp(target, 1000, 10_000_000); Config.Save(); }
                    ImGui.SameLine(0, 10 * s);
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6 * s);
                    Ui.Muted(L("class score for each ticked class"));
                    using (Ui.F.Small.Push()) Ui.Wrapped(title, Palette.TextMuted);
                }
            }
        }
        if (S.Goal == CosmicGoal.ClassLevel)
            using (Ui.Setting(L("Target level"), L("Earn experience on each selected class until it reaches this level."), label: true))
            {
                var target = S.LevelTarget;
                ImGui.SetNextItemWidth(150 * s);
                if (ImGui.InputInt("##leveltarget", ref target))
                { S.LevelTarget = Math.Clamp(target, CosmicGoals.FirstLevel, CosmicGoals.LastLevel); Config.Save(); }
            }
        if (S.Goal == CosmicGoal.UntilStopped)
            Ui.Wrapped(L("Keeps going until you stop it (or the time limit below)."), Palette.TextMuted);
        using (var selected = Ui.Reveal(S.Goal == CosmicGoal.SelectedMissions, GoalRef))
            if (selected) DrawSelection();
        ImGui.Dummy(new Vector2(0, 2 * s));
        var limited = S.TimeLimitMinutes > 0;
        if (Ui.Checkbox(L("Stop after a set time"), ref limited, L("Whatever the goal, the loop stops once this much time has gone by, after the mission under way.")))
        {
            S.TimeLimitMinutes = limited ? 60 : 0;
            Config.Save();
        }
        using (var timed = Ui.Reveal(limited, Ui.Last))
        {
            if (timed)
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
                using (Ui.Setting(L("Time limit in minutes"), L("How long the loop goes on before it stops.")))
                {
                    var minutes = S.TimeLimitMinutes;
                    ImGui.SetNextItemWidth(150 * s);
                    if (ImGui.InputInt("##timelimit", ref minutes, 15, 60)) { S.TimeLimitMinutes = Math.Clamp(minutes, 5, 24 * 60); Config.Save(); }
                    ImGui.SameLine(0, 10 * s);
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 6 * s);
                    Ui.Muted(L("minutes"));
                }
            }
        }
        ImGui.Dummy(new Vector2(0, 2 * s));
        DrawConsumables();
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ tools and classes

    private List<DropdownItem>? stageItems;

    /// <summary>Classes whose mission list is unfolded under "Selected missions".</summary>
    private readonly HashSet<uint> openSelection = new();

    /// <summary>
    /// The "Selected missions" goal: each ticked class's missions on the planet, ticked or not, with how far each has got
    /// (the game keeps whether a mission was done, and whether on gold). Folded per class: a planet has some thirty each.
    /// </summary>
    private void DrawSelection()
    {
        var s = Ui.S;
        var about = L("Takes the ticked missions and aims each at gold. While none of them is on the board, it takes the best other mission, so the board changes. Every mission not yet done on gold starts ticked, and one done on gold unticks itself. Master missions have no gold: they count as done once a run reaches both mastery score targets.");
        using (Ui.Setting(L("Missions to do on gold"), about))
            Ui.Wrapped(about, Palette.TextMuted);
        if (Ui.Collecting) return;
        var data = Plans.Catalog?.Cosmic();
        var planet = CosmicPlanner.TargetPlanet(S);
        if (data == null || planet is not { } where) return;
        var classes = S.Classes.Where(c => c is >= 8 and <= 18).Distinct().OrderBy(c => c).ToList();
        if (classes.Count == 0)
        {
            Ui.Wrapped(L("Tick a class above to see its missions."), Palette.TextMuted);
            return;
        }
        var known = Game.Cosmic.Loaded;
        if (!known)
            using (Ui.F.Small.Push()) Ui.Wrapped(L("Which missions are done on gold shows once you're on a planet; until then every mission counts as not done."), Palette.Warn);
        foreach (var job in classes)
        {
            var missions = data.For(where, job).Where(m => m.ClassJob == job && MissionSelection.Listable(m))
                .OrderByDescending(m => m.Rank).ThenBy(m => m.Id).ToList();
            if (missions.Count == 0) continue;
            var planner = module.Planner;
            var gold = missions.Count(m => !m.Mastery && planner.DoneInFull(m));
            var ticked = missions.Count(m => S.Selection.IsSelected(m.Id, planner.DoneInFull(m)));
            var masters = missions.Count(m => m.Mastery);
            var mastered = missions.Count(m => m.Mastery && planner.DoneInFull(m));
            ImGui.Dummy(new Vector2(0, 4 * s));
            Ui.Chip(CosmicPlanner.JobName(job), Palette.ClassJobColor(job), job: job);
            ImGui.SameLine(0, 10 * s);
            using (Ui.F.Small.Push())
                Ui.Muted(masters == 0 ? L($"{ticked} ticked, {gold} of {missions.Count} on gold on {where.Name()}")
                    : L($"{ticked} ticked, {gold} of {missions.Count - masters} on gold and {mastered} of {masters} master missions with both targets on {where.Name()}"));
            var open = openSelection.Contains(job);
            ImGui.SameLine(0, 10 * s);
            if (Ui.LinkButton(open ? L("Hide the missions") : L("Show the missions"), Palette.Accent,
                    open ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown, null, "##selopen" + job))
            {
                if (open) openSelection.Remove(job);
                else openSelection.Add(job);
            }
            if (!open) continue;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
            if (Ui.LinkButton(L("Tick all not on gold"), Palette.Accent, FontAwesomeIcon.Check, null, "##seltick" + job))
            {
                foreach (var m in missions) if (!planner.DoneInFull(m)) S.Selection.Set(m.Id, false, true);
                Config.Save();
            }
            ImGui.SameLine(0, 14 * s);
            if (Ui.LinkButton(L("Untick all"), Palette.TextMuted, null, null, "##selnone" + job))
            {
                foreach (var m in missions) S.Selection.Set(m.Id, KnownInFull(m), false);
                Config.Save();
            }
            // The widest badge sets the room the labels leave free, so the checkboxes line up.
            var chipSlot = missions.Select(m => planner.Standing(m) is var st && MissionSelection.Badge(m, st, BestStage(m), Unread(m)) is { } w
                ? Ui.ChipWidth(w, st == MissionStanding.DoneInFull ? FontAwesomeIcon.Star : FontAwesomeIcon.Check) : 0f).DefaultIfEmpty(0f).Max();
            foreach (var m in missions)
            {
                var standing = planner.Standing(m);
                var full = standing == MissionStanding.DoneInFull;
                var on = S.Selection.IsSelected(m.Id, full);
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
                var row = ImGui.GetCursorScreenPos();
                var room = Ui.RemainingWidth();
                // How far it has got, right-aligned on the label's line: gold or done without it; for a master mission the
                // mastery score targets a reported run reached (the game keeps nothing finer).
                if (MissionSelection.Badge(m, standing, BestStage(m), Unread(m)) is { } word)
                {
                    var icon = full ? FontAwesomeIcon.Star : FontAwesomeIcon.Check;
                    float labelH;
                    using (Ui.F.Body.Push()) labelH = ImGui.GetTextLineHeight();
                    ImGui.SetCursorScreenPos(new Vector2(row.X + room - Ui.ChipWidth(word, icon), row.Y + (labelH - 20 * s) / 2));
                    Ui.Chip(word, full ? Palette.Gold : Palette.TextMuted, icon);
                    ImGui.SetCursorScreenPos(row);
                }
                // A tick overrides the extras, not red alerts, "Leave out EX and EX+ missions", a missing second class or a
                // master mission's tool short of its final stage.
                var note = full ? m.Mastery && BestStage(m) < CosmicMission.TopMasteryStage ? L("Done, but its mastery score couldn't be read. Tick it to do it again.")
                        : m.Mastery ? L("Both mastery score targets reached already. Tick it to do it again; reaching both again unticks it.")
                        : L("Done on gold already. Tick it to do it again; the next gold unticks it.")
                    : Loop.TickProblem(m) is { } off ? L($"Not taken even when ticked: {off}.")
                    : m.Mastery && standing == MissionStanding.Done && BestStage(m) == 0 ? L("Done before, but Provenance didn't note which targets it reached, so it stays ticked.")
                    : null;
                ImGui.PushID("selm" + m.Id);
                if (Ui.Checkbox(m.Label, ref on, note, search: false, width: (room - chipSlot - 12 * s) / s))
                {
                    S.Selection.Set(m.Id, KnownInFull(m), on);
                    Config.Save();
                }
                ImGui.PopID();
            }
        }

        int BestStage(CosmicMission m) => module.Planner.Record(m.Id)?.BestMasteryStage ?? 0;
        bool Unread(CosmicMission m) => module.Planner.Record(m.Id)?.MasteryScoreUnread == true;

        // Whether it's done in full, as far as it's known: gold shows only once the game has the planet's missions loaded,
        // so a tick made before that holds whichever way it turns out.
        bool? KnownInFull(CosmicMission m) => m.Mastery || known ? module.Planner.DoneInFull(m) : null;
    }

    /// <summary>The tool goal's target stage and the two upgrade settings.</summary>
    private void DrawToolGoal()
    {
        var s = Ui.S;
        var text = L("Each class is raised in turn, by the weights below, on the missions that bring it the most research it still needs. Later stages need research only later planets pay, so the loop flies between the planets you've opened.");
        using (Ui.Setting(L("Raise the tools to"), text, label: true))
        {
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 4 * s);
            var target = Math.Clamp(S.ToolTarget, 0, CosmicTools.FinalStage);
            if (Ui.DropdownField("##tooltarget", Run.CosmicRun.ToolName(target), L("Pick a stage"), 220 * s, FontAwesomeIcon.Tools))
                stageItems = Enumerable.Range(0, CosmicTools.FinalStage + 1)
                    .Select(i => new DropdownItem(Run.CosmicRun.ToolName(i), i == CosmicTools.FinalStage ? L("the final tool") : null)).ToList();
            var pick = Ui.DropdownList("##tooltarget", stageItems, target, "");
            if (pick >= 0) { S.ToolTarget = pick; Config.Save(); }
            using (Ui.F.Small.Push()) Ui.Wrapped(text, Palette.TextMuted);
        }
        ImGui.Dummy(new Vector2(0, 2 * s));
        var upgrade = S.UpgradeTools;
        if (Ui.Checkbox(L("Upgrade tools at Researchingway"), ref upgrade,
                L("As soon as a ticked class's tool has the research for its next stage, the loop goes to Researchingway and upgrades it. Research comes in whether the tool is worn or not, so the new tool only goes on (and into the gearset) once it beats the main hand you use. Off: the loop stops and tells you.")))
        {
            S.UpgradeTools = upgrade;
            Config.Save();
        }
        var materia = S.UpgradeWithMateria;
        if (Ui.Checkbox(L("Upgrade tools that have materia in them"), ref materia,
                L("Some upgrades enhance the tool you have, and that loses its materia. Off: the loop stops first and asks.")))
        {
            S.UpgradeWithMateria = materia;
            Config.Save();
        }
    }

    /// <summary>
    /// The tool and score goals' classes: tick, the tool's stage with a bar per research type towards the next stage
    /// (or the class score towards the target), the weight, and where the class stands in the order.
    /// </summary>
    private void DrawClasses(float w)
    {
        var s = Ui.S;
        var tools = S.Goal == CosmicGoal.Tools;
        // Read unseen by the search: no plan worked out, nothing read of the tools.
        var collecting = Ui.Collecting;
        var table = collecting ? null : Plans.Catalog?.Cosmic().Tools;
        var liveTools = !collecting && tools && module.ToolJournal.Live;
        var plan = collecting || tools && !liveTools ? null : module.Planner.RequestClassPreview();
        var order = plan?.Order;
        var focus = plan?.Focus;
        Ui.BeginCard(width: w);
        using (Ui.Section(L("Classes"), L("Tick the classes to raise and give each a weight: the highest goes first, classes of the same weight take turns, the one furthest behind first. Miner, Botanist and Fisher take their own missions."), small: true)) { }
        if (!collecting && tools && !liveTools)
            using (Ui.F.Small.Push()) Ui.Wrapped(L("Visit a Cosmic Exploration planet to update your tool and research readings."), Palette.TextMuted);
        else if (!collecting && !tools && S.Goal != CosmicGoal.ClassLevel && !CosmicResearch.Loaded)
            using (Ui.F.Small.Push()) Ui.Wrapped(L("Each class's score shows once you're on a Cosmic Exploration planet."), Palette.TextFaint);
        ImGui.Dummy(new Vector2(0, 4 * s));

        var inner = Ui.CardInnerWidth;
        var progressX = 190 * s;
        var weightW = 110 * s;
        var progressW = Math.Max(1f, inner - progressX - weightW - 16 * s);
        var head = ImGui.GetCursorScreenPos();
        using (Ui.F.Small.Push())
        {
            var dl = ImGui.GetWindowDrawList();
            dl.AddText(head + new Vector2(progressX, 0), Palette.U32(Palette.TextFaint), tools ? L("Tool, and research towards the next stage") : S.Goal == CosmicGoal.ClassLevel ? L("Class level") : L("Class score"));
            dl.AddText(head + new Vector2(inner - weightW, 0), Palette.U32(Palette.TextFaint), L("Weight"));
            ImGui.Dummy(new Vector2(inner, ImGui.GetTextLineHeight() + 4 * s));
        }

        for (uint job = 8; job <= 18; job++)
        {
            var name = CosmicPlanner.JobName(job);
            // The class's whole row is the setting: its tick, where it stands and its weight.
            using var setting = Ui.Setting(name, L("Select this class and set its priority."));
            var row = ImGui.GetCursorScreenPos();
            var on = S.Classes.Contains(job);
            if (Ui.ToggleChip("##tc" + job, name, Palette.ClassJobColor(job), on, job))
            {
                if (on) S.Classes.Remove(job);
                else S.Classes.Add(job);
                Config.Save();
            }

            ImGui.SetCursorScreenPos(row + new Vector2(progressX, 0));
            var reading = tools && !collecting ? module.ToolJournal.Reading(job) : default;
            if (collecting) ImGui.Dummy(new Vector2(progressW, 30 * s));
            else if (tools) DrawToolProgress(job, reading.Record, table, progressW);
            else if (S.Goal == CosmicGoal.ClassLevel)
                Ui.Text(L($"Level {module.Planner.LevelOf(job)} of {S.LevelTarget}"), Palette.Text);
            else DrawScoreProgress(job, progressW);

            ImGui.SetCursorScreenPos(row + new Vector2(inner - weightW, 0));
            var weight = S.Weight(job);
            ImGui.SetNextItemWidth(weightW);
            if (ImGui.InputInt("##weight" + job, ref weight, 10, 50))
            {
                S.Weights[job] = Math.Clamp(weight, 1, 100);
                Config.Save();
            }
            Ui.Tooltip(L("Higher goes first (1 to 100). Classes of the same weight take turns."));

            var rowHeight = 34 * s;
            if (reading.Record is { } record)
            {
                ImGui.SetCursorScreenPos(row + new Vector2(progressX, rowHeight));
                using (Ui.F.Small.Push())
                {
                    Ui.Wrapped(reading.Live ? L($"Live · {record.ConfirmedUtc.ToLocalTime():g}") : L($"Saved · {record.ConfirmedUtc.ToLocalTime():g}"), Palette.TextMuted, Math.Max(1f, progressW));
                    rowHeight = ImGui.GetCursorScreenPos().Y - row.Y + 2 * s;
                }
            }
            ImGui.SetCursorScreenPos(row + new Vector2(0, rowHeight));
            if (on && (!tools || reading.Live) && order?.FirstOrDefault(c => c.ClassJob == job) is { } where)
            {
                var (note, color) = where.Done ? (L("At the goal."), Palette.Accent)
                    : job == focus ? (L("Next up."), Palette.Accent)
                    : where.Blocked != null ? (L($"{Capital(where.Blocked)}."), Palette.TextMuted)
                    : (L("Waits its turn."), Palette.TextFaint);
                ImGui.SetCursorScreenPos(row + new Vector2(progressX, rowHeight - 2 * s));
                using (Ui.F.Small.Push()) Ui.Wrapped(note, color, progressX + progressW);
            }
            ImGui.Dummy(new Vector2(inner, 6 * s));
        }
        Ui.EndCard();
    }

    /// <summary>The tool's stage and, per research type the next stage needs, a short bar of how much is there.</summary>
    private static void DrawToolProgress(uint job, ConfirmedTool? confirmed, ToolTable? table, float width)
    {
        var s = Ui.S;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var tool = confirmed?.Tool;
        if (tool == null)
        {
            using (Ui.F.Small.Push()) dl.AddText(start + new Vector2(0, 8 * s), Palette.U32(Palette.TextMuted), confirmed != null ? L("No tool yet") : L("Not read yet"));
            ImGui.Dummy(new Vector2(width, 30 * s));
            return;
        }
        var labelW = 92 * s;
        using (Ui.F.Strong.Push())
            dl.AddText(start + new Vector2(0, (30 * s - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.Text), Run.CosmicRun.ToolName(tool.Held));
        if (table == null || tool.Held >= CosmicTools.FinalStage)
        {
            if (tool.Held >= CosmicTools.FinalStage)
                using (Ui.F.Small.Push()) dl.AddText(start + new Vector2(labelW, 8 * s), Palette.U32(Palette.Accent), L("The final tool"));
            ImGui.Dummy(new Vector2(width, 30 * s));
            if (ImGui.IsItemHovered()) Ui.ShowTooltip(string.Join("\n", Enumerable.Range(0, CosmicTools.Types)
                .Select(i => L($"Type {CosmicTools.Numeral(i + 1)} · {tool.Have(i):N0}"))));
            return;
        }
        var next = tool.Held + 1;
        var types = Enumerable.Range(0, CosmicTools.Types).Where(i => table.Required(next, i) > 0).ToList();
        var x = labelW;
        var cell = types.Count == 0 ? 0 : MathF.Min(64 * s, (width - labelW) / types.Count);
        var tip = new List<string>();
        foreach (var i in types)
        {
            var need = table.Required(next, i);
            var have = tool.Have(i);
            var numeral = CosmicTools.Numeral(i + 1);
            using (Ui.F.Small.Push())
            {
                dl.AddText(start + new Vector2(x, 1 * s), Palette.U32(have >= need ? Palette.Accent : Palette.TextFaint), numeral);
            }
            // Too narrow for bars (a small window): the numerals alone, the numbers on hover.
            if (cell - 8 * s >= 10 * s)
            {
                ImGui.SetCursorScreenPos(start + new Vector2(x, 20 * s));
                Ui.Bar($"##research{job}_{i}", need == 0 ? 1f : (float)have / need, have >= need ? Palette.Accent : Palette.ClassJobColor(job), cell - 8 * s, 5);
            }
            tip.Add(L($"Type {numeral}: {have:N0} of {need:N0} (holds up to {table.Max(tool.Held, i):N0})"));
            x += cell;
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, 30 * s));
        if (ImGui.IsItemHovered())
        {
            foreach (var i in Enumerable.Range(0, CosmicTools.Types).Except(types))
                tip.Add(L($"Type {CosmicTools.Numeral(i + 1)} · {tool.Have(i):N0}"));
            Ui.ShowTooltip(L($"Towards {Run.CosmicRun.ToolName(next)}") + "\n" + string.Join("\n", tip));
        }
    }

    /// <summary>The class score and a bar towards the target.</summary>
    private void DrawScoreProgress(uint job, float width)
    {
        var s = Ui.S;
        var start = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        var score = CosmicResearch.Score(job);
        if (score < 0)
        {
            using (Ui.F.Small.Push()) dl.AddText(start + new Vector2(0, 8 * s), Palette.U32(Palette.TextFaint), L("Not read yet"));
            ImGui.Dummy(new Vector2(width, 30 * s));
            return;
        }
        using (Ui.F.Strong.Push())
            dl.AddText(start + new Vector2(0, 2 * s), Palette.U32(score >= S.ScoreTarget ? Palette.Accent : Palette.Text), $"{score:N0}");
        ImGui.SetCursorScreenPos(start + new Vector2(0, 22 * s));
        Ui.Bar("##score" + job, (float)score / Math.Max(1, S.ScoreTarget), score >= S.ScoreTarget ? Palette.Accent : Palette.ClassJobColor(job), MathF.Min(width, 260 * s), 5);
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, 30 * s));
        Ui.Tooltip(L($"{score:N0} of {S.ScoreTarget:N0} class score."));
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    // ------------------------------------------------------------------ extras

    private sealed record Extra(CosmicExtra Flag, string Label, string Tooltip);

    private static Extra[] Extras => new Extra[]
    {
        new(CosmicExtra.ChainedMissions, L("Chained missions"),
            L("Missions that open once the one before them in their chain is done with gold. Taken when they're on the board and pay best.")),
        new(CosmicExtra.WeatherTimeMissions, L("Weather and time missions"),
            L("Missions that are only on the board in certain weather or at certain Eorzea times. Taken while they're there, never waited for.")),
        new(CosmicExtra.MasterMissions, L("Master missions (Auxesia)"),
            L("Work on Tool Mastery on Auxesia with a completed cosmic tool. These missions pay Exploration Tokens.")),
        new(CosmicExtra.MateriaAtCap, L("Buy materia at the Cosmocredit cap"),
            L("When Cosmocredits reach the 30,000 cap (within a mission's worth) and the shopping list is empty, buys the top crafter and gatherer materia, one of each in turn, until 5,000 are left. Off, the loop keeps going and what's beyond the cap is lost.")),
        new(CosmicExtra.CriticalMissions | CosmicExtra.RedAlerts, L("Red alerts and critical missions"),
            L("Finish the current mission, then join the active alert on a selected class and deliver its supplies.")),
        new(CosmicExtra.TwoClassMissions, L("Two-class missions"),
            L("Sinus Ardorum missions where a miner, botanist or fisher gathers the material and a crafter makes the item, in rounds until gold. Tick both: the gatherer and the crafter it pairs with.")),
        new(CosmicExtra.CosmicFortunes, L("Cosmic Fortunes"),
            L("Draws cosmic fortunes with the planet's credits (1,000 a spin; they buy nothing else): when they near the 10,000 cap, and before the loop ends. Big Bang tickets are drawn too. It picks the wheel with the better prizes (unlockables, then rarer items).")),
        new(CosmicExtra.MechOps, L("Mech ops"),
            L("Join an available mech operation as ground support, or enable pilot applications below.")),
        new(CosmicExtra.ArtifactSearch, L("Artifact Search"),
            L("Use drone modules on Oizys and Auxesia to find artifacts and take them to Kaede.")),
    };

    private List<DropdownItem>? extraItems;

    private void DrawExtras(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        var extras = Extras;
        using (Ui.Section(L("Extras"), L("What the loop may take on besides basic missions. Hover one for what it does."), small: true))
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            var on = extras.Count(e => S.Has(e.Flag));
            if (Ui.DropdownField("##extras", L($"{on} of {extras.Length} on"), L("Pick extras"), 320 * s, FontAwesomeIcon.Star))
                extraItems = extras.Select(e => new DropdownItem(e.Label, Tooltip: e.Tooltip)).ToList();
            var pick = Ui.DropdownList("##extras", extraItems, -1, "", 380 * s, i => S.Has(extras[i].Flag));
            if (pick >= 0)
            {
                var flag = extras[pick].Flag;
                S.Extras = S.Has(flag) ? S.Extras & ~flag : S.Extras | flag;
                Config.Save();
            }
            var names = extras.Where(e => S.Has(e.Flag)).Select(e => e.Label).ToList();
            if (names.Count > 0)
                using (Ui.F.Small.Push()) Ui.Wrapped(L($"On: {string.Join(", ", names)}."), Palette.TextMuted);
        }
        if (S.Has(CosmicExtra.MechOps))
        {
            var pilot = S.ApplyAsPilot;
            if (Ui.Checkbox(L("Apply as a pilot"), ref pilot,
                    L("Spend a pilot's licence to enter the lottery. Leave this off to join as ground support.")))
            { S.ApplyAsPilot = pilot; Config.Save(); }
            if (pilot)
            {
                var buy = S.BuyPilotLicence;
                if (Ui.Checkbox(L("Buy a missing pilot's licence"), ref buy,
                        L("Allow up to 1,000 planetary credits per mech operation. Otherwise, join ground support when you have no licence.")))
                { S.BuyPilotLicence = buy; Config.Save(); }
            }
        }
        if (!Ui.Collecting && module.Planner.LaunchToCheck is { } launch)
        {
            Ui.Wrapped(L("Check your map for a drone marker and your bags for the module or an ancient record. Artifact Search is waiting for this check."), Palette.Warn);
            if (module.Loop.Active) Ui.Muted(L("Stop the expedition to confirm the launch."));
            else if (S.PendingPurchase != null) Ui.Muted(L("Check the outstanding exchange under Shopping list first."));
            else if (Ui.LinkButton(L("I have checked the drone launch"), Palette.Accent))
                Services.Framework.RunOnFrameworkThread(() => module.Loop.ReviewDrone(launch));
        }
        // Each extra is ticked in that list: the search finds it by its name and what it does, and lights up the part.
        foreach (var e in extras) Ui.Found(e.Label, e.Tooltip);
        Ui.Found(L("Apply as a pilot"), L("Pilot lottery, licences and ground support"));
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ shopping list

    private List<DropdownItem>? shopItems;
    private List<CosmicShopItem> shopList = new();

    private void DrawShopping(float w)
    {
        var s = Ui.S;
        // Read unseen by the search: the part's name and explanation alone.
        var data = Ui.Collecting ? null : Plans.Catalog?.Cosmic();
        if (data == null && !Ui.Collecting) return;
        Ui.BeginCard(width: w);
        using (Ui.Section(L("Shopping list"), L("Choose items from the planetary exchanges. The shopping goal earns their currencies and visits the trader who sells them."), small: true)) { }
        if (data == null)
        {
            Ui.EndCard();
            return;
        }
        ImGui.Dummy(new Vector2(0, 2 * s));
        CosmicWish? remove = null;
        if (S.PendingPurchase is { } pending)
        {
            Ui.Wrapped(L($"Check your bags and currency for the last exchange of {Plans.Catalog?.ItemName(pending.Item)}. Adjust the list if needed after checking."), Palette.Warn);
            if (module.Planner.CurrentCharacter != S.PurchaseOwner)
                Ui.Muted(L("Sign in with the character who bought this item to check the receipt."));
            else if (!module.Loop.Active && Ui.LinkButton(L("I have checked the exchange"), Palette.Accent))
                Services.Framework.RunOnFrameworkThread(() => { if (S.PendingPurchase == pending) module.Loop.ReviewPurchase(); });
        }
        ImGui.BeginDisabled(module.Loop.Active || S.PendingPurchase != null);
        foreach (var wish in S.Shopping)
        {
            var item = data.Shop.FirstOrDefault(x => x.ItemId == wish.ItemId);
            if (item == null) continue;
            Ui.ItemIcon(item.Icon, 28);
            ImGui.SameLine(0, 10 * s);
            var rowY = ImGui.GetCursorPosY();
            ImGui.SetCursorPosY(rowY + 5 * s);
            Ui.Text(item.Name);
            ImGui.SameLine(0, 12 * s);
            ImGui.SetCursorPosY(rowY + 1 * s);
            var count = wish.Count;
            ImGui.SetNextItemWidth(110 * s);
            if (ImGui.InputInt("##wish" + wish.ItemId, ref count, 1, 10)) { wish.Count = Math.Clamp(count, 1, 999); Config.Save(); }
            ImGui.SameLine(0, 10 * s);
            ImGui.SetCursorPosY(rowY + 5 * s);
            Ui.Muted($"{Core.Logic.Run.ExchangeBalance.CostFor(wish.Count, item.Count, item.Cost):N0} {CurrencyName(item)}");
            ImGui.SameLine(0, 6 * s);
            ImGui.SetCursorPosY(rowY);
            if (Ui.IconButton("##unwish" + wish.ItemId, FontAwesomeIcon.Times, L("Take it off the list"), Ui.Kind.Danger)) remove = wish;
        }
        if (remove != null) { S.Shopping.Remove(remove); Config.Save(); }
        // Saved items the trader no longer sells: say so, so they can go.
        foreach (var gone in S.Shopping.Where(w => data.Shop.All(x => x.ItemId != w.ItemId)).ToList())
        {
            using (Ui.F.Small.Push()) Ui.Wrapped(L($"{Plans.Catalog?.ItemName(gone.ItemId) ?? L("An item")} isn't sold by the trader any more; the loop takes it off the list."), Palette.Warn);
        }

        if (Ui.DropdownField("##addshop", null, L("Add an item from a planetary exchange"), 400 * s, FontAwesomeIcon.Plus))
        {
            shopList = data.Shop.OrderBy(x => x.ShopId == 1770977 ? 0 : 1).ThenBy(x => x.Index).ToList();
            shopItems = shopList.Select(x => new DropdownItem(x.Name, $"{x.Cost:N0} {CurrencyName(x)}", GameIcon: x.Icon,
                Tooltip: x.Planet is { } p ? L($"Sold on {p.Name()}.") : null)).ToList();
        }
        var pick = Ui.DropdownList("##addshop", shopItems, -1, L("The trader's stock couldn't be read."), 420 * s);
        if (pick >= 0)
        {
            var item = shopList[pick];
            var existing = S.Shopping.FirstOrDefault(x => x.ItemId == item.ItemId);
            if (existing != null) existing.Count = Math.Min(999, existing.Count + 1);
            else S.Shopping.Add(new CosmicWish { ItemId = item.ItemId, Count = 1 });
            Config.Save();
        }
        ImGui.EndDisabled();
        if (S.Shopping.Count > 0)
        {
            var cost = CosmicPlanner.ShoppingCost(S, data);
            var have = module.Planner.Currency(Planets.Cosmocredit);
            if (cost > 0)
                using (Ui.F.Small.Push())
                    Ui.Wrapped(cost <= have ? L($"Costs {cost:N0} Cosmocredits; you have {have:N0}, enough for all of it.")
                        : L($"Costs {cost:N0} Cosmocredits; you have {have:N0}, so {cost - have:N0} to earn."), Palette.TextMuted);
            foreach (var p in Planets.All)
            {
                var tokens = CosmicPlanner.CostIn(S, data, p.ExplorationToken());
                if (tokens > 0) using (Ui.F.Small.Push())
                    Ui.Wrapped(L($"{p.Name()} exploration tokens · {module.Planner.Currency(p.ExplorationToken()):N0} held of {tokens:N0} needed"), Palette.TextMuted);
                var bits = CosmicPlanner.DronebitCost(S, data, p);
                if (bits <= 0) continue;
                var got = module.Planner.Currency(p.Dronebit());
                using (Ui.F.Small.Push())
                    Ui.Wrapped(L($"{p.Name()} Drone Modules cost {bits:N0} dronebits; you have {got:N0}.")
                               + (bits > Planets.DronebitCap ? L($" That's more than the {Planets.DronebitCap:N0} dronebits can hold at once, so they're bought in parts.") : ""),
                        Palette.TextMuted);
            }
        }
        Ui.EndCard();
    }

    private string CurrencyName(CosmicShopItem item)
        => Plans.Catalog?.ItemNamePlural(item.Currency) ?? L("currency");

    /// <summary>"1 h 20 min", "45 min".</summary>
    public static string Duration(TimeSpan t)
        => t.TotalHours >= 1 ? L($"{(int)t.TotalHours} h {t.Minutes} min") : L($"{Math.Max(1, (int)Math.Round(t.TotalMinutes))} min");
}
