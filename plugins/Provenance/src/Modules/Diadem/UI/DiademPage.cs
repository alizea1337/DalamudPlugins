using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Diadem.Data;
using Provenance.Modules.Diadem.Game;
using Provenance.Modules.Diadem.Logic;
using Provenance.Modules.Diadem.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.UI;

internal sealed class DiademPage(CoreContext core, DiademModule module) : Page(core), ICompactView
{
    private string? startProblem;
    private static string[] Goals => [L("Gather"), L("Shopping list"), L("Kupo of Fortune"), L("Skyward score")];
    private static string[] Sides => [L("Choose in game"), L("Left stamp"), L("Right stamp")];
    private List<DropdownItem>? targetOptions, shopOptions, recipeOptions;
    private IReadOnlyList<DiademTarget> shownTargets = [];
    private IReadOnlyList<RestorationWare> shownWares = [];
    private IReadOnlyList<RestorationSupply> shownSupplies = [];
    private DiademSettings Settings => Config.Diadem;
    private DiademRun Run => module.Run;

    public override string Title => "The Diadem";
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Cloud;
    public override (Vector4 Color, bool Pulse)? Live => Run.Active ? (Palette.Accent, true) : null;
    public override (string Text, Vector4 Color)? Status => Run.Status.Length == 0 ? null : (Run.Status, Run.Problem ? Palette.Warn : Palette.TextMuted);
    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            if (Run.Active) yield return new(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop,
                () => Services.Framework.RunOnFrameworkThread(() => Run.Stop()));
            else yield return new(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play, () => Services.Framework.RunOnFrameworkThread(() =>
            {
                startProblem = Run.Start();
                if (startProblem != null) Services.Chat.PrintError("[Provenance] " + startProblem);
            }), Enabled: !Context.Activities.AnyActive && Plans.Catalog != null,
                Tooltip: Context.Activities.AnyActive ? L("Stop the current expedition first.")
                    : Plans.Catalog == null ? L("Wait for the game data to load.") : Settings.Goal switch
                    {
                        DiademGoal.Gather => L("Starts the gather expedition."),
                        DiademGoal.Shopping => L("Starts the shopping list expedition."),
                        DiademGoal.Skyward => L("Raises each ticked class's skyward score. May buy ingredients within your gil limit.") + " " + VoucherHint,
                        _ => L("Starts the kupo of fortune expedition."),
                    });
        }
    }

    public override void Draw()
    {
        var s = Ui.S;
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * s);
        Ui.Heading(L("The Diadem"), L("Gathers on the Diadem, takes full batches to inspection, spends Skybuilders' Scrips from your shopping list and plays Kupo of Fortune."));
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (!Ui.Collecting)
        {
            OtherPluginsNotice.Draw(Context, width);
            if (!Run.Active && startProblem != null)
            {
                Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
                ImGui.SameLine(0, 8 * s);
                Ui.Wrapped(L($"Can't start: {startProblem}"), Palette.Warn, width);
                ImGui.Dummy(new Vector2(0, 2 * s));
            }
            if (Run.Status.Length != 0) DrawRun(width);
        }
        DrawGoal(width);
        if (Ui.Collecting)
        {
            Ui.Found(L("Gathering target"), L("Ordinary, clouded and umbral gathering points and fishing holes"));
            Ui.Found(L("Shopping list"), L("Skybuilders' Scrips and Enie"));
            Ui.Found(L("Kupo of Fortune"), L("Potkin, vouchers and left or right stamp"));
            using (Ui.Reveal(Settings.Goal == DiademGoal.Skyward, new(L("Expedition goal"))))
            {
                Ui.Found(L("Score to stop at"), L("Skyward score"));
                DrawScoreCards(width);
            }
            return;
        }
        if (Plans.Catalog is not { } catalog) { Ui.Wrapped(L("Reading the expedition data…"), Palette.TextMuted, width); return; }
        if (Settings.Goal == DiademGoal.Skyward) DrawSkyward(catalog, width);
        else if (Settings.Goal == DiademGoal.Fortune) DrawFortune(catalog, width);
        else
        {
            DrawTargets(catalog, width);
            if (Settings.Goal == DiademGoal.Shopping) DrawShopping(catalog, width);
        }
    }

    // ------------------------------------------------------------------ under way

    private void DrawRun(float width)
    {
        var s = Ui.S;
        var catalog = Plans.Catalog;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(Run.Active ? L("Under way") : L("Last expedition"));
        ImGui.Dummy(new Vector2(0, 2 * s));
        var dl = ImGui.GetWindowDrawList();
        var start = ImGui.GetCursorScreenPos();
        var d = 40 * s;
        if (Run.Target is { } target && catalog != null) Ui.DrawItemIcon(dl, catalog.ItemIcon(target.ItemId), start, d);
        else
        {
            dl.AddRectFilled(start, start + new Vector2(d, d), Palette.U32(Palette.Raised), 10 * s);
            using (Ui.F.Icon.Push())
            {
                var gs = ImGui.CalcTextSize(Icon.ToIconString());
                dl.AddText(start + (new Vector2(d, d) - gs) / 2, Palette.U32(Palette.Accent), Icon.ToIconString());
            }
        }
        var room = Ui.CardInnerWidth - d - 12 * s;
        var title = Run.Target is { } t ? t.Name : Run.Active ? Run.ActivityName : L("The Diadem");
        using (Ui.F.Strong.Push()) dl.AddText(start + new Vector2(d + 12 * s, 2 * s), Palette.U32(Palette.Text), Ui.Fit(title, room));
        dl.AddText(start + new Vector2(d + 12 * s, 2 * s + ImGui.GetTextLineHeight() + 3 * s), Palette.U32(Run.Problem ? Palette.Warn : Palette.TextMuted), Ui.Fit(Run.Status, room));
        ImGui.Dummy(new Vector2(Ui.CardInnerWidth, d));
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (Run.Active) { Ui.Chip(Run.ActivityName, Palette.Accent, FontAwesomeIcon.Cloud); if (module.Scrips != null) ImGui.SameLine(0, 6 * s); }
        if (module.Scrips is { } held) Ui.Chip(L($"{held:N0} Skybuilders' Scrips"), Palette.SupplyColor(Core.Logic.Planning.Supply.Exchange), FontAwesomeIcon.Coins);
        if (Run.Active && Run.Target != null && Run.GoalCount > 0) { ImGui.SameLine(0, 6 * s); Ui.Chip(L($"{Run.GoalCount:N0} to gather"), Palette.TextMuted); }
        foreach (var (job, reason) in Run.Skipped)
            Ui.Wrapped(L($"Skipped {JobNames.Of(job)}. {reason}"), Palette.Warn);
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

    // ------------------------------------------------------------------ goal

    private void DrawGoal(float width)
    {
        var s = Ui.S;
        var goal = (int)Settings.Goal;
        Ui.BeginCard(width: width);
        using (Ui.Setting(L("Expedition goal"), string.Join(", ", Goals)))
        {
            using (Ui.F.Strong.Push()) Ui.Text(L("Expedition goal"));
            ImGui.BeginDisabled(Run.Active);
            var labels = Goals;
            float needed;
            using (Ui.F.Strong.Push()) needed = labels.Sum(label => ImGui.CalcTextSize(label).X + 28 * s) + 8 * s;
            if (needed <= Ui.CardInnerWidth)
                Ui.Segmented("##diademgoal", labels, ref goal);
            else
            {
                Ui.DropdownField("##diademgoals", labels[Math.Clamp(goal, 0, labels.Length - 1)], L("Expedition goal"), Ui.CardInnerWidth);
                var pick = Ui.DropdownList("##diademgoals", labels.Select(label => new DropdownItem(label)).ToArray(), goal, "", Ui.CardInnerWidth);
                if (pick >= 0) goal = pick;
            }
            if (!Run.Active && goal != (int)Settings.Goal) { Settings.Goal = (DiademGoal)goal; Config.Save(); }
            ImGui.EndDisabled();
            if (Run.Active) Ui.Tooltip(Run.BusyMessage);
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.Wrapped(Settings.Goal switch
            {
                DiademGoal.Gather => L("Gathers the material you pick until you have the amount you set, with full batches taken to Flotpassant for inspection if you like."),
                DiademGoal.Shopping => L("Buys your shopping list from Enie. When scrips run short, it gathers a paying material and has it inspected for more."),
                DiademGoal.Skyward => L("Takes full batches to Flotpassant or crafts deliveries for Potkin. Chooses the best estimated score per hour and checks the score after each hand-in."),
                _ => L("Crafts eligible deliveries for Potkin, collects the stamps and plays Lizbeth's Kupo of Fortune with the cards they earn."),
            }, Palette.TextMuted);
        }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ Skyward score

    private void DrawSkyward(GameCatalog catalog, float width)
    {
        Run.Scores.Show();
        var tiers = catalog.Part<RestorationSupplies>().Tiers;
        var s = Ui.S;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Score to stop at"));
        var target = Settings.SkywardTarget;
        var maximum = tiers.Values.Select(t => t.Third).DefaultIfEmpty(Math.Max(1, target)).Min();
        ImGui.BeginDisabled(Run.Active);
        if (Ui.Stepper("##skywardtarget", ref target, 1, Math.Max(maximum, target), 230, 10000) && !Run.Active)
        {
            Settings.SkywardTarget = target = Math.Clamp(target, 1, maximum);
            Config.Save();
        }
        ImGui.EndDisabled();
        if (Run.Active) Ui.Tooltip(Run.BusyMessage);
        Ui.Found(L("Score to stop at"), L("Skyward score"));
        Ui.Wrapped(tiers.Count == 0 ? SkywardTiers.Unreadable :
            L($"Tick the classes to work on in order. If a class can't continue, you'll see why it was skipped. Scores show up to {maximum:N0} points."), Palette.TextMuted);
        ImGui.Dummy(new(0, 4 * s));
        var topTier = L("Tier III");
        var reasons = new Dictionary<uint, string?>();
        DrawSkywardChips(ClassJobs.Crafters);
        DrawSkywardChips(ClassJobs.Gatherers);
        ImGui.Dummy(new(0, 4 * s));
        foreach (var job in Settings.SkywardClasses.Distinct().ToArray())
        {
            if (!reasons.TryGetValue(job, out var reason)) continue;
            if (reason != null)
            {
                // Ticked but can't be worked now: say why in the open, not only on the chip.
                Ui.ListRow(new RowLead(Job: job, Dim: true), JobNames.Of(job), reason, new RowChip(L("Locked"), Palette.TextMuted, FontAwesomeIcon.Lock), done: true);
                continue;
            }
            var reading = Run.Scores.For(job);
            tiers.TryGetValue(job, out var tier);
            var current = reading?.Score is { } value ? value >= tier?.Third ? L($"{value:N0}+") : L($"{value:N0}") : "—";
            var achievement = tier?.Tier(target) switch
            {
                3 => topTier, 2 => L("Tier II"), 1 => L("Tier I"), 0 => L("Below tier I"), _ => "—",
            };
            var skipped = Run.Skipped.TryGetValue(job, out var why) ? why : null;
            Ui.ListRow(new RowLead(Job: job), JobNames.Of(job), skipped ?? L($"At {target:N0}: {achievement}"),
                skipped != null ? new RowChip(L("Skipped"), Palette.Warn, FontAwesomeIcon.ExclamationTriangle) : null,
                L($"{current} / {target:N0}"), detailColor: skipped != null ? Palette.Warn : null);
            ImGui.Indent(44 * s);
            Ui.Bar($"##skywardbar{job}", reading?.Score is { } score ? MathF.Min(1f, (float)score / Math.Max(1, target)) : 0f,
                Palette.ClassJobColor(job), Ui.RemainingWidth());
            if (skipped == null && reading?.Score is { } have && CachedEstimate(catalog, job, reading.Level, target - have) is { } estimate)
                Ui.Wrapped(estimate, Palette.TextMuted);
            if (ClassJobs.IsCrafter(job) && reading != null) DrawDeliveries(catalog, job, reading.Level);
            ImGui.Unindent(44 * s);
            ImGui.Dummy(new(0, 2 * s));
        }

        void DrawSkywardChips(uint[] jobs)
        {
            var gap = 8 * s;
            var left = ImGui.GetCursorScreenPos().X;
            var right = left + Ui.CardInnerWidth;
            var x = left;
            for (var i = 0; i < jobs.Length; i++)
            {
                var job = jobs[i];
                var name = JobNames.Of(job);
                var reading = Run.Scores.For(job);
                var reason = reading == null ? L("Reading class level…") : SkywardPlan.LockedReason(reading.Level);
                if (!tiers.ContainsKey(job)) reason = SkywardTiers.Unreadable;
                reasons[job] = reason;
                var on = Settings.SkywardClasses.Contains(job);
                var w = Ui.ToggleChipWidth(name, job);
                if (i > 0 && x + gap + w <= right) { ImGui.SameLine(0, gap); x += gap; }
                else x = left;
                x += w;
                ImGui.BeginDisabled(Run.Active || reason != null);
                if (Ui.ToggleChip("##skyward" + job, name, reason == null ? Palette.ClassJobColor(job) : Palette.TextMuted, on && reason == null, job))
                {
                    if (on) Settings.SkywardClasses.RemoveAll(j => j == job);
                    else Settings.SkywardClasses.Add(job);
                    Config.Save();
                }
                ImGui.EndDisabled();
                if (reason != null || Run.Active) Ui.Tooltip(reason ?? Run.BusyMessage);
            }
        }
        Ui.Wrapped(L("Scores are checked for ticked classes. A dash means no score has been read yet. Close the Achievements window to allow checks."), Palette.TextMuted);
        Ui.EndCard();
        DrawScoreCards(width);
    }

    private readonly HashSet<uint> openDeliveries = [];

    // The deliveries a crafter may make for score, folded under its row: all ticked until the player unticks one.
    private void DrawDeliveries(GameCatalog catalog, uint job, int level)
    {
        var eligible = SkywardPlan.Deliveries(catalog.Part<RestorationSupplies>().Rows, job, level, []);
        if (eligible.Count < 2) return;
        var ids = eligible.Select(r => r.RecipeId).ToArray();
        var chosen = SkywardPlan.Deliveries(eligible, job, level, Settings.SkywardDeliveries).Select(r => r.RecipeId).ToHashSet();
        ImGui.PushID($"deliveries{job}");
        var open = openDeliveries.Contains(job);
        var label = chosen.Count == ids.Length ? L($"Deliveries: all {ids.Length}") : L($"Deliveries: {chosen.Count} of {ids.Length}");
        if (Ui.LinkButton(label, Palette.TextMuted, open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight,
                L("Choose which deliveries this class crafts."), "##fold") && !openDeliveries.Remove(job))
            openDeliveries.Add(job);
        if (open)
        {
            foreach (var row in eligible)
            {
                var on = chosen.Contains(row.RecipeId);
                if (Ui.Checkbox(row.Name, ref on, L($"{row.HighPoints:N0} points at the top collectability"), enabled: !Run.Active, search: false)
                    && !Run.Active && SkywardPlan.Toggle(Settings.SkywardDeliveries, ids, row.RecipeId))
                {
                    Config.Save();
                    previews.Clear();
                    estimates.Clear();
                }
                if (Run.Active) Ui.Tooltip(Run.BusyMessage);
                else if (on && chosen.Count == 1) Ui.Tooltip(L("Keep at least one delivery ticked."));
            }
            Ui.Wrapped(L("The run crafts the best ticked delivery and adds other ticked ones to the same Diadem visit when they fit."), Palette.TextMuted);
        }
        ImGui.PopID();
    }

    private readonly Dictionary<(uint Job, int Level), object?> previews = new();
    private readonly Dictionary<uint, (object Key, string? Text)> estimates = new();

    // Rebuilt only when something it shows changes, not every frame.
    private string? CachedEstimate(GameCatalog catalog, uint job, int level, int shortfall)
    {
        var running = Run.ScoreJob == job;
        object key = (catalog, level, shortfall, Provenance.Core.Logic.Text.Loc.Current, running ? Run.ScoreRecipe : 0, running ? Run.Target?.ItemId : null,
            running ? Run.GoalCount : 0, running ? Run.BatchPlan : null);
        if (estimates.TryGetValue(job, out var cached) && Equals(cached.Key, key)) return cached.Text;
        var text = SkywardEstimate(catalog, job, level, shortfall);
        estimates[job] = (key, text);
        return text;
    }
    private GameCatalog? previewCatalog;

    // The preview picks don't change while the catalogue and the class level stay the same.
    private T? Preview<T>(GameCatalog catalog, uint job, int level, Func<T?> pick) where T : class
    {
        if (previewCatalog != catalog) { previews.Clear(); previewCatalog = catalog; }
        if (!previews.TryGetValue((job, level), out var found)) previews[(job, level)] = found = pick();
        return found as T;
    }

    // What the class makes or gathers next and roughly how many reach the target. During a run, what the run chose.
    private string? SkywardEstimate(GameCatalog catalog, uint job, int level, int shortfall)
    {
        if (shortfall <= 0) return null;
        var running = Run.ScoreJob == job;
        if (ClassJobs.IsCrafter(job))
        {
            var rows = catalog.Part<RestorationSupplies>().Rows;
            var supply = running && Run.ScoreRecipe != 0 ? rows.FirstOrDefault(r => r.RecipeId == Run.ScoreRecipe && r.JobId == job) : null;
            supply ??= Preview(catalog, job, level, () => SkywardPlan.PreviewSupply(rows, job, level, Settings.SkywardDeliveries));
            if (supply == null || supply.HighPoints <= 0) return null;
            var count = SkywardPlan.ItemsToTarget(shortfall, supply.HighPoints);
            var text = L($"Estimate: about {count:N0} × {supply.Name}, {supply.HighPoints:N0} points each");
            if (!running || Run.BatchPlan.Count == 0) return text;
            var made = string.Join(", ", Run.BatchPlan.Select(p => (p.Crafts, rows.FirstOrDefault(r => r.RecipeId == p.Recipe)?.Name))
                .Where(p => p.Name != null).Select(p => p.Crafts + " × " + p.Name));
            return made.Length == 0 ? text : text + "\n" + L($"This Diadem visit gathers for {made}.");
        }
        var item = running && Run.Target is { } gathering && gathering.Job == job ? gathering : null;
        var trip = item != null ? Run.GoalCount : 0;
        item ??= Preview(catalog, job, level, () => SkywardPlan.PreviewTarget(catalog.Part<DiademResources>().Targets, job, level,
            DiademInspection.PointsFor, DiademInspection.BatchFor));
        if (item == null) return null;
        int points = DiademInspection.PointsFor(item.ItemId), batch = DiademInspection.BatchFor(item.ItemId);
        if (points <= 0 || batch <= 0) return null;
        var items = SkywardPlan.ItemsToTarget(shortfall, points) * batch;
        var line = L($"Estimate: about {items:N0} × {item.Name}, {points:N0} points for each {batch:N0}");
        return trip > 0 ? line + "\n" + L($"{trip:N0} to gather") : line;
    }

    private string VoucherHint => Settings.PlaySkywardCards
        ? L("Plays each new voucher and all ten at the cap, including vouchers you already hold.")
        : L("Plays vouchers only at the cap of ten, including vouchers you already hold.");

    private void DrawScoreCards(float width)
    {
        Ui.BeginCard(width: width);
        ImGui.BeginDisabled(Run.Active);
        var play = Settings.PlaySkywardCards;
        if (Ui.Checkbox(L("Play Kupo of Fortune"), ref play, VoucherHint))
        { Settings.PlaySkywardCards = play; Config.Save(); }
        if (Run.Active) Ui.Tooltip(Run.BusyMessage);
        var side = Settings.SkywardStamp == FortuneStamp.Left ? 0 : 1;
        if (Ui.Segmented("##skywardstamp", [L("Left stamp"), L("Right stamp")], ref side))
        { Settings.SkywardStamp = side == 0 ? FortuneStamp.Left : FortuneStamp.Right; Config.Save(); }
        if (Run.Active) Ui.Tooltip(Run.BusyMessage);
        Ui.Found(L("Which stamp to scratch"), L("Skyward score"));
        ImGui.EndDisabled();
        Ui.Wrapped(L("The left stamp offers second to fourth prize. The right stamp can win first prize or fifth prize."), Palette.TextMuted);
        Ui.Wrapped(L("Bring bait for Fisher. Crafting can buy ingredients within your gil limit. Spend Skybuilders' Scrips to leave room for rewards."), Palette.TextMuted);
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ gathering

    private void DrawTargets(GameCatalog catalog, float width)
    {
        var s = Ui.S;
        var shop = Settings.Goal == DiademGoal.Shopping;
        var targets = DiademGatherer.Targets(catalog);
        var selected = targets.FirstOrDefault(t => t.ItemId == Settings.GatherItem);
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(shop ? L("Earning scrips") : L("What to gather"));
        if (shop) Ui.Wrapped(L("When scrips run short, the run gathers this material and takes full inspection batches to Flotpassant."), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 2 * s));
        ImGui.BeginDisabled(Run.Active);
        if (Ui.DropdownField("##diademtarget", selected?.Name, shop ? L("Pick a paying material automatically") : L("Choose a material"), Ui.CardInnerWidth, FontAwesomeIcon.Search))
        {
            shownTargets = targets.OrderBy(t => t.Job).ThenBy(t => t.Level).ThenBy(t => t.Name).ToArray();
            targetOptions = shownTargets.Select(t => new DropdownItem(t.Name, L($"{ClassJobs.Abbreviation(t.Job)} Lv. {t.Level}"),
                Sub: t.Weather == 0 ? null : L("Only during its umbral weather"), GameIcon: catalog.ItemIcon(t.ItemId), Job: t.Job,
                Keywords: ClassJobs.Abbreviation(t.Job))).ToList();
        }
        var pick = Ui.DropdownList("##diademtarget", targetOptions, -1, L("No gathering targets available."), Ui.CardInnerWidth);
        if (pick >= 0) { Settings.GatherItem = shownTargets[pick].ItemId; Config.Save(); }
        if (shop)
        {
            if (selected != null && Ui.LinkButton(L("Pick the material automatically"), Palette.Accent, FontAwesomeIcon.Undo)) { Settings.GatherItem = 0; Config.Save(); }
        }
        else
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            var count = Settings.GatherCount;
            using (Ui.Setting(L("Items to gather"), L("How many of the material to gather")))
            {
                // Label above the field, as on the other pages: a longer translation can't run into it.
                Ui.Wrapped(L("Items to gather"), Palette.Text);
                if (Ui.Stepper("##diademcount", ref count, 1, 9999, 180)) { Settings.GatherCount = count; Config.Save(); }
            }
            ImGui.Dummy(new Vector2(0, 6 * s));
            var inspect = Settings.InspectAfterGathering;
            if (Ui.Checkbox(L("Return for inspection"), ref inspect, L("Take full batches of the material to Flotpassant.")))
            { Settings.InspectAfterGathering = inspect; Config.Save(); }
        }
        if (selected == null || selected.Job is 16 or 17)
        {
            var auger = Settings.UseAuger;
            if (Ui.Checkbox(L("Use the Aetheromatic Auger"), ref auger, L("At level 80, use a charge between nodes when a nearby Diadem creature can drop the material.")))
            { Settings.UseAuger = auger; Config.Save(); }
        }
        ImGui.EndDisabled();
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ shopping

    private void DrawShopping(GameCatalog catalog, float width)
    {
        var s = Ui.S;
        var wares = catalog.Part<RestorationShop>().Wares;
        var known = module.Scrips;
        var balance = known ?? 0;
        if (Settings.PendingPurchase is { } pending)
        {
            Ui.BeginCard(Palette.WithAlpha(Palette.Warn, 0.07f), width: width);
            Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
            ImGui.SameLine(0, 8 * s);
            using (Ui.F.Strong.Push()) Ui.Text(L("A purchase is waiting for its receipt"), Palette.Warn);
            Ui.Wrapped(L($"The exchange for {catalog.ItemName(pending.Item)} wasn't confirmed. Check your bags and scrips before buying again."), Palette.Text);
            if (module.CurrentCharacter != Settings.PurchaseOwner)
                Ui.Wrapped(L("Log in with the character who bought it to check the receipt."), Palette.TextMuted);
            else if (!Run.Active && Ui.LinkButton(L("I have checked the exchange"), Palette.Accent, FontAwesomeIcon.Check))
                Services.Framework.RunOnFrameworkThread(() =>
                {
                    if (Settings.PendingPurchase != pending || !Services.PlayerState.IsLoaded || Settings.PurchaseOwner != Services.PlayerState.ContentId) return;
                    Run.ReviewPurchase();
                });
            Ui.EndCard();
        }

        Ui.BeginCard(width: width);
        var head = ImGui.GetCursorScreenPos();
        using (Ui.F.Strong.Push()) Ui.Text(L("Shopping list"));
        var balanceText = known == null ? L("Scrips not read yet") : L($"{balance:N0} scrips");
        var bw = Ui.ChipWidth(balanceText, FontAwesomeIcon.Coins);
        var after = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(head.X + Ui.CardInnerWidth - bw, head.Y));
        Ui.Chip(balanceText, Palette.SupplyColor(Core.Logic.Planning.Supply.Exchange), FontAwesomeIcon.Coins);
        ImGui.SetCursorScreenPos(after);
        ImGui.Dummy(new Vector2(0, 2 * s));

        var locked = Run.Active || Settings.PendingPurchase != null;
        RestorationWish? remove = null;
        var dl = ImGui.GetWindowDrawList();
        var inner = Ui.CardInnerWidth;
        var total = 0;
        var d = 30 * s;
        var rowH = 44 * s;
        foreach (var wish in Settings.Shopping)
        {
            var ware = wares.FirstOrDefault(x => x.Offer.ItemId == wish.ItemId);
            var at = ImGui.GetCursorScreenPos();
            var mid = at.Y + rowH / 2;
            if (ware != null) Ui.DrawItemIcon(dl, ware.Icon, new Vector2(at.X, mid - d / 2), d);
            var cost = ware == null ? 0 : (int)Math.Ceiling(wish.Count / (double)Math.Max(1, ware.Offer.Units)) * ware.Offer.Cost;
            total += cost;
            var stepperW = 130f;
            var rightW = (stepperW + 8 + 30) * s;
            var room = inner - d - 12 * s - rightW - 12 * s;
            var lh = ImGui.GetTextLineHeight();
            using (Ui.F.Strong.Push())
                dl.AddText(new Vector2(at.X + d + 12 * s, mid - lh), Palette.U32(Palette.Text), Ui.Fit(ware?.Name ?? catalog.ItemName(wish.ItemId), room));
            using (Ui.F.Small.Push())
                dl.AddText(new Vector2(at.X + d + 12 * s, mid + 1 * s), Palette.U32(Palette.TextMuted),
                    Ui.Fit(ware == null ? L("No longer in Enie's stock") : L($"{cost:N0} scrips · {ware.Offer.Cost:N0} for {ware.Offer.Units}"), room));
            ImGui.BeginDisabled(locked);
            ImGui.SetCursorScreenPos(new Vector2(at.X + inner - rightW, mid - 17 * s));
            var count = wish.Count;
            if (Ui.Stepper($"##diademqty{wish.ItemId}", ref count, 1, 999, stepperW)) { wish.Count = count; Config.Save(); }
            ImGui.SetCursorScreenPos(new Vector2(at.X + inner - 30 * s, mid - 15 * s));
            if (Ui.IconButton($"##diademremove{wish.ItemId}", FontAwesomeIcon.TrashAlt, L("Remove from the list"), Ui.Kind.Danger)) remove = wish;
            ImGui.EndDisabled();
            ImGui.SetCursorScreenPos(new Vector2(at.X, at.Y + rowH));
        }
        ImGui.Dummy(new Vector2(inner, 0));
        if (remove != null) { Settings.Shopping.Remove(remove); Config.Save(); }
        if (Settings.Shopping.Count == 0) Ui.Wrapped(L("Nothing on the list yet. Add what you want from Enie below."), Palette.TextMuted);
        else if (known != null)
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            var shortBy = total - balance;
            var summary = shortBy > 0 ? L($"{total:N0} scrips in all, {shortBy:N0} more to earn") : L($"{total:N0} scrips in all, covered by what you have");
            using (Ui.F.Small.Push()) Ui.Text(summary, shortBy > 0 ? Palette.Text : Palette.Accent);
            Ui.Bar("##diademcover", total == 0 ? 1f : Math.Clamp(balance / (float)total, 0f, 1f), shortBy > 0 ? Palette.SupplyColor(Core.Logic.Planning.Supply.Exchange) : Palette.Accent, inner);
        }
        ImGui.Dummy(new Vector2(0, 4 * s));
        ImGui.BeginDisabled(locked);
        if (Ui.DropdownField("##diademwares", null, L("Add an item from Enie"), inner, FontAwesomeIcon.Plus))
        {
            shownWares = wares;
            shopOptions = wares.Select(w => new DropdownItem(w.Name, L($"{w.Offer.Cost:N0} scrips"), GameIcon: w.Icon,
                Badge: Settings.Shopping.Any(x => x.ItemId == w.Offer.ItemId) ? L("on the list") : null)).ToList();
        }
        var pick = Ui.DropdownList("##diademwares", shopOptions, -1, L("Enie's stock is unavailable."), inner);
        if (pick >= 0)
        {
            var ware = shownWares[pick];
            var existing = Settings.Shopping.FirstOrDefault(w => w.ItemId == ware.Offer.ItemId);
            if (existing == null) Settings.Shopping.Add(new() { ItemId = ware.Offer.ItemId, Count = 1 });
            else existing.Count = Math.Min(999, existing.Count + 1);
            Config.Save();
        }
        ImGui.EndDisabled();
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ Kupo of Fortune

    private void DrawFortune(GameCatalog catalog, float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Kupo of Fortune"));
        Ui.Wrapped(L("Five stamps from eligible crafted deliveries to Potkin earn a card for Lizbeth."), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 4 * s));
        ImGui.BeginDisabled(Run.Active);
        using (Ui.Setting(L("Stamp"), string.Join(", ", Sides)))
        {
            using (Ui.F.Strong.Push()) Ui.Text(L("Which stamp to scratch"));
            var side = (int)Settings.Stamp;
            if (Ui.Segmented("##kupostamp", Sides, ref side, MathF.Min(Ui.CardInnerWidth, 470 * s)))
            { Settings.Stamp = (FortuneStamp)side; Config.Save(); }
            Ui.Wrapped(L("The left stamp offers second to fourth prize. The right stamp can win first prize or fifth prize."), Palette.TextMuted);
        }
        ImGui.Dummy(new Vector2(0, 6 * s));
        using (Ui.F.Strong.Push()) Ui.Text(L("Delivery to craft"));
        var rows = catalog.Part<RestorationSupplies>().Rows;
        var picked = rows.FirstOrDefault(r => r.RecipeId == Settings.FortuneRecipe);
        if (Ui.DropdownField("##kuporecipe", picked?.Name, L("Use the vouchers you already have"), Ui.CardInnerWidth, FontAwesomeIcon.TicketAlt))
        {
            shownSupplies = rows.OrderBy(r => r.JobId).ThenBy(r => r.Level).ToArray();
            recipeOptions = shownSupplies.Select(r => new DropdownItem(r.Name, L($"{ClassJobs.Abbreviation(r.JobId)} Lv. {r.Level}"),
                GameIcon: catalog.ItemIcon(r.ItemId), Job: r.JobId, Keywords: ClassJobs.Abbreviation(r.JobId))).ToList();
        }
        var pick = Ui.DropdownList("##kuporecipe", recipeOptions, -1, L("No stamp-eligible recipes available."), Ui.CardInnerWidth);
        if (pick >= 0) { Settings.FortuneRecipe = shownSupplies[pick].RecipeId; Config.Save(); }
        if (picked != null && Ui.LinkButton(L("Use existing vouchers only"), Palette.Accent, FontAwesomeIcon.Undo)) { Settings.FortuneRecipe = 0; Config.Save(); }
        ImGui.EndDisabled();
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ compact card

    Page? ICompactView.Home => this;
    CompactClaim ICompactView.Claim => new(Run.Active, false, DiademRun.Key, false);
    CompactState ICompactView.State => new(Run.Problem ? Palette.Warn : Palette.Accent, Run.Active ? Run.ActivityName : L("The Diadem"), Run.Status, null,
        module.Scrips is { } scrips ? L($"{scrips:N0} Skybuilders' Scrips") : "");
    IReadOnlyList<FooterAction> ICompactView.Actions => Actions.ToArray();

    /// <summary>The material gathered (or the goal), the shopping list still to buy, and the run's log.</summary>
    CompactDetails ICompactView.Details
    {
        get
        {
            if (!Run.Active) return CompactDetails.Empty with { Glyph = Icon };
            var catalog = Plans.Catalog;
            var log = RunFeed.Latest(Run.Lines);
            CompactNow? current = Run.Target is { } t
                ? new(t.Name, Run.Status, catalog?.ItemIcon(t.ItemId) ?? 0, catalog == null ? t.Job : 0)
                : new(Run.ActivityName, Run.Status);
            IReadOnlyList<CompactStep> next = [];
            if (Settings.Goal == DiademGoal.Shopping && catalog != null)
            {
                var wares = catalog.Part<RestorationShop>().Wares;
                next = CompactText.First(Settings.Shopping.Select(w =>
                {
                    var ware = wares.FirstOrDefault(x => x.Offer.ItemId == w.ItemId);
                    return new CompactStep(ware?.Name ?? catalog.ItemName(w.ItemId), L($"{w.Count} to buy"), ware?.Icon ?? 0);
                }), RunFeed.NextSteps);
            }
            return new(Icon, current, next, log, CompactText.Timing(null, Run.Elapsed));
        }
    }
}
