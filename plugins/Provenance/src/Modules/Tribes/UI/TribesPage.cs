using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Tribes.Data;
using Provenance.Modules.Tribes.Logic;
using Tribe = Provenance.Modules.Tribes.Logic.Tribe;
using TribeRun = Provenance.Modules.Tribes.Run.TribeRun;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.UI;

/// <summary>
/// Tribes (Expeditions): the allied societies. The day (allowances left, the reset, quests left over from before it),
/// the run's goal, the combat job its fights are done on and its options, and every society with its rank and today's
/// status; a society opens to what unlocks it, how far its next rank and its top rank are, today's quests (what each
/// asks and as which class, what the run does, what's yours to do and why, what's missing), whether they match the
/// giver's list, what each rank opens in its shop (and what you own), and its achievements.
/// </summary>
internal sealed class TribesPage : Page
{
    private readonly HashSet<uint> open = new();
    private List<DropdownItem>? goalItems;
    private (uint Stat, string Name, string StatName, uint Icon)[]? materiaTypes;
    private List<DropdownItem>? materiaItems;
    private Snapshot? snapshot;
    private DateTime snapshotAt;
    private string? startProblem;

    private readonly TribesModule module;

    public TribesPage(CoreContext core, TribesModule module) : base(core) => this.module = module;

    private TribeSettings S => Config.Tribes;
    private TribeRun Loop => module.Loop;
    private TribeData? Data => Plans.Catalog?.Tribes();

    public override string Title => L("Tribes");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Handshake;

    public override (string Text, Vector4 Color)? Status
        => Loop.Active
            ? Loop.Waiting != null
                ? (Loop.WaitingForCutscene ? L("Paused for a quest cutscene") : L("Waiting for you: see the top of the page"), Palette.Warn)
                : (Loop.Status, Loop.Paused || Loop.Pausing || Loop.Stopping ? Palette.Warn : Palette.Accent)
            : Loop.Problem != null ? (L("The run stopped with a problem; see below"), Palette.Warn)
            : Data is { Tribes.Count: > 0 } && Game.Tribes.Ready ? (L($"{Game.Tribes.AllowancesLeft} of {Game.Tribes.DailyAllowance} allowances left today"), Palette.TextMuted) : null;

    public override (Vector4 Color, bool Pulse)? Live
        => Loop.Active ? (Loop.Paused || Loop.Pausing || Loop.Stopping ? Palette.Warn : Palette.Accent, Loop.Working) : null;

    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            if (Loop.Active)
            {
                foreach (var a in TribeRunActions(Loop)) yield return a;
                yield break;
            }
            yield return new FooterAction(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => startProblem = Loop.Start(),
                Tooltip: L("Accepts today's planned dailies at each society and does them: the crafting, the gathering, the fights and the errands."));
        }
    }

    /// <summary>The run's buttons while it goes: Stop, and Pause / Resume, or Stop alone while a stop is on its way (also on the compact strip).</summary>
    public static IEnumerable<FooterAction> TribeRunActions(TribeRun loop)
    {
        yield return new FooterAction(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop, () => loop.Stop(),
            Tooltip: loop.Paused ? L("Ends the run. Dailies already accepted stay in your journal.")
                : L("Stops once the item being crafted is finished; anything else stops right away. Dailies already accepted stay in your journal."));
        if (loop.Stopping) yield break;
        if (loop.Paused)
            yield return new FooterAction(L("Resume"), Ui.Kind.Primary, FontAwesomeIcon.Play, loop.Resume,
                Tooltip: loop.Waiting != null && !loop.WaitingForCutscene ? L("Carries on once you've done what it asked.") : L("Carries on where it paused."));
        else if (loop.Pausing)
            yield return new FooterAction(L("Keep going"), Ui.Kind.Secondary, FontAwesomeIcon.Play, loop.Resume, Tooltip: L("Never mind the pause."));
        else
            yield return new FooterAction(L("Pause"), Ui.Kind.Secondary, FontAwesomeIcon.Pause, loop.Pause,
                Tooltip: L("Pauses after the item being crafted, the node being gathered or the enemy being fought, otherwise right away."));
    }

    /// <summary>What the page shows, read from the game at most twice a second.</summary>
    /// <param name="Who">The player's classes, the class that's on and the combat job picked under Settings, Monster drops.</param>
    private sealed record Snapshot(List<TribeToday> Days, List<AcceptedTribeQuest> Accepted, int Allowances, PlayerClasses Who);

    private Snapshot Read(TribeData data)
    {
        if (snapshot != null && DateTime.UtcNow - snapshotAt < TimeSpan.FromMilliseconds(500)) return snapshot;
        var accepted = Game.Tribes.Accepted(data);
        var slots = Game.Tribes.DailySlots();
        var days = data.Tribes.Select(t => Game.Tribes.Today(data, t, accepted, slots)).ToList();
        snapshot = new Snapshot(days, accepted, Game.Tribes.AllowancesLeft, module.Planning.Who());
        snapshotAt = DateTime.UtcNow;
        return snapshot;
    }

    public override void Draw()
    {
        var s = Ui.S;
        var w = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * s);
        if (Ui.Collecting)
        {
            // Read unseen by the search: the settings alone, nothing read or planned and nothing changed (the page
            // doesn't count as opened). Until the societies are read they don't show; picking one then points at
            // the part that says so.
            using (Ui.Reveal(Data is { Tribes.Count: > 0 } && Game.Tribes.Ready, NotRead, L("Shows once your societies have been read.")))
                DrawSettings(null, w);
            return;
        }
        // Until the page has been opened once, nothing of Tribes runs in the background (the watch).
        if (!S.Seen)
        {
            S.Seen = true;
            Config.Save();
        }
        Ui.Heading(L("Tribes"), L("The allied societies' daily quests: twelve a day between them, three from each giver. Open a society for today's quests, how far its next rank is, and what its ranks open."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        OtherPluginsNotice.Draw(Context, w);
        if (startProblem != null && !Loop.Active)
        {
            Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
            ImGui.SameLine(0, 8 * s);
            Ui.Wrapped(L($"Can't start: {startProblem}"), Palette.Warn, w);
            ImGui.Dummy(new Vector2(0, 2 * s));
        }
        if (Data is not { Tribes.Count: > 0 } data)
        {
            // The societies are read after the rest of the catalog.
            using (Ui.Anchor(NotRead))
                Ui.Wrapped(Plans.Catalog?.TribesRead() != true ? L("Reading the game data…") : L("The game data has no allied societies."), Palette.TextMuted);
            return;
        }
        if (!Game.Tribes.Ready)
        {
            using (Ui.Anchor(NotRead))
                DrawNotLoggedIn(w);
            return;
        }

        var snap = Read(data);
        DrawRun(snap, w);
        DrawDay(snap, w);
        DrawSocieties(data, snap, w, true);
        DrawSocieties(data, snap, w, false);
    }

    /// <summary>The part the page shows while the societies can't be read yet; the settings point the search there meanwhile.</summary>
    private static Ui.SettingRef NotRead => new(L("The societies aren't read yet"));

    private static void DrawNotLoggedIn(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(Palette.WithAlpha(Palette.Warn, 0.07f), width: w);
        Ui.Icon(FontAwesomeIcon.InfoCircle, Palette.Warn);
        ImGui.SameLine(0, 10 * s);
        ImGui.BeginGroup();
        using (Ui.F.Strong.Push()) Ui.Text(L("Log in to see your societies"));
        Ui.Wrapped(L("Ranks, today's quests and allowances come from your character."), Palette.TextMuted);
        ImGui.EndGroup();
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ the run (goal and options)

    private static (TribeGoal Goal, string Label, string Text)[] Goals =>
    [
        (TribeGoal.RankUp, L("Rank up"), L("Societies below their top rank first, the lowest rank first. A society whose bar is full waits for its rank quest, and its quests go to the others.")),
        (TribeGoal.Currency, L("Currency"), L("As many dailies as the day allows, for each society's currency (and gil and crystals).")),
        (TribeGoal.Levelling, L("Levelling"), L("As many dailies as the day allows, each on the lowest class that can take it; a battle quest on the lowest combat job at least 5 levels above it.")),
    ];

    /// <summary>
    /// The run's place on the page, laid out like the Custom Deliveries page: what it waits for you to do (when it does),
    /// its progress and live log (while it runs, or after it ran), then the goal and options, then the day's plan (shared
    /// with the Plan page). Start, Pause and Stop are on the action bar (<see cref="Actions"/>).
    /// </summary>
    private void DrawRun(Snapshot snap, float w)
    {
        if (Loop.Active && Loop.Waiting != null) DrawWaiting(w);
        if (Loop.Active || Loop.Lines.Count > 0) DrawProgress(w);
        DrawSettings(snap, w);
        DrawPlan(Context, module, w, false);
    }

    /// <summary>
    /// The run waits for the player: what to do, in the run's words, and Resume right under it. A cutscene the options
    /// pause for reads the same, quieter.
    /// </summary>
    private void DrawWaiting(float w)
    {
        var s = Ui.S;
        var cutscene = Loop.WaitingForCutscene;
        var tint = cutscene ? Palette.Accent : Palette.Warn;
        Ui.BeginCard(Palette.WithAlpha(tint, 0.08f), width: w);
        Ui.Icon(cutscene ? FontAwesomeIcon.Film : FontAwesomeIcon.UserCheck, tint);
        ImGui.SameLine(0, 10 * s);
        ImGui.BeginGroup();
        using (Ui.F.Strong.Push()) Ui.Text(cutscene ? L("Paused for the cutscene") : L("Waiting for you"));
        Ui.Wrapped(cutscene ? L("Watch it, then Resume carries on with the quest.") : Loop.Waiting ?? "", Palette.Text);
        if (Loop.Doing is { } quest)
            using (Ui.F.Small.Push())
                Ui.Wrapped(Loop.Visiting is { } tribe ? $"\"{quest.Name}\", {tribe.Name}" : $"\"{quest.Name}\"", Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 4 * s));
        if (Loop.CanTravelForRank && Ui.Button(L("Travel to the rank quest"), Ui.Kind.Secondary, FontAwesomeIcon.MapMarkerAlt,
                id: "##ranktrip")) Loop.TravelForRank();
        // Play: only quests Provenance has been checked on; the others keep their button greyed with the reason.
        foreach (var offer in Loop.RankOffers)
            if (Ui.Button(offer.Label, Ui.Kind.Secondary, FontAwesomeIcon.Book, enabled: offer.Problem == null,
                    tooltip: offer.Problem ?? L($"Travels to the giver, accepts \"{offer.Name}\" and plays it to the hand-in, then plans the day again. It stops and asks at anything it doesn't know."),
                    id: $"##rankplay{offer.QuestId}")) Loop.PlayRank(offer.QuestId);
        if (Ui.Button(L("Resume"), Ui.Kind.Primary, FontAwesomeIcon.Play, id: "##tribesresume",
                tooltip: cutscene ? L("Carries on with the quest.") : L("Carries on from the step you did."))) Loop.Resume();
        ImGui.EndGroup();
        Ui.EndCard();
    }

    /// <summary>The run going (or the last one): what it does now, how far it got, and its log.</summary>
    private void DrawProgress(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(Loop.Active ? L("Under way") : L("Last run"));
        if (Loop.Active && Loop.Waiting == null) Ui.Wrapped(Loop.Status, Palette.Text);
        if (Loop.Active && Loop.Visiting is { } tribe) Ui.Chip(tribe.Name, Palette.Accent, FontAwesomeIcon.Handshake);
        if (Loop.Unlocking is { } unlocking) Ui.Chip(L($"Unlocking {unlocking.Name}"), Palette.Accent, FontAwesomeIcon.Unlock);
        // An unlock (under way or the last run) does no dailies: its log says how it goes.
        if (Loop.LastUnlock == null)
        {
            using (Ui.F.Small.Push())
            {
                var done = Loop.Completed == 1 ? L($"{Loop.Completed} daily done, {Loop.AcceptedCount} accepted") : L($"{Loop.Completed} dailies done, {Loop.AcceptedCount} accepted");
                Ui.Muted(Loop.Active ? L($"{done}, {Loop.Plan.Count} still planned") : done);
            }
        }
        ImGui.Dummy(new Vector2(0, 2 * s));
        foreach (var (at, text, problem) in Loop.Lines.Reverse().Take(8))
        {
            using (Ui.F.Small.Push())
            {
                Ui.Text(at.ToLocalTime().ToString("HH:mm"), Palette.TextFaint);
                ImGui.SameLine(0, 10 * s);
                Ui.Wrapped(text, problem ? Palette.Warn : Palette.TextMuted);
            }
        }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ the day's plan

    /// <summary>
    /// The day's plan: the dailies in tour order with the class each is taken on, the crystals they may use, notices
    /// (a rank quest ready) and what's left out and why. Also on the Plan page when there's no order.
    /// </summary>
    public static void DrawPlan(CoreContext core, TribesModule module, float w, bool fromPlanPage)
    {
        var s = Ui.S;
        if (core.Plans.Catalog is not { } catalog || catalog.Tribes() is not { Tribes.Count: > 0 } || !Game.Tribes.Ready) return;
        var loop = module.Loop;
        // An unlock plans no dailies: the day's plan stays the one the run would go by.
        var plan = loop.Active && loop.Unlocking == null ? loop.Plan : module.Planning.Current;
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Today's plan"));
        if (plan.Count == 0)
        {
            Ui.Wrapped(plan.Blocked ?? (Game.Tribes.AllowancesLeft == 0 ? L("No allowances left today.") : L("Nothing for the run today with the current options.")), Palette.TextMuted);
        }
        else
        {
            var societies = plan.Visits.Select(v => v.Tribe.Id).Distinct().Count();
            var inJournal = plan.Count - plan.ToAccept;
            var parts = new List<string>();
            if (plan.ToAccept > 0) parts.Add(plan.ToAccept == 1 ? L($"{plan.ToAccept} daily to accept") : L($"{plan.ToAccept} dailies to accept"));
            if (inJournal > 0) parts.Add(L($"{inJournal} in your journal"));
            var goalName = GoalName(plan.Goal);
            var partList = Join(parts);
            Ui.Wrapped(societies == 1
                ? L($"{goalName}: {partList} at {societies} society, with {plan.Allowances} of {Game.Tribes.DailyAllowance} allowances left.")
                : L($"{goalName}: {partList} at {societies} societies, with {plan.Allowances} of {Game.Tribes.DailyAllowance} allowances left."), Palette.TextMuted);
            if (plan.Blocked != null) Ui.Wrapped(plan.Blocked, Palette.Warn);
            ImGui.Dummy(new Vector2(0, 2 * s));
            foreach (var v in plan.Visits)
            foreach (var q in v.Quests)
                DrawPlanned(catalog, v, q, TribeClasses.FightsOnAnotherJob(q.Quest) ? core.Config.Combat.ClassJob : 0);
            DrawCrystals(core, module, catalog, plan);
        }
        if (plan.Notices.Count > 0)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            foreach (var n in plan.Notices) Ui.Wrapped($"{n.Tribe.Name}: {n.Text}", Palette.Text);
        }
        if (plan.LeftOut.Count > 0)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            Ui.Muted(L("Not this time:"));
            const int shown = 6;
            var reasons = LeftOutLines(plan);
            foreach (var line in reasons.Take(shown))
                using (Ui.F.Small.Push()) Ui.Wrapped(line, Palette.TextMuted);
            if (reasons.Count > shown)
                using (Ui.F.Small.Push())
                    Ui.Wrapped(L($"And {reasons.Count - shown} more reasons. Open a society on the Tribes page for each quest's reason."), Palette.TextFaint);
        }
        if (fromPlanPage)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            if (Ui.LinkButton(L("Open Tribes"), Palette.Accent, FontAwesomeIcon.Handshake)) core.Main.Select<TribesPage>();
        }
        Ui.EndCard();
    }

    private static string GoalName(TribeGoal goal) => Goals.First(g => g.Goal == goal).Label;

    /// <summary>
    /// What the plan leaves out, a line per reason in the plan's order: one or two dailies by name, more as a count
    /// with their societies. With twenty societies and twelve allowances a day, most of a day's offers share a reason
    /// ("No allowances left for it today"), which would bury the others.
    /// </summary>
    private static List<string> LeftOutLines(TribePlan plan)
    {
        var lines = new List<string>();
        foreach (var group in plan.LeftOut.GroupBy(l => l.Reason))
        {
            var all = group.ToList();
            var societies = all.Select(l => l.Tribe.Name).Distinct().ToList();
            var firstTwo = string.Join(", ", societies.Take(2));
            var where = societies.Count <= 3 ? Join(societies) : L($"{firstTwo} and {societies.Count - 2} more societies");
            var what = all.Count <= 2 ? Join(all.Select(l => $"\"{l.Quest.Name}\"")) : L($"{all.Count} dailies");
            lines.Add(L($"{what} ({where}): {group.Key}."));
        }
        return lines;
    }

    /// <summary>One planned daily: its item or errand glyph, its name over its society and what it asks, and the class chip.</summary>
    /// <param name="fighter">The combat job a crafter's daily fights on (the Ixal's); 0 for the others.</param>
    private static void DrawPlanned(GameCatalog catalog, TribeVisit v, PlannedQuest q, uint fighter)
    {
        var s = Ui.S;
        var start = ImGui.GetCursorScreenPos();
        var width = Ui.CardInnerWidth;
        var h = 40 * s;
        var dl = ImGui.GetWindowDrawList();
        DrawQuestIcon(dl, catalog, q.Quest, q.ClassJob, start + new Vector2(0, (h - 28 * s) / 2));

        var (chip, color, icon, job) = q.Leftover
            ? (L("Left over from yesterday"), Palette.Warn, FontAwesomeIcon.ExclamationTriangle, 0u)
            : q.Accepted
                ? (L($"Accepted as {ClassJobs.Abbreviation(q.ClassJob)}"), Palette.ClassJobColor(q.ClassJob), (FontAwesomeIcon?)null, q.ClassJob)
                : (ClassJobs.Abbreviation(q.ClassJob), Palette.ClassJobColor(q.ClassJob), null, q.ClassJob);
        var chipW = Ui.ChipWidth(chip, icon, job);
        var x = start.X + 38 * s;
        var textRight = start.X + width - chipW - 12 * s;
        dl.PushClipRect(start, new Vector2(textRight, start.Y + h), true);
        dl.AddText(new Vector2(x, start.Y + 3 * s), Palette.U32(Palette.Text), q.Quest.Name);
        using (Ui.F.Small.Push())
            dl.AddText(new Vector2(x, start.Y + 22 * s), Palette.U32(Palette.TextMuted), $"{v.Tribe.Name}. {What(catalog, q.Quest, q.ClassJob, fighter)}");
        dl.PopClipRect();
        ImGui.SetCursorScreenPos(new Vector2(start.X + width - chipW, start.Y + (h - 20 * s) / 2));
        Ui.Chip(chip, color, icon, job);
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h));
        ImGui.Dummy(new Vector2(width, 0));
    }

    /// <summary>
    /// The crystals the plan's crafting dailies may use (counted for the most crafts a daily asks), with what's in the
    /// bags; when some are short, where the rest comes from.
    /// </summary>
    private static void DrawCrystals(CoreContext core, TribesModule module, GameCatalog catalog, TribePlan plan)
    {
        var s = Ui.S;
        var crystals = module.Planning.CrystalsShown(plan);
        if (crystals.Count == 0) return;
        ImGui.Dummy(new Vector2(0, 4 * s));
        var crystalList = Join(crystals.Select(c => L($"{c.Needed:N0} {catalog.ItemNamePlural(c.ItemId)} (you have {c.OnHand:N0})")));
        Ui.Wrapped(L($"Crystals, for up to {QuestCraft.MostCrafts} crafts a daily: {crystalList}."), Palette.TextMuted);
        var shortOnes = crystals.Where(c => c.Short > 0).ToList();
        if (shortOnes.Count == 0) return;
        var fromRetainers = shortOnes.Where(c => c.Retainers > 0).ToList();
        var retainerList = Join(fromRetainers.Select(c => $"{c.Retainers:N0} {catalog.ItemNamePlural(c.ItemId)}"));
        var text = fromRetainers.Count > 0
            ? L($"Before the tour the run takes what's short from your retainers ({retainerList}) and gathers the rest. A daily the crystals still don't cover is left out.")
            : L("Before the tour the run gathers what's short. A daily the crystals still don't cover is left out.");
        using (Ui.F.Small.Push()) Ui.Wrapped(text, Palette.TextFaint);
    }


    /// <param name="snap">Today's societies; null while the search reads the page (the goal shows as picked).</param>
    private void DrawSettings(Snapshot? snap, float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        var title = L("Goal");
        var effective = snap == null ? S.Goal ?? Goals[0].Goal : TribeGoals.Effective(S.Goal, snap.Days, S.LeftOut, snap.Who, S.LeaveOutSay);
        using (Ui.Setting(title, string.Join(", ", Goals.Select(g => g.Label))))
        {
            using (Ui.F.Strong.Push()) Ui.Text(title);
            var shown = Goals.First(g => g.Goal == effective).Label;
            if (Ui.DropdownField("##tribegoal", shown, L("Pick a goal"), 320 * s, FontAwesomeIcon.Flag, detail: S.Goal == null ? L("picked for you") : null))
            {
                goalItems = new List<DropdownItem>
                {
                    new(L("Pick for me"), Sub: L("Rank up while a society whose dailies the run can do is below its top rank, then Currency")),
                };
                goalItems.AddRange(Goals.Select(g => new DropdownItem(g.Label, Sub: g.Text)));
            }
            var pick = Ui.DropdownList("##tribegoal", goalItems, S.Goal is { } chosen ? 1 + Array.FindIndex(Goals, g => g.Goal == chosen) : 0, "");
            if (pick >= 0)
            {
                S.Goal = pick == 0 ? null : Goals[pick - 1].Goal;
                Config.Save();
            }
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Wrapped(Goals.First(g => g.Goal == effective).Text, Palette.TextMuted);
        }

        if (snap != null) DrawCombatJob(snap, TribeGoals.Taking(snap.Days, S.LeftOut), effective == TribeGoal.Levelling);

        ImGui.Dummy(new Vector2(0, 6 * s));
        using (Ui.F.Strong.Push()) Ui.Text(L("Options"));
        var v = S.PauseForCutscenes;
        if (Ui.Checkbox(L("Pause for cutscenes"), ref v, L("Off: the run skips quest cutscenes. On: it pauses so you can watch, and Resume carries on.")))
        {
            S.PauseForCutscenes = v;
            Config.Save();
        }
        v = S.PauseForRankQuest;
        if (Ui.Checkbox(L("Pause for rank quests"), ref v,
                L("Under Rank up, pause if a daily fills the bar and more reports are ready for that society.")))
        {
            S.PauseForRankQuest = v;
            Config.Save();
        }
        v = S.LeaveOutSay;
        if (Ui.Checkbox(L("Leave out quests that /say in public"), ref v,
                L("Some dailies have you say a phrase in /say, which players nearby see. The run says only the quest's own phrase, and never twice: if the game misses it, the run asks you to do that step. On: those quests are yours to do.")))
        {
            S.LeaveOutSay = v;
            Config.Save();
            snapshot = null;
        }
        v = S.HandInLosingTomestones;
        if (Ui.Checkbox(L("Hand in even when tomestones would be lost"), ref v,
                L("Allow Allagan Tomestones to be lost when handing in a daily. Company Seals have a separate option; other rewards still need your approval.")))
        {
            S.HandInLosingTomestones = v;
            Config.Save();
        }
        v = S.HandInLosingSeals;
        if (Ui.Checkbox(L("Hand in at full reputation even when Company Seals would be lost"), ref v,
                L("Allow Company Seals to be lost when the hand-in warning also lists Reputation. Tomestones need their own option; anything else still asks.")))
        {
            S.HandInLosingSeals = v;
            Config.Save();
        }
        DrawPreferredMateria();
        v = S.WatchByHand;
        if (Ui.Checkbox(L("Note what the run would do while I do society quests myself"), ref v,
                L("For bug reports: the debug log notes the steps and targets the run would pick. It only watches, it never acts.")))
        {
            S.WatchByHand = v;
            Config.Save();
        }
        Ui.EndCard();
    }

    private void DrawPreferredMateria()
    {
        var title = L("Preferred materia");
        var help = L("Takes any grade of your chosen materia when a society quest offers it. Otherwise the run uses its usual reward order.");
        using var setting = Ui.Setting(title, help);
        if (Ui.Collecting) return;

        materiaTypes ??= MateriaItems.RewardFamilies().OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var index = Array.FindIndex(materiaTypes, m => m.Stat == S.PreferredMateriaStat);
        using (Ui.F.Strong.Push()) Ui.Text(title);
        if (Ui.DropdownField("##tribemateria", index < 0 ? L("Automatic") : materiaTypes[index].Name, L("Choose materia"),
                320 * Ui.S, gameIcon: index < 0 ? 0 : materiaTypes[index].Icon))
        {
            materiaItems = [new(L("Automatic")), .. materiaTypes.Select(m => new DropdownItem(m.Name, Sub: m.StatName, GameIcon: m.Icon))];
        }
        var pick = Ui.DropdownList("##tribemateria", materiaItems, index + 1, "");
        if (pick >= 0)
        {
            S.PreferredMateriaStat = pick == 0 ? 0 : materiaTypes[pick - 1].Stat;
            Config.Save();
        }
        Ui.Wrapped(help, Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 4 * Ui.S));
    }

    /// <summary>
    /// The job the run's fights are done on (Settings, Monster drops), where a fight can come up: with a battle society
    /// or the Ixal unlocked and ticked. A chip with the job, or in warning colours what's missing, and where to change it.
    /// </summary>
    private static void DrawCombatJob(Snapshot snap, List<TribeToday> taking, bool levelling)
    {
        if (!taking.Any(d => d.Tribe.Kind == TribeKind.Battle || d.Tribe.Id == QuestPolicy.IxalId)) return;
        var s = Ui.S;
        ImGui.Dummy(new Vector2(0, 6 * s));
        using (Ui.F.Strong.Push()) Ui.Text(L("Combat job"));
        var job = snap.Who.CombatJob;
        if (job != 0 && snap.Who.Of(job) is { Fights: true } picked)
        {
            Ui.Chip(L($"{ClassName(job)}, level {picked.Level}"), Palette.ClassJobColor(job), job: job);
            Ui.Wrapped(levelling
                ? L("The job picked under Settings, Monster drops. Battle societies' dailies and the fights in Ixal dailies are done on it, in its best gearset, with the chocobo as set there. Under Levelling a battle daily goes to a lower combat job when one is at least 5 levels above it.")
                : L("The job picked under Settings, Monster drops. Battle societies' dailies and the fights in Ixal dailies are done on it, in its best gearset, with the chocobo as set there."), Palette.TextMuted);
            if (!picked.HasGearset)
                Ui.Wrapped(L($"No gearset is saved for {ClassName(job)}: the run can only change to a job with one."), Palette.Warn);
            return;
        }
        Ui.Chip(job == 0 ? L("None picked") : L($"No combo for {ClassJobs.Abbreviation(job)}"), Palette.Warn, FontAwesomeIcon.ExclamationTriangle);
        Ui.Wrapped(L("Battle societies' dailies and the fights in Ixal dailies need a combat job: pick one under Settings, Monster drops. Without one, battle dailies are only taken on the combat job you're on when you start, and Ixal dailies with a fight are left out."), Palette.TextMuted);
    }

    // ------------------------------------------------------------------ the day

    private void DrawDay(Snapshot snap, float w)
    {
        var s = Ui.S;
        Ui.BeginCard(Palette.WithAlpha(Palette.Accent, 0.07f), width: w);
        Ui.Icon(FontAwesomeIcon.CalendarAlt, Palette.Accent);
        ImGui.SameLine(0, 10 * s);
        ImGui.BeginGroup();
        using (Ui.F.Strong.Push()) Ui.Text(L($"{snap.Allowances} of {Game.Tribes.DailyAllowance} allowances left today"));
        var reset = Game.Tribes.NextReset;
        Ui.Wrapped(L($"They come back in {Until(reset)}, at {reset:HH:mm} your time. Each giver offers up to 3 dailies a day, and 3 more of the new rank on the day you rank up, when that rank has dailies of its own."), Palette.TextMuted);
        ImGui.EndGroup();

        var leftovers = snap.Accepted.Where(a => a.Leftover).ToList();
        if (leftovers.Count > 0)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            Ui.Chip(L("Left over from yesterday"), Palette.Warn, FontAwesomeIcon.ExclamationTriangle);
            var names = string.Join(", ", leftovers.Select(a => $"\"{a.Quest.Name}\""));
            Ui.Wrapped(leftovers.Count == 1
                ? L($"{names} was accepted before the reset. The game gives no new dailies until it's handed in or abandoned.")
                : L($"{names} were accepted before the reset. The game gives no new dailies until they're handed in or abandoned."), Palette.Warn);
        }

        var ready = snap.Days.Where(d => d.RankQuestReady != null).ToList();
        if (ready.Count > 0)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            var readyNames = Join(ready.Select(d => d.Tribe.Name));
            Ui.Wrapped(L($"Rank quest ready for {readyNames}. Open the society to see whether Provenance can play it."),
                Palette.Text);
        }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ societies

    private void DrawSocieties(TribeData data, Snapshot snap, float w, bool craftOrGather)
    {
        var s = Ui.S;
        var days = snap.Days.Where(d => d.Tribe.CraftOrGather == craftOrGather).ToList();
        if (days.Count == 0) return;
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(craftOrGather ? L("Crafter and gatherer societies") : L("Battle societies"));
        Ui.Wrapped(craftOrGather
            ? L("Their dailies are the run's: open one for today's quests and what's in the way.")
            : L("Their dailies are the run's too, fights included, on your combat job: open one for today's quests and what's in the way."), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 4 * s));
        foreach (var day in days)
        {
            var state = StateOf(day, snap);
            DrawRow(data, day, state);
            if (open.Contains(day.Tribe.Id)) DrawDetails(data, day, state, snap);
        }
        Ui.EndCard();
    }

    private enum State { Locked, Leftover, RankQuest, Top, DoneToday, UnderWay, LeftOut, Open }

    private State StateOf(TribeToday day, Snapshot snap)
    {
        if (!day.Unlocked) return State.Locked;
        if (snap.Accepted.Any(a => a.Leftover && a.Quest.TribeId == day.Tribe.Id)) return State.Leftover;
        if (day.RankQuestReady != null) return State.RankQuest;
        if (S.LeftOut.Contains(day.Tribe.Id)) return State.LeftOut;
        if (day.Offers.Any() && day.LeftToday(Game.Tribes.DailyAllowance) == 0)
            return day.Offers.All(o => o.State == OfferState.Done) ? State.DoneToday : State.UnderWay;
        if (day.AtTop) return State.Top;
        return State.Open;
    }

    private void DrawRow(TribeData data, TribeToday day, State state)
    {
        var s = Ui.S;
        var t = day.Tribe;
        var width = Ui.CardInnerWidth;
        var h = 46 * s;
        var start = ImGui.GetCursorScreenPos();
        var isOpen = open.Contains(t.Id);
        if (ImGui.InvisibleButton("##tribe" + t.Id, new Vector2(width, h)))
        {
            if (!open.Remove(t.Id)) open.Add(t.Id);
        }
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var dl = ImGui.GetWindowDrawList();
        var hover = Ui.Fade(ImGui.GetID("##tribehover" + t.Id), hovered ? 1f : 0f, 22f);
        if (hover > 0.01f)
            dl.AddRectFilled(start - new Vector2(8 * s, 0), start + new Vector2(width + 8 * s, h), Palette.U32(Palette.WithAlpha(Palette.Raised, 0.7f * hover)), Ui.InputRadius * s);

        // Chevron, then name over place.
        using (Ui.F.IconSmall.Push())
        {
            var glyph = (isOpen ? FontAwesomeIcon.AngleDown : FontAwesomeIcon.AngleRight).ToIconString();
            var gs = ImGui.CalcTextSize(glyph);
            dl.AddText(new Vector2(start.X + 6 * s - gs.X / 2, start.Y + (h - gs.Y) / 2), Palette.U32(Palette.Mix(Palette.TextFaint, Palette.TextMuted, hover)), glyph);
        }
        var x = start.X + 22 * s;
        using (Ui.F.Strong.Push()) dl.AddText(new Vector2(x, start.Y + 5 * s), Palette.U32(state == State.Locked ? Palette.TextMuted : Palette.Text), t.Name);
        using (Ui.F.Small.Push()) dl.AddText(new Vector2(x, start.Y + 26 * s), Palette.U32(Palette.TextMuted), t.Place);

        // Status chip on the right; rank and today's count in between, when there's room.
        var (chipText, chipColor, chipIcon) = Chip(day, state);
        var chipLeft = start.X + width;
        if (chipText != null)
        {
            chipLeft -= Ui.ChipWidth(chipText, chipIcon);
            ImGui.SetCursorScreenPos(new Vector2(chipLeft, start.Y + (h - 20 * s) / 2));
            Ui.Chip(chipText, chipColor, chipIcon);
        }
        if (day.Unlocked)
        {
            var rankX = start.X + MathF.Max(190 * s, width * 0.42f);
            if (rankX + 110 * s < chipLeft - 8 * s)
            {
                dl.AddText(new Vector2(rankX, start.Y + 6 * s), Palette.U32(Palette.Text), RankText(data, day));
                ImGui.SetCursorScreenPos(new Vector2(rankX, start.Y + 30 * s));
                var fraction = day.AtTop ? 1f : day.Needed > 0 ? Math.Clamp(day.Value / (float)day.Needed, 0f, 1f) : 0f;
                Ui.Bar("##rep" + t.Id, fraction, day.BarFull ? Palette.Warn : Palette.Accent, 100 * s, 5);
            }
            var todayText = TodayText(day);
            var todayX = rankX + 130 * s;
            using (Ui.F.Small.Push())
            {
                var tw = ImGui.CalcTextSize(todayText).X;
                if (todayText.Length > 0 && todayX + tw < chipLeft - 10 * s)
                    dl.AddText(new Vector2(todayX, start.Y + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.TextMuted), todayText);
            }
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h));
        ImGui.Dummy(new Vector2(width, 0));
    }

    /// <summary>"Honored", "Bloodsworn, the top", "Allied".</summary>
    private static string RankText(TribeData data, TribeToday day)
    {
        var name = data.RankName(day.Tribe, day.Rank, day.Allied);
        return day.AtTop && !day.Allied ? L($"{name}, the top") : name;
    }

    /// <summary>"2 of 3 today": taken, of what the day allows the society (6 on a rank-up day, more with several givers).</summary>
    private static string TodayText(TribeToday day)
    {
        var all = day.Taken + day.LeftToday(Game.Tribes.DailyAllowance);
        return all == 0 ? "" : L($"{day.Taken} of {all} today");
    }

    /// <summary>The status chip: what stands in the way, or what's done; nothing while today's quests are open.</summary>
    private static (string? Text, Vector4 Color, FontAwesomeIcon? Icon) Chip(TribeToday day, State state) => state switch
    {
        State.Locked => (L("Locked"), Palette.TextMuted, FontAwesomeIcon.Lock),
        State.Leftover => (L("Left over from yesterday"), Palette.Warn, FontAwesomeIcon.ExclamationTriangle),
        State.RankQuest => (L("Rank quest ready"), Palette.Warn, FontAwesomeIcon.Book),
        State.DoneToday => (L("Done today"), Palette.Accent, FontAwesomeIcon.Check),
        State.UnderWay => (L("Under way"), Palette.Accent, FontAwesomeIcon.Hourglass),
        State.LeftOut => (L("Left out"), Palette.TextMuted, FontAwesomeIcon.MinusCircle),
        State.Top => day.Offers.Any() ? (null, default, null) : (L("Top rank"), Palette.Accent, FontAwesomeIcon.Crown),
        _ => (null, default, null),
    };

    // ------------------------------------------------------------------ a society opened

    private void DrawDetails(TribeData data, TribeToday day, State state, Snapshot snap)
    {
        var s = Ui.S;
        var t = day.Tribe;
        var indent = 22 * s;
        ImGui.Indent(indent);
        if (!day.Unlocked)
        {
            DrawUnlock(data, t, snap.Who);
        }
        else
        {
            var include = !S.LeftOut.Contains(t.Id);
            ImGui.PushID((int)t.Id);
            if (Ui.Checkbox(L("Include in the run"), ref include, L("Left out, the run doesn't visit this society."), search: false))
            {
                if (include) S.LeftOut.Remove(t.Id);
                else S.LeftOut.Add(t.Id);
                Config.Save();
            }
            ImGui.PopID();
            foreach (var left in snap.Accepted.Where(a => a.Leftover && a.Quest.TribeId == t.Id))
                Ui.Wrapped(L($"\"{left.Quest.Name}\" is left over from before the reset: hand it in or abandon it, and the giver offers today's dailies."), Palette.Warn);
            DrawRank(data, day, snap);
            DrawQuests(day, snap);
        }
        DrawShop(data, day);
        DrawAchievements(data, t);
        ImGui.Unindent(indent);
        ImGui.Dummy(new Vector2(0, 8 * s));
    }

    /// <summary>A locked society: the unlock quests still to do, where to get each, what each needs first, and the Unlock button.</summary>
    private void DrawUnlock(TribeData data, Tribe t, PlayerClasses who)
    {
        var s = Ui.S;
        var steps = t.Unlock.Where(u => !Game.Tribes.QuestDone(u.QuestId)).ToList();
        if (steps.Count == 0)
        {
            Ui.Wrapped(L("Its unlock quests are done, but the game hasn't sent the rank yet."), Palette.TextMuted);
            return;
        }
        var first = steps[0];
        var firstWhere = Where(first.Place, first.MapPosition);
        Ui.Wrapped(first.Requirement.Length > 0
            ? L($"Unlock it with the quest \"{first.Name}\" from {first.NpcName} in {firstWhere}, on {first.Requirement}.")
            : L($"Unlock it with the quest \"{first.Name}\" from {first.NpcName} in {firstWhere}."), Palette.Text);
        var before = first.Previous.Where(p => !Game.Tribes.QuestDone(p.QuestId)).Select(p => $"\"{p.Name}\"").ToList();
        if (before.Count > 0) Ui.Wrapped(L($"It needs {Join(before)} done first."), Palette.TextMuted);
        foreach (var next in steps.Skip(1))
            Ui.Wrapped(L($"Then \"{next.Name}\" from {next.NpcName} in {Where(next.Place, next.MapPosition)}."), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 4 * s));
        DrawUnlockAction(data, t, who);
        ImGui.Dummy(new Vector2(0, 2 * s));
    }

    /// <summary>
    /// The Unlock button, greyed with its reason in words under it (not only on hover); while this society's unlock goes,
    /// what it does instead, with Resume and Stop when it waits.
    /// </summary>
    private void DrawUnlockAction(TribeData data, Tribe t, PlayerClasses who)
    {
        var s = Ui.S;
        if (Loop.Unlocking?.Id == t.Id)
        {
            using (Ui.F.Small.Push()) Ui.Wrapped(Loop.Waiting ?? Loop.Status, Loop.Waiting != null ? Palette.Warn : Palette.TextMuted);
            if (!Loop.Paused) return;
            ImGui.Dummy(new Vector2(0, 2 * s));
            if (Ui.Button(L("Resume"), Ui.Kind.Primary, FontAwesomeIcon.Play, id: $"##unlockresume{t.Id}",
                    tooltip: L("Tries the quest again, or goes on with the next one if you finished it."))) Loop.Resume();
            ImGui.SameLine(0, 10 * s);
            if (Ui.Button(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop, id: $"##unlockstop{t.Id}",
                    tooltip: L("Ends the unlock. Unlock starts again from the first quest not done."))) Loop.Stop();
            return;
        }
        var why = Loop.UnlockBlocker(data, t, who);
        if (Ui.Button(L($"Unlock {t.Name}"), Ui.Kind.Secondary, FontAwesomeIcon.Unlock, enabled: why == null, id: $"##unlock{t.Id}",
                tooltip: why ?? L("Travels to each unlock quest's giver, puts on its class, accepts it and plays it to the hand-in, until the society is unlocked. It stops and asks at anything it doesn't know.")))
            startProblem = Loop.StartUnlock(t.Id);
        if (why != null)
            using (Ui.F.Small.Push()) Ui.Wrapped(why, Palette.TextMuted);
        else if (Loop.UnlockLater(data, t, who) is { Reason: { } later })
            using (Ui.F.Small.Push()) Ui.Wrapped(L($"It stops before a later quest: {later}"), Palette.TextMuted);
    }

    /// <summary>The bar and what's next: the rank quest, or the dailies and days to the next rank and to the top.</summary>
    private void DrawRank(TribeData data, TribeToday day, Snapshot snap)
    {
        var s = Ui.S;
        var t = day.Tribe;
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (day.RankQuestReady is { } rq)
        {
            Ui.Wrapped(L($"The bar is full: the rank quest \"{rq.Name}\" is next, from {rq.NpcName} in {Where(rq.Place, rq.MapPosition)}. Until it's done, dailies give no reputation."), Palette.Warn);
            var first = rq.OneOfFirst.Where(q => !Game.Tribes.QuestDone(q.QuestId)).ToList();
            if (first.Count == rq.OneOfFirst.Count && first.Count > 0)
                {
                var either = JoinOr(first.Select(q => $"\"{q.Name}\""));
                Ui.Wrapped(L($"Before it, one of {either} (either does)."), Palette.TextMuted);
            }
            var verdict = data.Quest(rq.QuestId) is { } rankQuest ? RankQuestPolicy.Judge(rankQuest) : null;
            using (Ui.F.Small.Push())
                Ui.Wrapped(verdict is { CanPlay: false, Reason: { } why } ? why
                    : L("Provenance can play it when one of your classes qualifies: with \"Pause for rank quests\" on, the run pauses when a daily fills the bar and offers \"Play the rank quest\"."),
                    Palette.TextMuted);
            return;
        }
        if (day.AtTop)
        {
            var allied = t.IntersocietalQuest != 0 && !day.Allied && t.Expansion > 0
                ? L($" The quest \"{t.IntersocietalName}\" makes it Allied, once all three of the expansion's societies are at the top (it takes a combat class).")
                : "";
            var topRank = data.RankName(t, day.Rank, day.Allied);
            Ui.Wrapped(L($"{topRank}, the top rank. The dailies still pay currency and gil.{allied}"), Palette.TextMuted);
            return;
        }
        var ladder = data.Ladder(t.Id);
        var standing = day.Standing(snap.Allowances);
        var next = TribeRanks.ToNext(ladder, standing);
        var top = TribeRanks.ToTop(ladder, standing);
        var nextName = data.RankName(t, day.Rank + 1, day.Allied);
        var line = L($"{day.Value:N0} of {day.Needed:N0} reputation. {Dailies(next)} to {nextName}{Days(next)}");
        if (day.Rank + 1 < t.MaxRank && top.Known)
        {
            var topName = data.RankName(t, t.MaxRank, false);
            line = L($"{line}, {Dailies(top)} to {topName}{Days(top)}");
        }
        Ui.Wrapped(line + ".", Palette.TextMuted);
        if (t.RankQuest(day.Rank) is { } upcoming)
            using (Ui.F.Small.Push()) Ui.Wrapped(L($"Then the rank quest \"{upcoming.Name}\"."), Palette.TextFaint);
    }

    private static string Dailies(RankEstimate e) => !e.Known ? L("some dailies") : e.Dailies == 1 ? L($"{e.Dailies} more daily") : L($"{e.Dailies} more dailies");

    private static string Days(RankEstimate e)
        => !e.Known || e.Days == 0 ? "" : e.LastDay == 0 ? L(", today") : e.Days == 1 ? L(", tomorrow") : L($", about {e.Days} days");

    // ------------------------------------------------------------------ today's quests

    private void DrawQuests(TribeToday day, Snapshot snap)
    {
        var s = Ui.S;
        var catalog = Plans.Catalog!;
        ImGui.Dummy(new Vector2(0, 6 * s));
        using (Ui.F.Strong.Push()) Ui.Text(L("Today's quests"));
        var withOffers = day.Givers.Where(g => g.Offers.Count > 0).ToList();
        if (withOffers.Count == 0)
        {
            Ui.Wrapped(day.RankedUpToday
                ? L("You ranked up today, and this rank has no dailies of its own: the givers offer nothing more until the reset.")
                : L("Nothing offered today."), Palette.TextMuted);
            return;
        }
        foreach (var giver in withOffers)
        {
            if (withOffers.Count > 1)
                using (Ui.F.Small.Push()) Ui.Text(giver.Giver.Name, Palette.TextMuted);
            foreach (var offer in giver.Offers) DrawQuest(catalog, day, offer, snap);
            DrawCheck(giver.Giver);
        }
    }

    private void DrawQuest(GameCatalog catalog, TribeToday day, TribeOffer offer, Snapshot snap)
    {
        var s = Ui.S;
        var q = offer.Quest;
        var levelling = S.Goal == TribeGoal.Levelling;
        var judgement = QuestPolicy.Judge(q, new PolicyOptions(S.LeaveOutSay, offer.AcceptedAs));
        var job = offer.State == OfferState.Accepted ? offer.AcceptedAs : TribeClasses.Choose(q, snap.Who, levelling);
        QuestReadiness? ready = null;
        if (offer.State == OfferState.Open && judgement.RunCanDo)
            ready = TribeClasses.Readiness(q, snap.Who, levelling, Game.Tribes.OnHand, Game.Tribes.Owns, catalog.ItemName, catalog.ItemNamePlural);
        if (ready is { Ready: true }) job = ready.ClassJob;
        // The combat job a crafter's daily fights on (the Ixal's), when one is usable.
        var fighter = TribeClasses.Fighter(q, snap.Who);

        // The chip says where the quest stands; the line under the name says why, or what it asks.
        string chip;
        Vector4 color;
        FontAwesomeIcon? icon = null;
        uint chipJob = 0;
        string sub;
        if (offer.State == OfferState.Done)
        {
            (chip, color, icon, sub) = (L("Done today"), Palette.Accent, FontAwesomeIcon.Check, What(catalog, q, job, fighter));
        }
        else if (!judgement.RunCanDo)
        {
            (chip, color, icon, sub) = (L("Do it yourself"), Palette.TextMuted, FontAwesomeIcon.UserCheck, judgement.Reason ?? "");
            if (offer.State == OfferState.Accepted && offer.AcceptedAs != 0) sub = L($"Accepted as {ClassJobs.Abbreviation(offer.AcceptedAs)}. {sub}");
        }
        else if (offer.State == OfferState.Accepted && TribeClasses.FighterNeed(q, snap.Who) is { } fight)
        {
            // In the journal as its crafter, but nothing to do its fight on.
            (chip, color, icon, sub) = (NeedChip(fight.Need), Palette.Warn, FontAwesomeIcon.ExclamationTriangle,
                L($"Accepted as {ClassJobs.Abbreviation(offer.AcceptedAs)}. {fight.Text}{CombatJobHint(fight)}"));
        }
        else if (offer.State == OfferState.Accepted)
        {
            (chip, color, chipJob, sub) = (L($"Accepted as {ClassJobs.Abbreviation(offer.AcceptedAs)}"), Palette.ClassJobColor(offer.AcceptedAs), offer.AcceptedAs,
                What(catalog, q, offer.AcceptedAs, fighter));
        }
        else if (ready is { Ready: false } need)
        {
            (chip, color, icon, sub) = (NeedChip(need.Need), Palette.Warn, FontAwesomeIcon.ExclamationTriangle, need.Text ?? "");
            if (need.Need == NeedKind.Crystals) sub += L(" in your bags. The run takes them from your retainers, or gathers them, when it can.");
            else sub += CombatJobHint(need);
        }
        else
        {
            (chip, color, icon, sub) = (L("The run does it"), Palette.Accent, FontAwesomeIcon.Check, What(catalog, q, job, fighter));
        }

        var start = ImGui.GetCursorScreenPos();
        var width = Ui.CardInnerWidth - 22 * s;
        var dl = ImGui.GetWindowDrawList();
        var chipW = Ui.ChipWidth(chip, icon, chipJob);
        var textX = start.X + 38 * s;
        var textW = MathF.Max(80 * s, width - 38 * s - chipW - 12 * s);
        float subH;
        using (Ui.F.Small.Push()) subH = ImGui.CalcTextSize(sub, false, textW).Y;
        var h = MathF.Max(44 * s, 24 * s + subH + 4 * s);

        DrawQuestIcon(dl, catalog, q, job, start + new Vector2(0, 4 * s));
        dl.PushClipRect(start, new Vector2(textX + textW, start.Y + h), true);
        dl.AddText(new Vector2(textX, start.Y + 4 * s), Palette.U32(offer.State == OfferState.Done ? Palette.TextMuted : Palette.Text), q.Name);
        dl.PopClipRect();
        using (Ui.F.Small.Push())
            dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), new Vector2(textX, start.Y + 24 * s), Palette.U32(Palette.TextMuted), sub, textW);
        ImGui.SetCursorScreenPos(new Vector2(start.X + width - chipW, start.Y + 4 * s));
        Ui.Chip(chip, color, icon, chipJob);
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h));
        ImGui.Dummy(new Vector2(width, 0));
    }

    private static string NeedChip(NeedKind need) => need switch
    {
        NeedKind.Crystals => L("Needs crystals"),
        NeedKind.ClassLevel => L("Needs a higher level"),
        NeedKind.Gearset => L("Needs a gearset"),
        NeedKind.EquipItem => L("Needs an item"),
        NeedKind.CombatJob => L("Needs a combat job"),
        _ => L("Needs something"),
    };

    /// <summary>
    /// For a need of the combat job that names the job (its level, its gearset): which job that is and where it's
    /// picked, as a sentence after the need. Nothing for the other needs (theirs say where to go already).
    /// </summary>
    private static string CombatJobHint(QuestReadiness need) => !need.AboutCombatJob ? "" : need.Need switch
    {
        NeedKind.ClassLevel => L(". The run fights on the job picked under Settings, Monster drops."),
        NeedKind.Gearset => L(". Save one, or pick another job under Settings, Monster drops."),
        _ => "",
    };

    /// <summary>The quest's item (what it crafts or gathers for the class), else a glyph for its kind of errand, in a 28 px square.</summary>
    private static void DrawQuestIcon(ImDrawListPtr dl, GameCatalog catalog, TribeQuest q, uint job, Vector2 pos)
    {
        var s = Ui.S;
        var d = 28 * s;
        var item = Item(q, job);
        if (item != 0)
        {
            Ui.DrawItemIcon(dl, catalog.ItemIcon(item), pos, d);
            return;
        }
        var (glyph, color) = Glyph(q);
        dl.AddRectFilled(pos, pos + new Vector2(d), Palette.U32(Palette.WithAlpha(color, 0.14f)), MathF.Min(Ui.IconRadius * s, d * 0.25f));
        using (Ui.F.IconSmall.Push())
        {
            var text = glyph.ToIconString();
            var size = ImGui.CalcTextSize(text);
            dl.AddText(pos + (new Vector2(d) - size) / 2, Palette.U32(color), text);
        }
    }

    /// <summary>The item the quest has this class make or gather (0 for errands).</summary>
    private static uint Item(TribeQuest q, uint job)
    {
        if (q.Craft is { } c && (job == 0 || ClassJobs.IsCrafter(job))) return c.Product;
        if (q.Gather.Count > 0) return (q.GatherFor(job) ?? q.Gather[0]).ItemId;
        return 0;
    }

    private static (FontAwesomeIcon, Vector4) Glyph(TribeQuest q)
    {
        if (q.Has(StepKinds.Snipe)) return (FontAwesomeIcon.Crosshairs, Palette.TextMuted);
        if (q.Has(StepKinds.Stealth)) return (FontAwesomeIcon.EyeSlash, Palette.TextMuted);
        if (q.Has(StepKinds.Combat)) return (FontAwesomeIcon.FistRaised, Palette.Accent);
        if (q.Has(StepKinds.Mount)) return (FontAwesomeIcon.Horse, Palette.Accent);
        if (q.Has(StepKinds.Say)) return (FontAwesomeIcon.CommentDots, Palette.Accent);
        if (q.Has(StepKinds.Emote)) return (FontAwesomeIcon.Smile, Palette.Accent);
        if (q.Has(StepKinds.Carry)) return (FontAwesomeIcon.Box, Palette.Accent);
        if (q.Has(StepKinds.KeyItem)) return (FontAwesomeIcon.Key, Palette.Accent);
        return (FontAwesomeIcon.MapMarkerAlt, Palette.Accent);
    }

    /// <summary>
    /// What the quest asks and as which class, in a few words: "Crafts Snow Removal Tool as Carpenter, up to 4", "Gathers
    /// Ancient Lumber as Botanist", "Fights Zahar'ak lancers and Zahar'ak archers as Paladin", "An errand as Paladin: rides
    /// a quest mount and uses its action".
    /// </summary>
    /// <param name="fighter">The combat job a crafter's daily fights on (the Ixal's); 0 when it has no fight, or no job is usable.</param>
    private static string What(GameCatalog catalog, TribeQuest q, uint job, uint fighter = 0)
    {
        if (q.Craft is { } c && (job == 0 || ClassJobs.IsCrafter(job)))
        {
            // What a crafting daily does in public or on another job is said too: a fight (the Ixal's), a /say phrase.
            var besides = new List<string>();
            if (q.Has(StepKinds.Combat)) besides.Add(L($"fights {Enemies(q)}{As(fighter)}"));
            if (q.Has(StepKinds.Say)) besides.Add(L("says a phrase in /say"));
            var craftName = catalog.ItemName(c.Product);
            var crafts = c.NeedsHq ? L($"Crafts {craftName}{As(job)}, up to {QuestCraft.MostCrafts}, high quality only") : L($"Crafts {craftName}{As(job)}, up to {QuestCraft.MostCrafts}");
            return besides.Count > 0 ? L($"{crafts}, and {Join(besides)}") : crafts;
        }
        if (q.Gather.Count > 0 && (job == 0 || job is 16 or 17))
        {
            var g = q.GatherFor(job) ?? q.Gather[0];
            return L($"Gathers {catalog.ItemName(g.ItemId)}{As(job)}");
        }
        var parts = new List<string>();
        if (q.Has(StepKinds.Mount)) parts.Add(q.Has(StepKinds.MountAction) ? L("rides a quest mount and uses its action") : L("rides a quest mount"));
        if (q.Has(StepKinds.Say)) parts.Add(L("says a phrase in /say"));
        if (q.Emotes.Count > 0) parts.Add(L($"uses {Join(q.Emotes.Select(EmoteCommand))}"));
        if (q.Has(StepKinds.Carry)) parts.Add(L("carries a load"));
        if (q.Has(StepKinds.ItemOnEnemy)) parts.Add(L("uses a key item on an enemy"));
        else if (q.Has(StepKinds.UseItem)) parts.Add(L("uses a key item"));
        else if (q.Has(StepKinds.KeyItem)) parts.Add(L("hands over a key item"));
        if (q.SubZones.Count > 0) parts.Add(L($"goes to {Join(q.SubZones.Select(ZoneName).Where(z => z.Length > 0).Distinct())}"));
        if (q.Has(StepKinds.Snipe)) parts.Add(L("shoots targets"));
        if (q.Has(StepKinds.Stealth)) parts.Add(L("stays unseen under a spell"));
        if (q.Has(StepKinds.Combat))
            return parts.Count > 0 ? L($"Fights {Enemies(q)}{As(job)}; also {Join(parts)}") : L($"Fights {Enemies(q)}{As(job)}");
        return parts.Count == 0 ? L($"An errand{As(job)}: talks to people nearby") : L($"An errand{As(job)}: {Join(parts)}");
    }

    /// <summary>" as Paladin" (nothing while no class is known).</summary>
    private static string As(uint job) => job != 0 ? L($" as {ClassName(job)}") : "";

    /// <summary>
    /// Who a quest fights: the field monsters it counts by name ("Zahar'ak lancers and Zahar'ak archers"), else the
    /// enemies that appear for it (the game data gives those no name).
    /// </summary>
    private static string Enemies(TribeQuest q) => q.FieldEnemies.Count > 0 ? Join(q.FieldEnemies) : L("the quest's own enemies");

    /// <summary>Whether the offers worked out for a giver match what its list showed today.</summary>
    private static void DrawCheck(TribeGiver giver)
    {
        var s = Ui.S;
        ImGui.Dummy(new Vector2(0, 2 * s));
        switch (Game.Tribes.Matches(giver.NpcId))
        {
            case true:
                Ui.Chip(L("Matches the game"), Palette.Accent, FontAwesomeIcon.Check);
                break;
            case false:
                Ui.Chip(L("Differs from the game"), Palette.Danger, FontAwesomeIcon.ExclamationTriangle);
                Ui.Wrapped(L($"{giver.Name}'s list showed other quests. A bug report (Settings, General) helps fix this."), Palette.Danger);
                break;
            default:
                using (Ui.F.Small.Push())
                    Ui.Wrapped(L($"Worked out from today's data. Talking to {giver.Name} checks them."), Palette.TextFaint);
                break;
        }
        ImGui.Dummy(new Vector2(0, 2 * s));
    }

    // ------------------------------------------------------------------ the shop and achievements

    /// <summary>What each rank opens in the society's shops: item icons per rank, with a mark on the ones you already have.</summary>
    private void DrawShop(TribeData data, TribeToday day)
    {
        var s = Ui.S;
        var t = day.Tribe;
        if (t.Shop.Count == 0 || Plans.Catalog is not { } catalog) return;
        ImGui.Dummy(new Vector2(0, 6 * s));
        using (Ui.F.Strong.Push()) Ui.Text(L("What its ranks open"));
        // One entry per item, at the earliest rank that opens it.
        var items = t.Shop.GroupBy(i => i.ItemId).Select(g => g.OrderBy(i => i.Rank < 0 ? int.MaxValue : i.Rank).First()).ToList();
        var labelW = 120 * s;
        foreach (var group in items.GroupBy(i => i.Rank).OrderBy(g => g.Key < 0 ? int.MaxValue : g.Key))
        {
            var label = group.Key switch
            {
                0 => L("From the start"),
                TribeShopItem.AlliedRank => L("Allied"),
                < 0 => L("After quests"),
                _ => data.RankName(t, group.Key, false),
            };
            var reached = group.Key switch
            {
                0 => day.Unlocked,
                TribeShopItem.AlliedRank => day.Allied,
                < 0 => false,
                _ => day.Rank >= group.Key,
            };
            // Placed by screen position: SameLine offsets count from the group and would add the indent again.
            var rowStart = ImGui.GetCursorScreenPos();
            using (Ui.F.Small.Push())
                ImGui.GetWindowDrawList().AddText(new Vector2(rowStart.X, rowStart.Y + (ShopIcon * s - ImGui.GetTextLineHeight()) / 2),
                    Palette.U32(reached ? Palette.Text : Palette.TextMuted), label);
            ImGui.SetCursorScreenPos(new Vector2(rowStart.X + labelW, rowStart.Y));
            ShopIcons(catalog, group.OrderBy(i => i.Kind == ShopItemKind.Other ? 1 : 0).ThenBy(i => i.Kind).ToList(), rowStart.X + labelW);
            ImGui.Dummy(new Vector2(0, 2 * s));
        }
        using (Ui.F.Small.Push())
            Ui.Wrapped(L("A check marks what you already have (mounts, minions, orchestrion rolls, cards and the like). Hover for the price."), Palette.TextFaint);
    }

    /// <summary>Shop icons are this big (before the interface scale).</summary>
    private const float ShopIcon = 26f;

    private static void ShopIcons(GameCatalog catalog, List<TribeShopItem> items, float left)
    {
        var s = Ui.S;
        var d = ShopIcon * s;
        var first = true;
        foreach (var item in items)
        {
            if (!first)
            {
                ImGui.SameLine(0, 4 * s);
                if (Ui.RemainingWidth() < d)
                {
                    ImGui.NewLine();
                    ImGui.SetCursorScreenPos(new Vector2(left, ImGui.GetCursorScreenPos().Y));
                }
            }
            first = false;
            var pos = ImGui.GetCursorScreenPos();
            Ui.ItemIcon(catalog.ItemIcon(item.ItemId), ShopIcon);
            var owned = item.Unlockable ? Game.Tribes.Owned(item.ItemId) : null;
            if (owned == true)
            {
                // A small check badge in the corner: owned.
                var dl = ImGui.GetWindowDrawList();
                var c = pos + new Vector2(d - 4 * s, d - 4 * s);
                dl.AddCircleFilled(c, 6.5f * s, Palette.U32(Palette.Surface));
                dl.AddCircleFilled(c, 5.5f * s, Palette.U32(Palette.Accent));
                var ink = Palette.U32(Palette.OnAccent);
                dl.AddLine(c + new Vector2(-2.6f, 0.1f) * s, c + new Vector2(-0.7f, 2f) * s, ink, 1.6f * s);
                dl.AddLine(c + new Vector2(-0.7f, 2f) * s, c + new Vector2(2.8f, -1.9f) * s, ink, 1.6f * s);
            }
            if (ImGui.IsItemHovered())
            {
                var cost = item.Currency == 1 ? L($"{item.Cost:N0} gil") : $"{item.Cost:N0} {(item.Cost == 1 ? catalog.ItemName(item.Currency) : catalog.ItemNamePlural(item.Currency))}";
                var gate = item.Rank < 0 && item.GateName.Length > 0 ? "\n" + L($"After the quest \"{item.GateName}\".") : "";
                var have = owned switch { true => "\n" + L("You have it."), false => "\n" + L("Not yours yet."), _ => "" };
                Ui.ShowTooltip($"{catalog.ItemName(item.ItemId)}{(item.Count > 1 ? $" x{item.Count}" : "")}\n{cost}.{gate}{have}");
            }
        }
    }

    private static void DrawAchievements(TribeData data, Tribe t)
    {
        var s = Ui.S;
        if (t.Achievements.Count == 0) return;
        ImGui.Dummy(new Vector2(0, 6 * s));
        Ui.AchievementList(t.Achievements.Select(a => new AchievementEntry(a.Name,
            a.Intersocietal ? L("the intersocietal quests") : data.RankName(t, a.Rank, false),
            AchievementWatch.Done(a.Id), a.Icon, AchievementWatch.TitleName(a.TitleId))).ToList(), L("Achievements"), $"tribeach{t.Id}");
    }

    // ------------------------------------------------------------------ words

    private static string Where(string place, Vector2 map) => map == Vector2.Zero ? place : $"{place} ({map.X:0.0}, {map.Y:0.0})";

    private static string Join(IEnumerable<string> parts)
    {
        var list = parts.ToList();
        if (list.Count < 2) return list.Count == 0 ? "" : list[0];
        var head = string.Join(", ", list.Take(list.Count - 1));
        var tail = list[^1];
        return L($"{head} and {tail}");
    }

    private static string JoinOr(IEnumerable<string> parts)
    {
        var list = parts.ToList();
        if (list.Count < 2) return list.Count == 0 ? "" : list[0];
        var head = string.Join(", ", list.Take(list.Count - 1));
        var tail = list[^1];
        return L($"{head} or {tail}");
    }

    /// <summary>A class's name as the game spells it, each word capitalised ("Carpenter", "Dark Knight"); its abbreviation when the sheet has none.</summary>
    private static string ClassName(uint job)
    {
        var name = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().GetRowOrDefault(job)?.Name.ExtractText() ?? "";
        return name.Length == 0 ? ClassJobs.Abbreviation(job) : string.Join(' ', name.Split(' ').Select(TribeData.Capitalise));
    }

    private static string EmoteCommand(uint emote)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Emote>().GetRowOrDefault(emote)?.TextCommand.ValueNullable?.Command.ExtractText() is { Length: > 0 } c ? c : L("an emote");

    private static string ZoneName(uint territory)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory)?.PlaceName.ValueNullable?.Name.ExtractText() ?? "";

    private static string Until(DateTime when)
    {
        var left = when - DateTime.Now;
        if (left <= TimeSpan.Zero) return L("a moment");
        if (left.TotalHours >= 1) return L($"{(int)left.TotalHours} h {left.Minutes} min");
        return L($"{Math.Max(1, left.Minutes)} min");
    }
}
