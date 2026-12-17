using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Appearance;
using Provenance.Core.Logic.Character;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Relics.Data;
using Provenance.Modules.Relics.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.UI;

internal sealed class RelicsPage(CoreContext core, RelicObserver observer, RelicsModule module) : Page(core)
{
    private int achievementLine;
    private static readonly uint[] Jobs = [.. ClassJobs.Crafters, .. ClassJobs.Gatherers];
    private RelicSettings Settings => Config.Relics;
    private (ulong Character, RelicRoute Route, RelicStatus? Review, string Text)? consent;
    private int retries = 2;
    private long forgetUntil;
    private RelicPurchaseReview? armedReview;
    private bool storageConfirmed;
    private GameCatalog? drawn;
    private double? opened;

    public override string Title => L("Relics");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Tools;

    public override void Draw()
    {
        var catalog = Plans.Catalog;
        if (!Ui.Collecting) drawn = catalog;
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S);
        if (catalog != null && catalog.FindPart<RelicCatalogues>() == null)
        {
            if (!Ui.Collecting)
            {
                Ui.Heading(Title, L("The relic data couldn’t be read after a game update. Only the Relics page is unavailable."));
                if (module.Run.ForgetBlocker != null) DrawRun(width, catalog);
            }
            return;
        }
        Ui.Heading(Title, L("Tick classes in the order you want to work on them. Set how many stages to complete across all classes in one run."));
        if (!Ui.Collecting) DrawRun(width, catalog);
        Ui.BeginCard(width: width);
        if (!Ui.Collecting)
        {
            DrawLine();
            ImGui.Dummy(new Vector2(0, 4 * Ui.S));
            DrawClasses();
        }
        Ui.EndCard();

        if (!Ui.Collecting)
        {
            if (catalog?.Part<RelicCatalogues>().Failure(module.Run.Series) is { } failure)
                Ui.Wrapped(L($"Level {RelicTrack.For(module.Run.Series).Level} tools are unavailable. {failure} Run /prov selfcheck for details."), Palette.Warn, width);
            else if (Jobs.Any(j => Settings.Classes.Contains(j) && (module.Run.Series != RelicSeries.Resplendent || j < 16)))
                DrawProgress(width, catalog);
            ImGui.Dummy(new Vector2(0, 4 * Ui.S));
        }

        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Settings"));
        var exchange = Settings.AllowExchange;
        if (Ui.Checkbox(L("Let Provenance exchange relic tools"), ref exchange,
            L("Exchanges are permanent. Review the tools, materials and costs before you start.")))
        {
            Settings.AllowExchange = exchange;
            observer.SelectionChanged();
            Config.Save();
        }
        using (var enabled = Ui.Reveal(exchange, Ui.Last))
            if (enabled) DrawProductionSettings();
        if (module.Run.Series == RelicSeries.Lucis)
        {
            var allow = Settings.AllowLucisBuyBack;
            if (Ui.Checkbox(L("Buy back starting and Lucis tools"), ref allow,
                L("With exchanges on, Provenance can spend 1,000 gil per tool within your gil limit. It can buy an eligible Lucis tool directly from the Calamity Salvager and skip the upgrades.")))
            {
                Settings.AllowLucisBuyBack = allow;
                observer.SelectionChanged();
                Config.Save();
            }
        }
        else
        {
            var allow = Settings.AllowBuyBack;
            if (Ui.Checkbox(L("Allow buy-back"), ref allow,
                L("Buy-back isn’t available for these tools. This only saves your preference.")))
            {
                Settings.AllowBuyBack = allow;
                Config.Save();
            }
        }
        Ui.EndCard();
        if (!Ui.Collecting && catalog != null) DrawAchievements(width, catalog);
    }

    private void DrawAchievements(float width, GameCatalog catalog)
    {
        Ui.BeginCard(width: width);
        var tracker = module.Achievements;
        using (Ui.F.Strong.Push()) Ui.Text(L("Achievement tools"));
        Ui.Checkbox(L("Show achievement progress"), ref tracker.Showing,
            L("Read only. You earn the achievements and claim the tools yourself."), search: false);
        if (tracker.Showing)
        {
            string[] lines = [L("Luminary"), L("Blessed Keep"), L("Blessed King"), L("Resplendent gatherers")];
            ImGui.SetNextItemWidth(Ui.CardInnerWidth);
            ImGui.Combo("##achievementline", ref achievementLine, lines, lines.Length);
            Ui.Wrapped(L("To check a reward, view its entry in Achievements. Close that window to let the counters update. A dash means the game hasn’t supplied a count."));
            if (Context.Activities.AnyActive) Ui.Wrapped(L("Progress checks resume when the run ends."));
            else if (tracker.Rows.Length == 0) Ui.Wrapped(L("Open Achievements to load your progress."));
            foreach (var row in tracker.Rows)
            {
                if ((int)row.Goal.Line != achievementLine) continue;
                ImGui.Dummy(new Vector2(0, 5 * Ui.S));
                using (Ui.F.Strong.Push()) Ui.Wrapped($"{SettingRows.JobName(row.Goal.Job)} · {catalog.ItemName(row.Item)}", Palette.Text);
                var value = row.Progress;
                var progress = value.Complete ? value.Unclaimed switch
                {
                    true => L("Reward unclaimed"),
                    false => L("Reward claimed"),
                    null => L("Complete · Check reward in Achievements"),
                } : value.Current is uint current && value.Required is uint required
                    ? row.Goal.Line == AchievementLine.Luminary ? L($"{current} of {required} milestones")
                    : L($"{current:N0} of {required:N0}") : "–";
                Ui.Wrapped($"{row.Name} · {progress}", value.Unclaimed == true ? Palette.Good : Palette.Text);
            }
        }
        Ui.EndCard();
    }

    private void DrawLine()
    {
        string[] labels = [L("Splendorous tools (level 90)"), L("Skysteel tools (level 80)"),
            L("Lucis tools (level 50)"), L("Resplendent tools (level 80)")];
        var selected = (int)module.Run.Series;
        var locked = module.Run.State != null || consent != null;
        var why = locked ? L("Finish or forget the saved run first.") : null;
        float width;
        using (Ui.F.Strong.Push()) width = labels.Sum(label => ImGui.CalcTextSize(label).X) + 64 * Ui.S;
        if (width <= Ui.CardInnerWidth)
        {
            if (!Ui.Segmented("##relicline", labels, ref selected, off: locked ? [why, why, why, why] : null)) return;
        }
        else
        {
            ImGui.SetNextItemWidth(Ui.CardInnerWidth);
            ImGui.BeginDisabled(locked);
            var changed = ImGui.Combo("##relicline", ref selected, labels, labels.Length);
            ImGui.EndDisabled();
            if (why != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) Ui.Tooltip(why);
            if (!changed) return;
        }
        Settings.Series = (RelicSeries)selected;
        observer.SelectionChanged();
        Config.Save();
    }

    private void DrawProductionSettings()
    {
        var stages = Settings.StagesPerRun;
        var stageLabel = L("Stages per run");
        var stageHint = L("Start with one stage. Raise this to continue on the same class and then the next ticked class.");
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * Ui.S);
        using (Ui.Setting(stageLabel, stageHint))
        {
            Ui.Wrapped(stageLabel, Palette.Text);
            if (Ui.Stepper("##relicstages", ref stages, 1, Jobs.Length * RelicTrack.All.Max(t => t.Steps.Count)))
            {
                Settings.StagesPerRun = stages;
                observer.SelectionChanged();
                Config.Save();
            }
            Ui.Wrapped(stageHint);
        }
        var sky = module.Run.Series == RelicSeries.Skysteel;
        if (!sky) DrawScripLimit();
        if (sky || module.Run.Series == RelicSeries.Lucis) DrawGilLimit();
        if (module.Run.Series == RelicSeries.Lucis)
        {
            var seals = Settings.MaxSealsPerRun;
            var label = L("Company seals for relic materials per run");
            var hint = L("Set this to 0 to spend no company seals. This limit covers all ticked classes.");
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * Ui.S);
            using (Ui.Setting(label, hint))
            {
                Ui.Wrapped(label, Palette.Text);
                if (Ui.Stepper("##relicseals", ref seals, 0, 99_999_999, 180, 600))
                {
                    Settings.MaxSealsPerRun = seals;
                    observer.SelectionChanged();
                    Config.Save();
                }
            }
            Ui.Wrapped(hint);
        }
        var make = Settings.MakeMissingItems;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * Ui.S);
        if (Ui.Checkbox(L("Make missing items for the stage"), ref make,
            L("With relic exchanges on, Provenance can craft, gather and fish for this stage. Bring items that need a hunt or an exchange.")))
        {
            Settings.MakeMissingItems = make;
            observer.SelectionChanged();
            Config.Save();
        }
        if (sky || module.Run.Series == RelicSeries.Lucis) return;
        using var making = Ui.Reveal(make, Ui.Last);
        if (making) DrawGilLimit();
    }

    private void DrawScripLimit()
    {
        var scrips = Settings.MaxScripsPerRun;
        var supplies = module.Run.Series is RelicSeries.Resplendent or RelicSeries.Lucis;
        var scripLabel = supplies ? L("Purple Scrips for relic materials and books per run") : L("Purple Scrips for relic bases per run");
        var scripHint = supplies ? L("This shares the starting tool limit. Set it to 0 to spend no scrips. Earn any missing scrips yourself.")
            : L("Set this to 0 to buy no starting tools. Both kinds of Purple Scrips share this limit. Check your retainers and saddlebags first.");
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * Ui.S);
        using (Ui.Setting(scripLabel, scripHint))
        {
            Ui.Wrapped(scripLabel, Palette.Text);
            if (Ui.Stepper("##relicscrips", ref scrips, 0, 99_999_999, 180, 50))
            {
                Settings.MaxScripsPerRun = scrips;
                observer.SelectionChanged();
                Config.Save();
            }
            Ui.Wrapped(scripHint);
        }
    }

    private void DrawGilLimit()
    {
        var sky = module.Run.Series is RelicSeries.Skysteel or RelicSeries.Lucis;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (sky ? 30 : 60) * Ui.S);
        var limit = L("Gil for relic materials per run");
        var hint = sky ? L("This includes starting tools and materials. Set it to 0 to prevent purchases. The lower limit in Security also applies.")
            : L("Set this to 0 to prevent vendor purchases. The lower limit in Security also applies.");
        using (Ui.Setting(limit, hint))
        {
            Ui.Wrapped(limit, Palette.Text);
            ImGui.SetNextItemWidth(MathF.Min(ImGui.GetContentRegionAvail().X, 170 * Ui.S));
            var gil = Settings.MaxGilPerRun;
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, Ui.S);
            ImGui.PushStyleColor(ImGuiCol.Border, Palette.TextMuted);
            if (ImGui.InputInt("##relicgil", ref gil, 1000, 10000))
            {
                Settings.MaxGilPerRun = Math.Clamp(gil, 0, 99_999_999);
                observer.SelectionChanged();
                Config.Save();
            }
            ImGui.PopStyleColor();
            ImGui.PopStyleVar();
            Ui.Wrapped(hint);
        }
    }

    private void DrawClasses()
    {
        // Fit whole labels at the player's text size. Start the gatherers on their own row.
        var gap = 10 * Ui.S;
        var width = Ui.CardInnerWidth;
        int columns;
        using (Ui.F.Body.Push())
        {
            var widest = Jobs.Max(job => ImGui.CalcTextSize(SettingRows.JobName(job)).X) + 30 * Ui.S;
            columns = Math.Clamp((int)((width + gap) / (widest + gap)), 1, 4);
        }
        var cell = (width - (columns - 1) * gap) / columns / Ui.S;
        DrawGroup(ClassJobs.Crafters);
        if (module.Run.Series != RelicSeries.Resplendent) DrawGroup(ClassJobs.Gatherers);
        if (module.Run.Series == RelicSeries.Lucis)
        {
            Ui.Wrapped(L("To save materials, upgrade one crafter and one gatherer. After each level 50 class quest, you can buy back the other Lucis tools for 1,000 gil each."));
            Ui.Wrapped(L("Bring demimateria from desynthesis or buy it with Purple Crafters’ Scrips."));
            Ui.Wrapped(L("You can also exchange Allied Seals for special materials yourself. Provenance never spends Allied Seals."));
        }
        if (module.Run.Series == RelicSeries.Resplendent)
            Ui.Wrapped(L("Crafting classes only. Exchange components with Limbeth, then trade 60 final materials for the tool. You keep your current main hand."));

        void DrawGroup(uint[] jobs)
        {
            for (var i = 0; i < jobs.Length; i++)
            {
                if (i % columns != 0) ImGui.SameLine(0, gap);
                var job = jobs[i];
                var ticked = Settings.Classes.Contains(job);
                if (!Ui.Checkbox(SettingRows.JobName(job), ref ticked, search: false, width: cell)) continue;
                if (ticked) Settings.Classes.Add(job);
                else Settings.Classes.RemoveAll(id => id == job);
                observer.SelectionChanged();
                Config.Save();
            }
        }
    }

    private void DrawProgress(float width, GameCatalog? catalog)
    {
        if (Plans.LoadError != null) Ui.Wrapped(L("The tool data couldn’t be read."), Palette.Text, width);
        else if (observer.Failed) Ui.Wrapped(L("Your tool progress couldn’t be read. Reopen the Relics page to try again."), Palette.Text, width);
        else if (!observer.LoggedIn) Ui.Wrapped(L("Log in to see your tools."), Palette.TextMuted, width);
        else if (catalog == null || observer.Latest(Environment.TickCount64) is not { } snapshot
            || snapshot.Series != module.Run.Series)
            Ui.Wrapped(L("Reading your journal and tools…"), Palette.TextMuted, width);
        else
        {
            var relics = catalog.Part<RelicCatalogues>().For(module.Run.Series)!;
            Ui.BeginCard(width: width);
            using (Ui.F.Strong.Push()) Ui.Text(L("Next upgrades"));
            Ui.Wrapped(L("Each class is checked separately against the same stock and scrips. Estimates assume the highest collectability rewards."));
            foreach (var (id, takenBy) in snapshot.AcceptedUpgrades)
            {
                // A matching stage already reports the journal entry under its class below.
                if (snapshot.Classes.Values.Any(status => status.Next?.Stage.Quest == id
                    || status.Missing.Any(reason => reason is RelicReason.StageQuest stage && stage.Quest == id))) continue;
                var name = relics.Quests[id].Name;
                Line(FontAwesomeIcon.Scroll, Palette.TextMuted, takenBy is >= 8 and <= 18
                    ? L($"You took \"{name}\" as {SettingRows.JobName(takenBy)}.")
                    : L($"\"{name}\" is in your journal. Check which class took it."));
            }
            if (relics.Track.Epilogue is > 0 and var epilogue && snapshot.Reading?.Completed.Contains(epilogue) == false
                && snapshot.Classes.Values.Any(status => status.Complete))
            {
                var ending = relics.Quests[epilogue];
                Ui.Wrapped(L($"After your final tool, you can take \"{ending.Name}\" from {ending.Giver}."), Palette.Text);
            }
            var first = snapshot.FirstReady;
            foreach (var (job, status) in snapshot.Classes)
            {
                ImGui.Dummy(new Vector2(0, 6 * Ui.S));
                using (Ui.F.Strong.Push()) Ui.Text(SettingRows.JobName(job));
                if (status.Complete)
                {
                    Line(FontAwesomeIcon.CheckCircle, Palette.Good, L($"All stages complete. Final tool: {catalog.ItemName(relics.Lines[job].Stages[^1].Tool)}."));
                    continue;
                }
                if (status.StoredTool is { } stored)
                {
                    Line(FontAwesomeIcon.BoxOpen, Palette.Warn, stored.Instruction(catalog.ItemName(stored.Item)));
                    continue;
                }
                if (status.Next is { } next)
                {
                    var stage = next.Stage;
                    Ui.Wrapped(L($"Stage {stage.Number} of {relics.Lines[job].Stages.Count} · {catalog.ItemName(stage.Tool)}"), Palette.Text);
                    if (stage.ExchangeProblem is { } problemAtShop)
                    {
                        Line(FontAwesomeIcon.Lock, Palette.Warn, problemAtShop);
                        continue;
                    }
                    if (stage.MaterialProblem is { } missingPrice)
                        Line(FontAwesomeIcon.Box, Palette.Warn, missingPrice);
                    var (quest, giver) = stage.Shop == LegacyRows.Recovery ? ("", relics.Vendors[LegacyRows.Salvager])
                        : stage.Shop != 0 ? ("", relics.VendorName) : relics.Quests[stage.Quest];
                    if (stage.Shop != 0)
                        Line(FontAwesomeIcon.Box, Palette.Text, L($"At {giver}, choose \"{relics.Menus[stage.Shop]}\"."));
                    if (stage.Series == RelicSeries.Skysteel && stage.RequiredTool != 0 && next.Components.Any(c => c.ToProduce > 0))
                        Line(FontAwesomeIcon.Box, Palette.TextMuted,
                            L($"Keep {catalog.ItemName(stage.RequiredTool)} equipped while you craft, gather or fish for the missing items."));
                    if (snapshot.AcceptedUpgrades.TryGetValue(stage.Quest, out var takenBy) && takenBy == job)
                        Line(FontAwesomeIcon.Scroll, Palette.Good, L($"You’ve accepted \"{quest}\" on this class."));
                    if (status.Work?.Learn is > 0 and var book)
                        Line(FontAwesomeIcon.Scroll, Palette.Warn, L($"Learn {catalog.ItemName(book)} yourself before crafting."));
                    if (stage.Series == RelicSeries.Resplendent && next.CraftsAtBestRating > 0)
                        Line(FontAwesomeIcon.Tools, Palette.Text, L($"At the best ratings, you need {next.CraftsAtBestRating:N0} more expert crafts."));
                    foreach (var order in status.Orders)
                        Line(FontAwesomeIcon.Coins, Palette.Text, L($"{order.Count:N0} × {catalog.ItemName(order.Offer.Item)} costs {order.Cost:N0} {catalog.ItemNamePlural(order.Offer.Currency)}."));
                    if (status.ReadyToHandIn && stage.Previous != 0 && !next.MissingTool)
                        Line(FontAwesomeIcon.CheckCircle, Palette.Good, L($"You have the tool and components to give to {giver}."));
                    foreach (var (offer, count) in next.Materials)
                        Line(FontAwesomeIcon.Box, Palette.TextMuted,
                            L($"For crafting, bring {count:N0} × {catalog.ItemName(offer.Item)}. At the exchange this costs {count * offer.Cost:N0} {catalog.ItemNamePlural(offer.Currency)}."));
                }
                if (status.GilBait is { } bait && (!Settings.AllowExchange || !Settings.MakeMissingItems || Config.Fishing.BuyBait))
                    DrawReason(bait, catalog, relics, job, false, status);
                var automatic = Settings.AllowExchange && status.CanStart;
                var saved = module.Run.State;
                foreach (var reason in status.Steps(job, saved))
                {
                    var playerChecksStorage = reason is RelicReason.BaseTool && status.CheckStorage
                        && (saved == null || saved.Job != job || !saved.Approves(status));
                    DrawReason(reason, catalog, relics, job, automatic && !playerChecksStorage, status);
                }
                if (!Settings.AllowExchange || status.Next == null) continue;
                var problem = status.ClassProblem ?? status.BaseProblem ?? status.Plan?.Problem;
                if (problem != null) Line(FontAwesomeIcon.Lock, Palette.Warn, problem);
                if (status.Trip is { } trip)
                    Line(FontAwesomeIcon.Box, Palette.Text, L($"The Diadem · {trip.Count:N0} more × {catalog.ItemName(trip.ItemId)}."));
                foreach (var reason in status.ProductionProblems) Line(FontAwesomeIcon.Lock, Palette.Warn, reason);
                var why = module.Run.State != null ? L("Finish or forget the saved run first.")
                    : Context.Activities.AnyActive ? L("Stop what's running first.")
                    : !status.CanStart ? problem ?? status.ProductionProblems.FirstOrDefault() ?? L("Check the missing items and quests above.")
                    : first != job ? L("Another class is next in your tick order.") : null;
                var update = why == null && status.Plan?.UpdatesGearset == true;
                if (update) Ui.Wrapped(RelicExchange.GearsetNotice(SettingRows.JobName(job)), Palette.Text);
                if (status.Plan?.Low is { } low)
                    Line(FontAwesomeIcon.QuestionCircle, Palette.Warn, L($"{catalog.ItemName(low.Item)} has a collectability of {low.Rating}. The best reward needs {low.Wanted}."));
                if (Ui.Button(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play, enabled: why == null, tooltip: why, id: $"##relic{job}"))
                {
                    module.Request(() =>
                    {
                        if (module.Run.Preview(job) is { } route) ShowConsent(route, catalog, null);
                    });
                }
            }
            Ui.EndCard();
        }
    }

    private void ShowConsent(RelicRoute route, GameCatalog catalog, RelicStatus? review)
    {
        var relics = catalog.Part<RelicCatalogues>().For(module.Run.Series)!;
        var text = route.Consent(SettingRows.JobName, catalog.ItemName, relics.VendorName, catalog.ItemNamePlural);
        consent = (module.Run.Character, route, review, text);
        storageConfirmed = false;
        opened = null;
    }

    private void DrawRun(float width, GameCatalog? catalog)
    {
        var run = module.Run;
        var state = run.State;
        if (state == null && run.Status == null && run.ForgetBlocker == null) return;
        Ui.BeginCard(width: width);
        if (state != null)
        {
            using (Ui.F.Strong.Push()) Ui.Text(SettingRows.JobName(state.Job));
            if (catalog != null)
                Ui.Wrapped(state.Previous == 0 ? catalog.ItemName(state.Tool)
                    : L($"Exchange {catalog.ItemName(state.Previous)} for {catalog.ItemName(state.Tool)}"), Palette.Text);
            Ui.Wrapped(L($"Collectables exchanged so far: {state.Converted}"));
            if (state.Journey is { } journey)
                Ui.Wrapped(L($"Stages completed this run: {journey.Count} of {Settings.StagesPerRun}."));
            Ui.Wrapped(L($"Spent this run: {state.GilSpent:N0} gil and {state.ScripSpent:N0} Purple Scrips."));
            if (state.Series == RelicSeries.Lucis) Ui.Wrapped(L($"Company seals spent this run: {state.SealsSpent:N0}."));
            if (state.Delivered) Ui.Wrapped(L("The tool exchange is confirmed."), Palette.Text);
            else if (!run.Active && state.Pending?.Decision == RelicDecision.OpenCoffer)
                Ui.Wrapped(L("Check that the coffer is gone and you have the starting tool. Continue checks both without opening another coffer."), Palette.Text);
            else if (!run.Active && state.Pending is { Decision: RelicDecision.BuyBase or RelicDecision.BuySupply, Button: "order" })
            {
                Ui.Wrapped(L("Continue checks the item and balance. If you cancelled the purchase yourself, close the shop and confirm cancellation below to review it again."), Palette.Text);
                if (Ui.Button(L("I cancelled the purchase"), Ui.Kind.Secondary)) module.Request(run.CancelUnconfirmedBase);
            }
            else if (state.Pending != null && !run.Active)
                Ui.Wrapped(L("The last action is unconfirmed. Check your journal and bags. Provenance won’t repeat it."), Palette.Text);
            if (!run.Active && state.PendingVendor is { } pending)
            {
                Ui.Wrapped(L("Continue checks your bags for the purchase. Provenance won’t repeat it."), Palette.Text);
                if (!pending.ConfirmationAttempted)
                {
                    if (Ui.Button(L("Decline the open purchase"), Ui.Kind.Secondary)) module.Request(() => run.CheckVendor(RelicVendorAction.Decline));
                    if (Ui.Button(L("I cancelled the purchase"), Ui.Kind.Secondary)) module.Request(() => run.CheckVendor(RelicVendorAction.Cancelled));
                }
            }
        }
        if (!run.Active && run.SettlingPurchase)
        {
            Ui.Wrapped(Run.RelicRun.CheckingPurchase, Palette.Text);
            Ui.EndCard();
            return;
        }
        if (run.Status != null) Ui.Wrapped(run.Status, run.Problem ? Palette.Warn : Palette.Text);
        if (run.Active)
        {
            if (Ui.Button(L("Stop"), Ui.Kind.Secondary, FontAwesomeIcon.Stop)) module.Request(() => run.Stop());
        }
        else if (state != null || run.ForgetBlocker != null)
        {
            if (state != null)
                Ui.Wrapped(L("Continue checks your journal and bags first. Forget releases the reserved items and clears the saved run."));
            if (state != null && Settings.AllowExchange)
            {
                if (Ui.Button(L("Continue"), Ui.Kind.Primary, FontAwesomeIcon.Play, enabled: !Context.Activities.AnyActive,
                    tooltip: Context.Activities.AnyActive ? L("Stop what's running first.") : null))
                    module.Request(run.Continue);
            }
            else if (state != null) Ui.Wrapped(L("Turn on relic exchanges in Settings below to continue."));
            DrawForget(catalog);
        }
        Ui.EndCard();
    }

    private void DrawForget(GameCatalog? catalog)
    {
        var run = module.Run;
        var blocker = run.ForgetBlocker;
        var review = blocker == null ? null : run.ForgetReview;
        if (blocker != null && review == null)
        {
            forgetUntil = 0;
            Ui.Wrapped(blocker, Palette.Text);
            if (Ui.Button(L("Review purchase before forgetting"), Ui.Kind.Ghost)) module.Request(run.ReviewForForget);
            return;
        }
        if (review != null)
        {
            var item = catalog?.ItemName(review.Item) ?? L($"Item {review.Item}");
            Ui.Wrapped(review.Describe(item), Palette.Text);
            Ui.Wrapped(L("Forgetting clears this purchase and the saved run. It won’t undo a payment. Check your items and balance first."), Palette.Warn);
            if (Ui.Button(L("Keep the run"), Ui.Kind.Secondary)) module.Request(run.KeepRun);
        }
        var armed = ReferenceEquals(armedReview, review) && Environment.TickCount64 < forgetUntil;
        var label = review == null ? L("Forget") : L("Clear purchase and forget run");
        var busy = review != null && Context.Activities.AnyActive;
        if (!Ui.Button(armed ? L("Click again to forget") : label, armed ? Ui.Kind.Danger : Ui.Kind.Ghost,
            enabled: !busy, tooltip: busy ? L("Stop what's running first.") : null)) return;
        if (armed)
        {
            module.Request(() => run.Forget(review));
            armedReview = null;
            forgetUntil = 0;
        }
        else
        {
            armedReview = review;
            forgetUntil = Environment.TickCount64 + 4000;
        }
    }

    public override bool DrawOverlay(Vector2 windowPos, Vector2 windowSize, Vector2 pageMin, Vector2 pageSize)
    {
        var run = module.Run;
        var review = run.PurchaseReview;
        if (consent?.Character != run.Character || !Settings.AllowExchange
            || run.State != null && (review == null || !ReferenceEquals(consent?.Review, review))) consent = null;
        if (review != null && consent == null && Settings.AllowExchange && run.State is { } saved && drawn != null)
            ShowConsent(new([saved.Job], [RelicApproval.From(saved.Job, review)], review.CheckStorage), drawn, review);
        var low = run.Quality;
        if (consent == null && low == null) { opened = null; return false; }
        var s = Ui.S;
        opened ??= ImGui.GetTime();
        var t = (float)Math.Clamp((ImGui.GetTime() - opened.Value) / 0.16, 0, 1);
        var eased = 1 - MathF.Pow(1 - t, 3);
        ImGui.PushStyleVar(ImGuiStyleVar.Alpha, MathF.Max(0.01f, eased));
        var size = new Vector2(MathF.Min(pageSize.X - 28 * s, 560 * s),
            MathF.Min(pageSize.Y - 24 * s, (low == null ? 540 : 460) * s));
        var origin = pageMin + (pageSize - size) / 2;
        if (!Ui.ReduceMotion) origin.Y += (1 - eased) * 8 * s;
        ImGui.SetCursorScreenPos(windowPos);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        if (ImGui.BeginChild("##relicscrim", windowSize, false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(windowPos, windowPos + windowSize, Palette.U32(Palette.WithAlpha(Palette.Scrim, 0.62f)), 16 * s);
            ImGui.InvisibleButton("##hit", windowSize);
            Ui.PanelShadow(draw, origin, origin + size, 14 * s);
        }
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.SetCursorScreenPos(origin);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(22) * s);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 14 * s);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Palette.Raised);
        var shown = ImGui.BeginChild("##relicdialog", size, true, ImGuiWindowFlags.AlwaysUseWindowPadding);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
        if (shown && consent is { } ask)
        {
            if (t == 0) ImGui.SetScrollY(0);
            using (Ui.F.Strong.Push()) Ui.Wrapped(review == null ? L("Review the relic run") : L("Review the changed stage"), Palette.Text);
            Ui.Wrapped(ask.Text, Palette.Text);
            if (run.CanProduce)
            {
                var limit = run.State?.GilLeft(Settings.MaxGilPerRun, Config.Security.MaxGilPerRun)
                    ?? RelicRunState.Allowance(Settings.MaxGilPerRun, Config.Security.MaxGilPerRun);
                Ui.Wrapped(L($"Provenance can make missing items and spend up to {limit:N0} gil at vendors."), Palette.Text);
            }
            if (ask.Route.Stages.Any(s => s.Supplies.Any(o => o.Seals)))
                Ui.Wrapped(L($"Company seals for relic materials per run: {Settings.MaxSealsPerRun:N0}."), Palette.Text);
            if (ask.Route.CheckStorage)
            {
                var legacy = run.Series is RelicSeries.Lucis or RelicSeries.Resplendent;
                Ui.Wrapped(legacy
                    ? L("Some storage hasn’t loaded. Check your saddlebags and retainers for tools on the selected classes, including later upgrades.")
                    : L("Some storage hasn’t loaded. Check your saddlebags and retainers before buying a tool."), Palette.Text);
                var confirmation = run.Series switch
                {
                    RelicSeries.Resplendent => L("None of the tools to be made or bought are in my saddlebags or with retainers."),
                    RelicSeries.Lucis => L("I have no stored tools that would let me skip a purchase or upgrade."),
                    _ => L("None of the tools to be bought are in my saddlebags or with retainers."),
                };
                Ui.Checkbox(L("I checked my storage"), ref storageConfirmed, confirmation, search: false);
            }
            var confirmed = storageConfirmed;
            var ready = !ask.Route.CheckStorage || confirmed;
            var skip = review != null && RelicJourney.CanSkipClass(Settings.StagesPerRun);
            var escape = ImGui.IsKeyPressed(ImGuiKey.Escape);
            if (Ui.Button(skip ? L("Skip class") : L("Cancel"), Ui.Kind.Ghost) || escape)
            {
                consent = null;
                if (review != null)
                {
                    if (skip && !escape) module.Request(() => run.SkipClass(review));
                    else module.Request(() => run.Stop());
                }
            }
            else if (Ui.Button(review != null ? L("Approve stage") : L("Exchange tools"), Ui.Kind.Primary,
                enabled: ready, tooltip: ready ? null : L("Check your retainers and saddlebags for this class’s tool.")))
            {
                consent = null;
                if (review != null) module.Request(() => run.ApprovePurchases(review, confirmed));
                else
                {
                    retries = 2;
                    module.Request(() => run.Start(ask.Route, confirmed));
                }
            }
        }
        else if (shown && low != null) DrawQuality(low);
        ImGui.EndChild();
        ImGui.PopStyleVar();
        return true;
    }

    private void DrawQuality(IReadOnlyDictionary<RelicQuality, int> review)
    {
        var run = module.Run;
        var left = run.State?.RetriesLeft;
        var batch = review.Values.Sum() > 1;
        var canAccept = review.Keys.Any(copy => copy.CanAccept);
        foreach (var (copy, count) in review)
        {
            var item = drawn?.ItemName(copy.Item) ?? L("Collectable");
            Ui.Wrapped(batch
                ? L($"{count}× {item} at {copy.Rating} pay {copy.Payout} each. The best reward needs {copy.Wanted}.")
                : L($"{item} has a collectability of {copy.Rating}. The best reward needs {copy.Wanted}."), Palette.Text);
        }
        if (review.Keys.Any(copy => !copy.CanAccept))
            Ui.Wrapped(batch ? L("Copies that pay nothing stay in your bags.") : L("This item pays nothing. It stays in your bags."), Palette.Text);
        if (canAccept)
        {
            var low = review.Keys.First();
            Ui.Wrapped(batch ? L("Recommended — accept the lower rewards. Provenance counts the paying copies and checks what’s still missing.")
                : run.CanProduce
                ? L($"Recommended — accept {low.Payout} instead of {low.Best}. This copy counts towards the stage and Provenance checks what’s still missing.")
                : L($"Recommended — accept {low.Payout} instead of {low.Best}. Your stock covers the difference, so you don’t need another attempt."), Palette.Text);
            if (Ui.Button(L("Accept lower reward"), Ui.Kind.Primary)) module.Request(() => run.Decide(review, true, 0));
        }
        else
        {
            Ui.Wrapped(left == 0 ? L("Recommended — stop. You’ve used your retries.")
                : L("Recommended — retry to check for another copy that pays."), Palette.Text);
        }
        Ui.Wrapped(run.CanProduce
            ? L("Retry checks your bags and makes up any shortfall. Put aside any lower-paying copies you don’t want to exchange.")
            : L("Retry checks your bags again. Provenance won’t make or discard anything."));
        if (left == null)
        {
            Ui.Text(L("Retry limit"));
            Ui.Stepper("##relicretries", ref retries, 1, 100);
        }
        else Ui.Wrapped(L($"Retries left: {left.Value}"));
        if (Ui.Button(L("Retry"), canAccept ? Ui.Kind.Secondary : Ui.Kind.Primary, enabled: left != 0,
            tooltip: left == 0 ? L("Recommended — stop. You’ve used your retries.") : null))
        {
            var budget = retries;
            module.Request(() => run.Decide(review, false, budget));
        }
        if (Ui.Button(L("Stop"), Ui.Kind.Ghost) || ImGui.IsKeyPressed(ImGuiKey.Escape)) module.Request(() => run.Stop());
    }

    private static void DrawReason(RelicReason reason, GameCatalog catalog, RelicCatalogue relics, uint job, bool automatic, RelicStatus status)
    {
        switch (reason)
        {
            case RelicReason.InventoryUnknown:
                Line(FontAwesomeIcon.QuestionCircle, Palette.Warn, L("Your equipment, Armoury Chest or bags haven’t loaded yet. The next stage is unknown."));
                break;
            case RelicReason.AchievementsUnknown:
                Line(FontAwesomeIcon.QuestionCircle, Palette.Warn, L("Open Achievements to load your progress."));
                break;
            case RelicReason.StoryQuest story:
                var (name, giver) = relics.Quests[story.Quest];
                Line(FontAwesomeIcon.Lock, Palette.Warn, story.Instruction(name, giver));
                break;
            case RelicReason.BaseTool tool:
                var item = catalog.ItemName(tool.Item);
                var offer = status.BaseOffer ?? relics.Lines[job].Base;
                if (relics.Track.Series == RelicSeries.Lucis)
                {
                    Line(FontAwesomeIcon.BoxOpen, Palette.Warn, L($"After the class quest, you can buy back {item} from the Calamity Salvager for 1,000 gil."));
                    break;
                }
                Line(FontAwesomeIcon.BoxOpen, Palette.Warn, !tool.FromCoffer
                    ? automatic
                        ? L($"Buy 1 × {item} from {relics.VendorName} for {offer.Cost:N0} {catalog.ItemNamePlural(offer.Currency)}.")
                        : offer.Instruction(item, relics.VendorName, catalog.ItemNamePlural(offer.Currency))
                    : automatic
                        ? RelicStatus.CofferNotice(catalog.ItemName(relics.Coffer), SettingRows.JobName(job), item)
                        : L($"Open {catalog.ItemName(relics.Coffer)} on this class for a free {item}."));
                break;
            case RelicReason.CofferForOtherClass other:
                Line(FontAwesomeIcon.BoxOpen, Palette.Warn, other.Instruction(catalog.ItemName(relics.Coffer),
                    SettingRows.JobName(other.Job), catalog.ItemName(other.Item)));
                break;
            case RelicReason.PreviousTool previous:
                Line(FontAwesomeIcon.BoxOpen, Palette.Warn, L($"You need {catalog.ItemName(previous.Item)} for this upgrade."));
                break;
            case RelicReason.CheckStorage storage:
                Line(FontAwesomeIcon.QuestionCircle, Palette.Warn, storage.Instruction(status.FromCoffer ? catalog.ItemName(relics.Coffer) : null));
                break;
            case RelicReason.StageQuest stage:
                var quest = relics.Quests[stage.Quest];
                Line(FontAwesomeIcon.Scroll, Palette.Warn, automatic
                    ? L($"Provenance will accept \"{quest.Name}\" on this class.")
                    : stage.Instruction(quest.Name, quest.Giver, SettingRows.JobName));
                break;
            case RelicReason.Component component:
                var need = component.Need;
                var held = need.Component.Quantity - need.ToHandIn;
                var convert = need.ToHandIn - need.ToProduce;
                var stock = L($"{catalog.ItemName(need.Component.Item)} · {held} of {need.Component.Quantity} on you.");
                var trader = relics.Vendors[status.Next!.Stage.Trader];
                var more = need.Component.Barter is { } barter
                    ? need.ToProduce == 0 ? L($"Exchange your materials with {trader} for the remaining {need.ToHandIn}.")
                        : L($"You need {need.ToProduce:N0} more × {catalog.ItemName(barter.Item)} to exchange with {trader}.")
                    : need.Component.Hq ? L($"You need {need.ToProduce} more in high quality.")
                    : convert == 0 ? L($"You need {need.ToProduce} more.")
                    : need.ToProduce == 0 ? L($"Exchange your collectables with {trader} for the remaining {convert}.")
                    : L($"Your collectables are worth {convert}. You still need {need.ToProduce} more.");
                Line(FontAwesomeIcon.Box, Palette.TextMuted, $"{stock} {more}");
                break;
            case RelicReason.Bait bait:
                Line(FontAwesomeIcon.Fish, Palette.TextMuted, L($"You need at least {bait.Short} more × {catalog.ItemName(bait.Item)}. Allow extra bait for missed catches."));
                break;
            case RelicReason.CurrencyUnknown unknown:
                Line(FontAwesomeIcon.QuestionCircle, Palette.Warn, L($"Your balance of {catalog.ItemNamePlural(unknown.Currency)} hasn’t loaded yet."));
                break;
            case RelicReason.Scrips scrips:
                var currency = catalog.ItemNamePlural(scrips.Currency);
                Line(FontAwesomeIcon.Coins, Palette.Warn, scrips.BaseCost > 0
                    ? L($"Including the starting tool, you need about {scrips.Short:N0} more {currency}.")
                    : L($"You need about {scrips.SuppliesShort:N0} more {currency} for supplies."));
                break;
        }
    }

    private static void Line(FontAwesomeIcon icon, Vector4 colour, string text)
    {
        if (ThemeColors.Contrast(Palette.Rgb(colour), Palette.Rgb(Palette.Surface)) < ThemeColors.VisibleContrast)
            colour = Palette.Text;
        Ui.Icon(icon, colour, small: true);
        ImGui.SameLine(0, 8 * Ui.S);
        Ui.Wrapped(text, Palette.Text);
    }
}
