using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Planning;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Deliveries.Data;
using Provenance.Modules.Deliveries.Logic;
using Deliver = Provenance.Modules.Deliveries.Game.Deliveries;
using DeliveryRun = Provenance.Modules.Deliveries.Run.DeliveryRun;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Deliveries.UI;

/// <summary>
/// Custom Deliveries (Expeditions): the run (progress, goal and options, this week's plan), the week (deliveries left,
/// the reset, bonus clients) and every client with its level, deliveries this week and status; a client opens to this
/// week's three requests, what they pay, whether they match what the game showed, and what's ahead.
/// </summary>
internal sealed class DeliveriesPage : Page
{
    private readonly HashSet<uint> open = new();
    private string? startProblem;

    private readonly DeliveriesModule module;

    public DeliveriesPage(CoreContext core, DeliveriesModule module) : base(core) => this.module = module;

    private DeliveryRun Loop => module.Loop;
    private DeliverySettings S => Config.Deliveries;

    public override string Title => L("Custom Deliveries");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.BoxOpen;

    public override (string Text, Vector4 Color)? Status
        => Loop.Active ? (Loop.Status, Palette.Accent)
            : Loop.Problem != null ? (L("The run stopped with a problem; see below"), Palette.Warn)
            : Deliver.Loaded ? (L($"{Deliver.Remaining} of {Deliver.WeeklyAllowance} deliveries left this week"), Palette.TextMuted) : null;

    public override (Vector4 Color, bool Pulse)? Live => Loop.Active ? (Palette.Accent, true) : null;

    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            if (Loop.Active)
            {
                foreach (var a in DeliveryRunActions(Loop)) yield return a;
                yield break;
            }
            yield return new FooterAction(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => _ = OnFramework(L("start custom deliveries"), () => startProblem = Loop.Start()),
                Tooltip: L("Makes what this week's plan needs (crafted and gathered requests), then hands it all in."));
        }
    }

    /// <summary>The run's buttons while it goes: Stop, and Pause / Resume (Stop alone while a stop is on its way).</summary>
    public static IEnumerable<FooterAction> DeliveryRunActions(DeliveryRun loop)
    {
        yield return new FooterAction(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop, () => _ = OnFramework(L("stop custom deliveries"), () => loop.Stop()),
            Tooltip: loop.Paused ? L("Ends the run.") : L("Stops once the item being crafted is finished; anything else stops right away."));
        if (loop.Stopping) yield break;
        if (loop.Paused)
            yield return new FooterAction(L("Resume"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => _ = OnFramework(L("resume custom deliveries"), loop.Resume), Tooltip: L("Carries on where it paused."));
        else if (loop.Pausing)
            yield return new FooterAction(L("Keep going"), Ui.Kind.Secondary, FontAwesomeIcon.Play, () => _ = OnFramework(L("resume custom deliveries"), loop.Resume), Tooltip: L("Never mind the pause."));
        else
            yield return new FooterAction(L("Pause"), Ui.Kind.Secondary, FontAwesomeIcon.Pause, () => _ = OnFramework(L("pause custom deliveries"), loop.Pause),
                Tooltip: L("Pauses after the item being crafted, otherwise right away. Resume plans again from what's in your bags."));
    }

    internal static async Task OnFramework(string operation, Action action)
    {
        try { await Services.Framework.RunOnFrameworkThread(action).ConfigureAwait(false); }
        catch (Exception error)
        {
            Services.Log.Error(error, "Could not {Operation}", operation);
            Services.Chat.PrintError("[Provenance] " + L($"Couldn't {operation}. Details are in the Dalamud log."));
        }
    }

    private DeliveryData? Data => Plans.Catalog?.Deliveries();

    /// <summary>The part the page shows while the clients can't be read yet; the settings point the search there meanwhile.</summary>
    private static Ui.SettingRef NotRead => new(L("The client list isn't read yet"));

    public override void Draw()
    {
        var s = Ui.S;
        var w = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * s);
        Ui.Heading(L("Custom Deliveries"), L("Collectables for the clients below, 12 a week between them. Start makes what this week's plan needs (crafted and gathered requests for now), then hands it all in."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (Ui.Collecting)
        {
            // Read unseen by the search: the settings alone, nothing of the week or the plan worked out. Until the
            // client list is read they don't show; picking one then points at the card that says so.
            using (Ui.Reveal(Data is { Clients.Count: > 0 } && Deliver.Loaded, NotRead, L("Shows once the client list has been read.")))
                DrawSettings(null, w);
            return;
        }
        OtherPluginsNotice.Draw(Context, w);
        if (startProblem != null && !Loop.Active)
        {
            Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
            ImGui.SameLine(0, 8 * s);
            Ui.Wrapped(L($"Can't start: {startProblem}"), Palette.Warn, w);
            ImGui.Dummy(new Vector2(0, 2 * s));
        }
        if (Data is not { Clients.Count: > 0 } data)
        {
            using (Ui.Anchor(NotRead))
                Ui.Wrapped(Plans.Catalog == null ? L("Reading the game data…") : L("The game data has no custom deliveries."), Palette.TextMuted);
            return;
        }

        var weeks = module.Planning.Weeks();
        if (Loop.Active || Loop.Lines.Count > 0) DrawProgress(w);
        if (Deliver.Loaded) DrawWeek(weeks, w);
        else
            using (Ui.Anchor(NotRead))
                DrawNotLoaded(w);
        if (Deliver.Loaded)
        {
            DrawSettings(weeks, w);
            DrawPlan(Context, module, w, false);
        }
        DrawClients(data, weeks, w);
    }

    // ------------------------------------------------------------------ progress

    private void DrawProgress(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(Loop.Active ? L("Under way") : L("Last run"));
        if (Loop.Active) Ui.Wrapped(Loop.Status, Palette.Text);
        if (Loop.Visiting is { } client) Ui.Chip(client.Name, Palette.Accent, FontAwesomeIcon.BoxOpen);
        using (Ui.F.Small.Push())
            Ui.Muted(Loop.Active
                ? L($"{Loop.DeliveredThisRound} of {Loop.Planned} delivered this round, {Loop.Delivered} in all")
                : Loop.Delivered == 1 ? L($"{Loop.Delivered} delivery") : L($"{Loop.Delivered} deliveries"));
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

    // ------------------------------------------------------------------ goal and options

    private static string[] Goals => Enum.GetValues<DeliveryGoal>().Select(goal => DeliveryRun.GoalName(goal)).ToArray();
    private List<DropdownItem>? goalItems;

    /// <param name="weeks">This week's clients; null while the search reads the page (the goal shows as picked).</param>
    private void DrawSettings(List<ClientWeek>? weeks, float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        var goals = Goals;
        var title = L("Goal");
        var goalList = string.Join(", ", goals);
        using (Ui.Setting(title, L($"{goalList}, achievement titles")))
        {
            using (Ui.F.Strong.Push()) Ui.Text(title);
            var effective = weeks == null ? S.Goal ?? DeliveryGoal.RankUp : module.Planning.Goal(weeks);
            var goal = (int)effective;
            var canRank = weeks == null || DeliveryPlanning.CanRankUp(weeks);
            var rankDone = L("Every client is at the top level, so there's nothing left to rank up.");
            float goalWidth;
            using (Ui.F.Strong.Push()) goalWidth = goals.Sum(label => ImGui.CalcTextSize(label).X + 28 * s) + 8 * s;
            if (goalWidth <= Ui.CardInnerWidth)
                Ui.Segmented("##deliverygoal", goals, ref goal, off: canRank ? null : new[] { rankDone });
            else
            {
                if (Ui.DropdownField("##deliverygoallist", DeliveryRun.GoalName(effective), L("Pick a goal"), 260 * s, FontAwesomeIcon.Flag))
                    goalItems = goals.Select((label, i) => !canRank && i == (int)DeliveryGoal.RankUp
                        ? new DropdownItem(label, Disabled: true, Tooltip: rankDone) : new DropdownItem(label)).ToList();
                var picked = Ui.DropdownList("##deliverygoallist", goalItems, goal, "");
                if (picked >= 0 && (picked != (int)DeliveryGoal.RankUp || canRank)) goal = picked;
            }
            if (goal != (int)effective) { S.Goal = (DeliveryGoal)goal; Config.Save(); }
            ImGui.Dummy(new Vector2(0, 2 * s));
            if (!canRank && S.Goal == DeliveryGoal.RankUp)
                Ui.Wrapped(L("Every client is at the top level, so Rank up has nothing to do: the run goes for scrips instead."), Palette.TextFaint);
            Ui.Wrapped(effective switch
            {
                DeliveryGoal.RankUp => L("Clients below the top level first, the lowest first, up to their next level each round, at the lowest collectability tier (satisfaction is the same at every tier). Deliveries left over go to clients at the top level, bonus requests first."),
                DeliveryGoal.Scrips => L("The most scrips per delivery, at the best collectability tier your gear reliably reaches. Bonus requests come first."),
                DeliveryGoal.Achievements => L("Each client awards a title at 150 deliveries. Your closest unfinished title comes first. Choose which clients to include below."),
                _ => L("The most gil per delivery, at the best collectability tier your gear reliably reaches. Bonus requests come first."),
            }, Palette.TextMuted);
            if (S.Goal == null)
            {
                Ui.Wrapped(L("Picked for you: Rank up while a client is below the top level, then Scrips. Choosing a goal keeps it."), Palette.TextFaint);
            }
            else if (Ui.LinkButton(L("Pick the goal for me again"), Palette.Accent, FontAwesomeIcon.Undo, L("Rank up while a client is below the top level, then Scrips.")))
            {
                S.Goal = null;
                Config.Save();
            }
        }

        ImGui.Dummy(new Vector2(0, 6 * s));
        using (Ui.F.Strong.Push()) Ui.Text(L("Options"));
        var v = S.PreferCraftGather;
        if (Ui.Checkbox(L("Prefer crafting and gathering"), ref v, L("Fish only when neither the crafted nor the gathered request can be done. Fish come in a later version.")))
        { S.PreferCraftGather = v; Config.Save(); }
        v = S.HandInLosingScrips;
        if (Ui.Checkbox(L("Hand in even when scrips would be lost"), ref v,
                L("Applies to every client and goal. Any purple or orange scrips above the cap are lost.")))
        { S.HandInLosingScrips = v; Config.Save(); }
        v = S.DeliverAnywayWhileRanking;
        if (Ui.Checkbox(L("Deliver anyway while ranking up"), ref v,
                L("Allow scrips above the cap to be lost only for clients below the top level under Rank up."), enabled: !S.HandInLosingScrips))
        { S.DeliverAnywayWhileRanking = v; Config.Save(); }
        if (S.HandInLosingScrips) Ui.Tooltip(L("Hand-ins at the cap are already allowed for every goal."));
        v = S.PauseForCutscenes;
        if (Ui.Checkbox(L("Pause for rank-up cutscenes"), ref v,
                L("Off: the run skips a client's rank-up cutscene. On: the run pauses so you can watch it, and Resume carries on.")))
        { S.PauseForCutscenes = v; Config.Save(); }
        v = S.UseConsumables;
        if (Ui.Checkbox(L("Food and medicine for a higher tier"), ref v,
                L("For Scrips and Gil, use the food and medicine picked on the Character page when they help reach a higher collectability tier.")))
        { S.UseConsumables = v; Config.Save(); }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ the plan

    /// <summary>This week's plan: what goes to whom, and who gets nothing this time and why. Also on the Plan page.</summary>
    public static void DrawPlan(CoreContext core, DeliveriesModule module, float w, bool fromPlanPage)
    {
        var s = Ui.S;
        if (core.Plans.Catalog is not { } catalog) return;
        var planning = module.Planning;
        var plan = planning.Current;
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("This week's plan"));
        if (planning.Pending > 0)
            Ui.Wrapped(planning.Pending == 1 ? L($"Working out what your gear reaches ({planning.Pending} request left)…") : L($"Working out what your gear reaches ({planning.Pending} requests left)…"), Palette.TextMuted);
        if (plan.Count == 0)
        {
            Ui.Wrapped(plan.EmptyReason ?? (Deliver.Remaining == 0 ? L("No deliveries left this week.") : L("Nothing to deliver with the current options.")), Palette.TextMuted);
        }
        else
        {
            if (core.Config.Deliveries.Goal == DeliveryGoal.Achievements)
            {
                var titles = plan.Deliveries.Select(d => d.Client.Id).Distinct().Count();
                Ui.Wrapped(titles == 1 ? L($"{plan.Count} of the {Deliver.Remaining} deliveries left this week will go towards {titles} title.") : L($"{plan.Count} of the {Deliver.Remaining} deliveries left this week will go towards {titles} titles."), Palette.TextMuted);
            }
            else
            {
                var gil = plan.Deliveries.Sum(d => d.GilEach * d.Count);
                var scrips = plan.ScripsKept();
                var rewards = scrips.Count == 0 ? L("0 scrips")
                    : string.Join(L(" and "), scrips.OrderBy(p => p.Key).Select(p => $"{p.Value:N0} {ScripName(p.Key)}"));
                Ui.Wrapped(L($"{plan.Count} of the {Deliver.Remaining} deliveries left this week, for about {gil:N0} gil and {rewards}."), Palette.TextMuted);
            }
            ImGui.Dummy(new Vector2(0, 2 * s));
            foreach (var d in plan.Deliveries) DrawPlanned(catalog, d);
        }
        var skipped = plan.Skipped.Where(x => !x.Why.StartsWith(L("locked"))).ToList();
        if (skipped.Count > 0)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            Ui.Muted(L("Not this time:"));
            foreach (var (client, why) in skipped)
                using (Ui.F.Small.Push()) Ui.Wrapped(L($"{client.Name}: {why}."), Palette.TextMuted);
        }
        if (fromPlanPage)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            if (Ui.LinkButton(L("Open Custom Deliveries"), Palette.Accent, FontAwesomeIcon.BoxOpen)) core.Main.Select<DeliveriesPage>();
        }
        Ui.EndCard();
    }

    private static void DrawPlanned(GameCatalog catalog, PlannedDelivery d)
    {
        var s = Ui.S;
        var start = ImGui.GetCursorScreenPos();
        var width = Ui.CardInnerWidth;
        var h = 40 * s;
        var dl = ImGui.GetWindowDrawList();
        Ui.DrawItemIcon(dl, catalog.ItemIcon(d.Request.Item.ItemId), start + new Vector2(0, (h - 28 * s) / 2), 28 * s);
        var x = start.X + 38 * s;
        dl.AddText(new Vector2(x, start.Y + 3 * s), Palette.U32(Palette.Text), $"{d.Count}x {catalog.ItemName(d.Request.Item.ItemId)}");
        using (Ui.F.Small.Push())
            dl.AddText(new Vector2(x, start.Y + 22 * s), Palette.U32(Palette.TextMuted),
                L($"for {d.Client.Name}, made by {ClassJobs.Abbreviation(d.ClassJob)}, collectability {d.Collectability} or more"));
        var chips = new List<(string Text, Vector4 Color, FontAwesomeIcon Icon)> { KindChip(d.Request.Item) };
        if (d.Request.Bonus) chips.Add((L("Bonus, x1.5"), Palette.Gold, FontAwesomeIcon.Star));
        var right = start.X + width;
        foreach (var chip in Enumerable.Reverse(chips))
        {
            right -= Ui.ChipWidth(chip.Text, chip.Icon);
            ImGui.SetCursorScreenPos(new Vector2(right, start.Y + (h - 20 * s) / 2));
            Ui.Chip(chip.Text, chip.Color, chip.Icon);
            right -= 6 * s;
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h));
        ImGui.Dummy(new Vector2(width, 0));
    }

    // ------------------------------------------------------------------ the week

    private void DrawWeek(List<ClientWeek> weeks, float w)
    {
        var s = Ui.S;
        Ui.BeginCard(Palette.WithAlpha(Palette.Accent, 0.07f), width: w);
        Ui.Icon(FontAwesomeIcon.CalendarAlt, Palette.Accent);
        ImGui.SameLine(0, 10 * s);
        ImGui.BeginGroup();
        using (Ui.F.Strong.Push()) Ui.Text(L($"{Deliver.Remaining} of {Deliver.WeeklyAllowance} deliveries left this week"));
        var reset = Deliver.NextReset;
        Ui.Wrapped(L($"They reset in {Until(reset)}, on {reset:dddd} at {reset:HH:mm}. Each client takes up to 6 a week."), Palette.TextMuted);
        ImGui.EndGroup();

        // Bonus requests (x1.5) only come from clients at the top level.
        var bonus = weeks.SelectMany(x => x.Requests.Where(r => r is { Bonus: true }).Select(r => (x.Client, r!.Item.Kind))).ToList();
        ImGui.Dummy(new Vector2(0, 4 * s));
        if (bonus.Count == 0)
        {
            Ui.Wrapped(L("No bonus requests this week. They come from clients at the top level, and pay half as much again."), Palette.TextMuted);
        }
        else
        {
            Ui.Muted(L("Bonus requests this week, paying half as much again:"));
            ImGui.Dummy(new Vector2(0, 2 * s));
            var x0 = ImGui.GetCursorPosX();
            var first = true;
            foreach (var (client, kind) in bonus)
            {
                var label = L($"{client.Name}, {KindWord(kind)}");
                var cw = Ui.ChipWidth(label, FontAwesomeIcon.Star);
                if (!first)
                {
                    ImGui.SameLine(0, 6 * s);
                    if (Ui.RemainingWidth() < cw) ImGui.NewLine();
                }
                if (ImGui.GetCursorPosX() < x0) ImGui.SetCursorPosX(x0);
                Ui.Chip(label, Palette.Gold, FontAwesomeIcon.Star);
                first = false;
            }
        }
        Ui.EndCard();
    }

    private void DrawNotLoaded(float w)
    {
        var s = Ui.S;
        Ui.BeginCard(Palette.WithAlpha(Palette.Warn, 0.07f), width: w);
        Ui.Icon(FontAwesomeIcon.InfoCircle, Palette.Warn);
        ImGui.SameLine(0, 10 * s);
        ImGui.BeginGroup();
        using (Ui.F.Strong.Push()) Ui.Text(L("Your delivery data isn't in yet"));
        Ui.Wrapped(L("The game sends it once you open its client list (Timers, then Custom Deliveries) or talk to a client. Until then the levels, this week's deliveries and the requests stay empty here."), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 4 * s));
        if (Ui.Button(L("Open the client list"), Ui.Kind.Secondary, FontAwesomeIcon.ListUl, tooltip: L("Opens the game's Custom Deliveries client list, which loads the data.")))
            _ = OnFramework(L("open the Custom Deliveries client list"), OpenClientList);
        ImGui.EndGroup();
        Ui.EndCard();
    }

    private static unsafe void OpenClientList()
    {
        var module = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentModule.Instance();
        var agent = module == null ? null : module->GetAgentByInternalId(FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentId.SatisfactionList);
        if (agent != null && !agent->IsAgentActive()) agent->Show();
    }

    // ------------------------------------------------------------------ clients

    private void DrawClients(DeliveryData data, List<ClientWeek> weeks, float w)
    {
        var s = Ui.S;
        Ui.BeginCard(width: w);
        using (Ui.F.Strong.Push()) Ui.Text(L("Clients"));
        var showTitles = S.Goal == DeliveryGoal.Achievements;
        var reading = showTitles && module.Titles.Reading;
        Ui.Wrapped(showTitles
            ? L("Open a client to include or leave out their title.")
            : L("Open a client for this week's requests and what the next level brings."), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 4 * s));
        var best = ClassJobs.Crafters.Concat(ClassJobs.Gatherers).Max(j => PlanService.JobLevel(j));
        foreach (var week in weeks)
        {
            var c = week.Client;
            var state = StateOf(week, best);
            var included = !S.LeftOut.Contains(c.Id);
            if (state is State.Open or State.DoneThisWeek && !included) state = State.LeftOut;
            DrawRow(week, state, showTitles ? TitleLine(week, state, included, reading) : null);
            if (open.Contains(c.Id)) DrawDetails(data, week, state);
        }
        Ui.EndCard();
    }

    private enum State { Locked, NoData, Unknown, QuestFirst, LevelTooLow, DoneThisWeek, LeftOut, Open }

    private static State StateOf(ClientWeek week, int bestLevel)
    {
        var c = week.Client;
        if (!Deliver.QuestDone(c.UnlockQuest)) return State.Locked;
        if (!Deliver.Loaded) return State.NoData;
        if (!Deliver.Known(c.Id) || week.Rank == 0) return State.Unknown;
        if (GatingQuest(week) != null) return State.QuestFirst;
        if (bestLevel < c.LevelUnlock) return State.LevelTooLow;
        if (week.LeftThisWeek == 0 || Deliver.Remaining == 0) return State.DoneThisWeek;
        return State.Open;
    }

    /// <summary>The story quest holding this level's requests back, while it isn't done.</summary>
    private static DeliveryQuest? GatingQuest(ClientWeek week)
        => week.Client.Quests.FirstOrDefault(q => q.Gates && q.Level == week.Rank && !Deliver.QuestDone(q.QuestId));

    private void DrawRow(ClientWeek week, State state, string? titleLine)
    {
        var s = Ui.S;
        var c = week.Client;
        var width = Ui.CardInnerWidth;
        var textWidth = MathF.Max(1, width - 22 * s);
        var subLineY = 26 * s;
        var h = 46 * s;
        if (titleLine != null)
        {
            using (Ui.F.Strong.Push()) subLineY = 7 * s + MathF.Max(ImGui.GetTextLineHeight(), 20 * s);
            using (Ui.F.Small.Push()) h = subLineY + ImGui.CalcTextSize(titleLine, false, textWidth).Y + 5 * s;
        }
        var start = ImGui.GetCursorScreenPos();
        var isOpen = open.Contains(c.Id);
        if (ImGui.InvisibleButton("##client" + c.Id, new Vector2(width, h)))
        {
            if (!open.Remove(c.Id)) open.Add(c.Id);
        }
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var dl = ImGui.GetWindowDrawList();
        var hover = Ui.Fade(ImGui.GetID("##clienthover" + c.Id), hovered ? 1f : 0f, 22f);
        if (hover > 0.01f)
            dl.AddRectFilled(start - new Vector2(8 * s, 0), start + new Vector2(width + 8 * s, h), Palette.U32(Palette.WithAlpha(Palette.Raised, 0.7f * hover)), Ui.InputRadius * s);

        // Keep the title count and the weekly allowance together even when the text wraps.
        var (chipText, chipColor, chipIcon) = Chip(week, state, titleLine != null);
        var chipRight = start.X + width;
        var chipLeft = chipText == null ? chipRight : chipRight - Ui.ChipWidth(chipText, chipIcon);

        using (Ui.F.IconSmall.Push())
        {
            var glyph = (isOpen ? FontAwesomeIcon.AngleDown : FontAwesomeIcon.AngleRight).ToIconString();
            var gs = ImGui.CalcTextSize(glyph);
            dl.AddText(new Vector2(start.X + 6 * s - gs.X / 2, start.Y + (h - gs.Y) / 2), Palette.U32(Palette.Mix(Palette.TextFaint, Palette.TextMuted, hover)), glyph);
        }
        var x = start.X + 22 * s;
        var dim = state is State.Locked;
        using (Ui.F.Strong.Push()) dl.AddText(new Vector2(x, start.Y + 5 * s), Palette.U32(dim ? Palette.TextMuted : Palette.Text),
            titleLine == null ? c.Name : Ui.Fit(c.Name, chipLeft - x - 8 * s));
        using (Ui.F.Small.Push()) dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), new Vector2(x, start.Y + subLineY),
            Palette.U32(Palette.TextMuted), titleLine ?? c.Place, titleLine == null ? 0 : textWidth);

        // Status chip on the right; level and this week's deliveries in between, when there's room.
        if (chipText != null)
        {
            ImGui.SetCursorScreenPos(new Vector2(chipLeft, start.Y + (titleLine == null ? (h - 20 * s) / 2 : 4 * s)));
            Ui.Chip(chipText, chipColor, chipIcon);
        }
        // A locked client reads as level 1 in the game: nothing to show until it's unlocked.
        if (titleLine == null && week.Rank > 0 && state != State.Locked)
        {
            var levelX = start.X + MathF.Max(190 * s, width * 0.42f);
            var levelText = week.Maxed ? L("Level 5, the top") : L($"Level {week.Rank} of 5");
            var weekText = L($"{week.Used} of {c.PerWeek} this week");
            if (levelX + 110 * s < chipLeft - 8 * s)
            {
                dl.AddText(new Vector2(levelX, start.Y + 6 * s), Palette.U32(Palette.Text), levelText);
                ImGui.SetCursorScreenPos(new Vector2(levelX, start.Y + 30 * s));
                var fraction = week.Maxed ? 1f : week.Required > 0 ? Math.Clamp(week.Satisfaction / (float)week.Required, 0f, 1f) : 0f;
                Ui.Bar("##sat" + c.Id, fraction, Palette.Accent, 100 * s, 5);
            }
            var weekX = levelX + 130 * s;
            using (Ui.F.Small.Push())
            {
                var ww = ImGui.CalcTextSize(weekText).X;
                if (weekX + ww < chipLeft - 10 * s)
                    dl.AddText(new Vector2(weekX, start.Y + (h - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.TextMuted), weekText);
            }
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h));
        ImGui.Dummy(new Vector2(width, 0));
    }

    private string TitleLine(ClientWeek week, State state, bool included, bool reading, bool showWeek = true)
    {
        if (week.Client.TitleGoal is not { } title) return L("No delivery title listed.");
        var (live, saved) = module.Titles.ReadingFor(week.Client);
        var earned = live?.Complete == true || saved?.Complete == true;
        var reward = earned ? L($"Title earned · {title.Reward}") : title.Reward;
        var progress = title.ProgressText(live, saved, S.Goal, state == State.Locked, included, reading && state is not (State.NoData or State.Unknown));
        var weekly = !showWeek || state is State.Locked or State.NoData or State.Unknown ? "" : L($"   ·   {week.Used} of {week.Client.PerWeek} used this week");
        return $"{reward}   ·   {progress}{weekly}";
    }

    /// <summary>The status chip: what stands in the way, or nothing when the client takes deliveries.</summary>
    private static (string? Text, Vector4 Color, FontAwesomeIcon? Icon) Chip(ClientWeek week, State state, bool titles) => state switch
    {
        State.Locked => (L("Locked"), Palette.TextMuted, FontAwesomeIcon.Lock),
        State.NoData => (L("No data yet"), Palette.TextMuted, null),
        State.Unknown => (L("Not readable"), Palette.Warn, null),
        State.QuestFirst => (L("Story quest first"), Palette.Warn, FontAwesomeIcon.Book),
        State.LevelTooLow => (L($"Needs level {week.Client.LevelUnlock}"), Palette.Warn, null),
        State.DoneThisWeek => (L("Done this week"), Palette.Accent, FontAwesomeIcon.Check),
        State.LeftOut => (L("Left out"), Palette.TextMuted, FontAwesomeIcon.MinusCircle),
        State.Open when titles && week.Client.TitleGoal is { } title && week.TitleDeliveries >= title.Required => (L("Title earned"), Palette.Good, FontAwesomeIcon.Check),
        State.Open when titles => (null, default, null),
        _ => week.Requests.Any(r => r is { Bonus: true }) ? (L("Bonus"), Palette.Gold, FontAwesomeIcon.Star) : (null, default, null),
    };

    // ------------------------------------------------------------------ a client opened

    private void DrawDetails(DeliveryData data, ClientWeek week, State state)
    {
        var s = Ui.S;
        var c = week.Client;
        var indent = 22 * s;
        var catalog = Plans.Catalog!;
        ImGui.Indent(indent);
        switch (state)
        {
            case State.Locked:
                Ui.Wrapped(L($"Unlock {c.Name} with the quest \"{c.UnlockQuestName}\" (as a crafter or gatherer at level {c.LevelUnlock} or higher)."), Palette.TextMuted);
                break;
            case State.NoData:
                Ui.Wrapped(L("Open the game's client list once and this fills in."), Palette.TextMuted);
                break;
            case State.Unknown:
                Ui.Wrapped(L("This client is newer than this version of Provenance can read. An update will add it."), Palette.Warn);
                break;
        }

        if (S.Goal == DeliveryGoal.Achievements || state is not (State.Locked or State.NoData or State.Unknown))
        {
            var include = !S.LeftOut.Contains(c.Id);
            ImGui.PushID((int)c.Id);
            if (Ui.Checkbox(L("Include in the run"), ref include, L("Left out, the run skips this client."), search: false))
            {
                var leftOut = new HashSet<uint>(S.LeftOut);
                if (include) leftOut.Remove(c.Id);
                else leftOut.Add(c.Id);
                S.LeftOut = leftOut;
                Config.Save();
            }
            ImGui.PopID();
        }

        if (week.Rank > 0 && state is not (State.Locked or State.NoData or State.Unknown))
        {
            if (state == State.QuestFirst && GatingQuest(week) is { } gate)
                Ui.Wrapped(L($"Do the story quest \"{gate.Name}\" first: until it's done, {c.Name} takes no deliveries at this level."), Palette.Warn);
            if (state == State.LevelTooLow)
                Ui.Wrapped(L($"{c.Name} takes deliveries from crafters and gatherers at level {c.LevelUnlock} or higher."), Palette.Warn);

            ImGui.Dummy(new Vector2(0, 2 * s));
            using (Ui.F.Strong.Push()) Ui.Text(week.Maxed ? L("This week's requests") : L($"Requests at level {week.Rank}"));
            foreach (var r in week.Requests)
                if (r != null) DrawRequest(catalog, c, r);
            DrawCheck(week);
        }

        if (S.Goal != DeliveryGoal.Achievements && c.TitleGoal != null)
            Ui.Wrapped(TitleLine(week, state, !S.LeftOut.Contains(c.Id), false, showWeek: false), Palette.TextMuted);
        if (state != State.Locked) DrawAhead(catalog, week);
        else DrawUnlockAhead(catalog, week);
        ImGui.Unindent(indent);
        ImGui.Dummy(new Vector2(0, 8 * s));
    }

    private void DrawRequest(GameCatalog catalog, DeliveryClient c, DeliveryRequest r)
    {
        var s = Ui.S;
        var item = r.Item;
        var start = ImGui.GetCursorScreenPos();
        var width = Ui.CardInnerWidth - 22 * s;
        var h = 44 * s;
        var dl = ImGui.GetWindowDrawList();
        Ui.DrawItemIcon(dl, catalog.ItemIcon(item.ItemId), start + new Vector2(0, (h - 28 * s) / 2), 28 * s);
        var x = start.X + 38 * s;
        dl.AddText(new Vector2(x, start.Y + 4 * s), Palette.U32(Palette.Text), catalog.ItemName(item.ItemId));
        using (Ui.F.Small.Push())
            dl.AddText(new Vector2(x, start.Y + 24 * s), Palette.U32(Palette.TextMuted), RewardLine(r));

        // Chips on the right: what kind of request, and the bonus.
        var chips = new List<(string Text, Vector4 Color, FontAwesomeIcon Icon)> { KindChip(item) };
        if (r.Bonus) chips.Add((L("Bonus, x1.5"), Palette.Gold, FontAwesomeIcon.Star));
        var right = start.X + width;
        foreach (var chip in Enumerable.Reverse(chips))
        {
            var cw = Ui.ChipWidth(chip.Text, chip.Icon);
            right -= cw;
            ImGui.SetCursorScreenPos(new Vector2(right, start.Y + 4 * s));
            Ui.Chip(chip.Text, chip.Color, chip.Icon);
            right -= 6 * s;
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + h));
        ImGui.Dummy(new Vector2(width, 0));
    }

    /// <summary>"Collectability 55, 65 or 75. Up to 1,670 gil and 180 purple crafters' scrips (162 orange at level 100)."</summary>
    private static string RewardLine(DeliveryRequest r)
    {
        var item = r.Item;
        var text = L($"Collectability {item.Low}, {item.Mid} or {item.High}.");
        if (r.Reward is not { } pay) return text;
        var times = pay.BonusMultiplier > 0 ? pay.BonusMultiplier / 100.0 : 1.0;
        int Top(int[] values) => (int)Math.Floor(values[2] * times);
        text += L($" Up to {Top(pay.Gil):N0} gil and {Top(pay.First):N0} {ScripName(pay.FirstCurrency)}");
        if (pay.SecondCurrency != 0 && Top(pay.Second) > 0) text += L($" ({Top(pay.Second):N0} {ScripShort(pay.SecondCurrency)} at the level cap)");
        return text + ".";
    }

    private static string ScripName(byte special) => special switch
    {
        2 => L("purple crafters' scrips"),
        4 => L("purple gatherers' scrips"),
        6 => L("orange crafters' scrips"),
        7 => L("orange gatherers' scrips"),
        _ => L("scrips"),
    };

    /// <summary>The scrips' name without the word "scrips" (English); the German name stands whole.</summary>
    private static string ScripShort(byte special) => special switch
    {
        2 => L("purple crafters'"),
        4 => L("purple gatherers'"),
        6 => L("orange crafters'"),
        7 => L("orange gatherers'"),
        _ => L("scrips"),
    };

    private static (string, Vector4, FontAwesomeIcon) KindChip(DeliveryCandidate item) => item.Kind switch
    {
        DeliveryKind.Craft => (L("Crafted"), Palette.Accent, FontAwesomeIcon.Hammer),
        DeliveryKind.Gather => (L("Gathered"), Palette.SupplyColor(Supply.Gather), FontAwesomeIcon.Leaf),
        _ => (item.Spearfishing ? L("Spearfishing") : L("Fish"), Palette.SupplyColor(Supply.Fish), FontAwesomeIcon.Fish),
    };

    private static string KindWord(DeliveryKind kind) => kind switch
    {
        DeliveryKind.Craft => L("crafted"),
        DeliveryKind.Gather => L("gathered"),
        _ => L("fish"),
    };

    /// <summary>Whether the requests worked out match what the game's delivery window showed this week.</summary>
    private static void DrawCheck(ClientWeek week)
    {
        var s = Ui.S;
        ImGui.Dummy(new Vector2(0, 2 * s));
        switch (Deliver.Matches(week.Client.Id))
        {
            case true:
                Ui.Chip(L("Matches the game"), Palette.Accent, FontAwesomeIcon.Check);
                break;
            case false:
                Ui.Chip(L("Differs from the game"), Palette.Danger, FontAwesomeIcon.ExclamationTriangle);
                Ui.Wrapped(L("The client's delivery window showed other items. A bug report (Settings, General) helps fix this."), Palette.Danger);
                break;
            default:
                Ui.Wrapped(L($"Worked out from the week's data. Opening {week.Client.Name}'s delivery window in the game checks them."), Palette.TextMuted);
                break;
        }
    }

    // ------------------------------------------------------------------ what's ahead

    private void DrawAhead(GameCatalog catalog, ClientWeek week)
    {
        var s = Ui.S;
        var c = week.Client;
        ImGui.Dummy(new Vector2(0, 6 * s));
        using (Ui.F.Strong.Push()) Ui.Text(L("What's ahead"));

        if (week.Rank is > 0 and < DeliveryClient.TopLevel)
        {
            var more = week.ToNextLevel;
            Ui.Wrapped(more > 0
                ? more == 1 ? L($"{more} more delivery to level {week.Rank + 1} ({week.Satisfaction} of {week.Required} satisfaction).") : L($"{more} more deliveries to level {week.Rank + 1} ({week.Satisfaction} of {week.Required} satisfaction).")
                : L($"Level {week.Rank + 1} is next."), Palette.TextMuted);
            if (c.Level(week.Rank) is { RankUpItems.Count: > 0 } level)
            {
                Ui.Muted(L("For completing this level:"));
                ImGui.SameLine(0, 8 * s);
                Icons(catalog, level.RankUpItems.Select(i => (i.ItemId, i.Count, i.Hq)));
            }
        }
        else if (week.Maxed)
        {
            Ui.Wrapped(c.CanGlamour ? L($"Top level: the requests change every week, and bonus requests can come up. {c.Name} can be glamoured here.") : L("Top level: the requests change every week, and bonus requests can come up."), Palette.TextMuted);
        }

        // Story quests still to do, with their rewards.
        foreach (var q in c.Quests.Where(q => !Deliver.QuestDone(q.QuestId) && (week.Rank == 0 || q.Level >= week.Rank)))
        {
            Ui.Muted(L($"Story quest at level {q.Level}: \"{q.Name}\""));
            if (q.Rewards.Count > 0)
            {
                ImGui.SameLine(0, 8 * s);
                Icons(catalog, q.Rewards.Select(id => (id, 1, false)));
            }
        }

        // The two achievement series' last steps, each with a title.
        var achievements = new List<AchievementEntry>();
        if (c.Achievements.Rank != 0 && Achievement(c.Achievements.Rank + 4, L("reach the top level")) is { } top) achievements.Add(top);
        if (c.TitleGoal is { } title && Achievement(title.Id, L($"make {title.Required} deliveries")) is { } many) achievements.Add(many);
        if (achievements.Count == 0) return;
        ImGui.Dummy(new Vector2(0, 6 * s));
        Ui.AchievementList(achievements, L("Achievements"), $"delach{c.Id}");
    }

    /// <summary>A locked client: only the story quests and their rewards, as something to look forward to.</summary>
    private static void DrawUnlockAhead(GameCatalog catalog, ClientWeek week)
    {
        var s = Ui.S;
        var quests = week.Client.Quests.Where(q => q.Rewards.Count > 0).ToList();
        if (quests.Count == 0) return;
        ImGui.Dummy(new Vector2(0, 6 * s));
        using (Ui.F.Strong.Push()) Ui.Text(L("What's ahead"));
        foreach (var q in quests)
        {
            Ui.Muted(L($"Story quest at level {q.Level}: \"{q.Name}\""));
            ImGui.SameLine(0, 8 * s);
            Icons(catalog, q.Rewards.Select(id => (id, 1, false)));
        }
    }

    private static AchievementEntry? Achievement(uint id, string what)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Achievement>().GetRowOrDefault(id) is { } row
            ? new AchievementEntry(row.Name.ExtractText(), what, AchievementWatch.Done(id), row.Icon, AchievementWatch.TitleName(row.Title.RowId))
            : null;

    /// <summary>Item icons in a row, each with its name (and count) on hover.</summary>
    private static void Icons(GameCatalog catalog, IEnumerable<(uint ItemId, int Count, bool Hq)> items)
    {
        var s = Ui.S;
        var first = true;
        foreach (var (id, count, hq) in items)
        {
            if (!first) ImGui.SameLine(0, 4 * s);
            first = false;
            Ui.ItemIcon(catalog.ItemIcon(id), 22, hq);
            if (ImGui.IsItemHovered()) Ui.ShowTooltip($"{catalog.ItemName(id)}{(hq ? L(" (HQ)") : "")}{(count > 1 ? $" x{count}" : "")}");
        }
    }

    private static string Until(DateTime when)
    {
        var left = when - DateTime.Now;
        if (left <= TimeSpan.Zero) return L("a moment");
        if (left.TotalDays >= 1)
        {
            var days = (int)left.TotalDays;
            return days == 1 ? L($"{days} day {left.Hours} h") : L($"{days} days {left.Hours} h");
        }
        if (left.TotalHours >= 1) return L($"{(int)left.TotalHours} h {left.Minutes} min");
        return L($"{Math.Max(1, left.Minutes)} min");
    }
}
