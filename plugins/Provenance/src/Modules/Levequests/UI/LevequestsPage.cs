using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Logic.Appearance;
using Provenance.Core.Workers;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Levequests.Data;
using Provenance.Modules.Levequests.Game;
using Provenance.Modules.Levequests.Logic;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Levequests.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Levequests.UI;

/// <summary>
/// The Levequests page: the run (where it is or where it stopped, and how to go on), one leve to take from stock, the
/// allowances, the journal's leves and which a run would take over, the band list of one class with what is missing, the
/// counters' unlocks and the settings. Draws only the module's latest
/// reading of the game (made on the framework thread). Its compact card shows the run: the leve and its step, the sets
/// or leves done, the allowances left, the band run's likely next leves and the run's log.
/// </summary>
internal sealed class LevequestsPage(CoreContext core, LevequestsModule module) : Page(core), ICompactView
{
    private const int MaxAllowances = 100;
    private List<DropdownItem>? jobItems;
    private List<DropdownItem>? leveItems;
    private List<LeveEntry> leveChoices = new();
    private readonly HashSet<int> flippedBands = [];

    public override string Title => L("Levequests");
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Scroll;
    private LevequestSettings Settings => Config.Levequests;

    public override void Draw()
    {
        var s = Ui.S;
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * s);
        Ui.Heading(L("Levequests"), L("Delivery leves for the crafting classes and Fisher: what each class can take, where, and what is still missing. Provenance can take one leve and hand it in from your bags."));
        if (!Ui.Collecting)
        {
            module.PageShown = DateTime.UtcNow;
            if (module.Catalogue is not { } catalogue) Ui.Wrapped(L("Reading the leves…"), Palette.TextMuted, width);
            else if (module.Snapshot is not { } snapshot)
                Ui.Wrapped(L("Log in to read your leves."), Palette.TextMuted, width);
            else
            {
                DrawRun(catalogue, width);
                DrawClass(catalogue, snapshot, width);
                DrawPick(catalogue, snapshot, width);
                DrawUnlocks(catalogue, snapshot, width);
                DrawJournal(snapshot, width);
            }
        }
        DrawSettings(width);
    }

    // ------------------------------------------------------------------ the run

    private void DrawRun(LeveCatalogue catalogue, float width)
    {
        var s = Ui.S;
        var run = module.Run;
        var state = run.State;
        var refused = Refused;
        if (!run.Active && state == null && refused == null) return;
        Ui.BeginCard(width: width);
        if (state != null)
        {
            var name = catalogue.Leve(state.Leve)?.Name ?? "";
            Ui.ListRow(RowLead.Of(FontAwesomeIcon.Scroll, Palette.Accent), name.Length > 0 ? name : L("Run"),
                state.Band > 0 ? L($"Band {LeveBands.Label(state.Band)}: {state.Finished} leves finished in this run.")
                : state.BatchAccepted.Count > 0 ? L($"{state.Finished} leves finished in this run, {state.BatchAccepted.Count} more taken along at the counter.")
                : state.Finished > 0 ? L($"{state.Finished} leves finished in this run.") : null,
                run.Active ? new RowChip(L("Running"), Palette.Accent, FontAwesomeIcon.Play) : new RowChip(L("Paused"), Palette.Warn, FontAwesomeIcon.Pause));
            ImGui.Dummy(new Vector2(0, 2 * s));
            Ui.StatRow((L($"{state.ConfirmedSets} of {state.ChosenSets}"), L("Sets handed in"), null),
                (state.Spent.ToString("N0", Culture), L("Allowances spent"), null));
            ImGui.Dummy(new Vector2(0, 4 * s));
            foreach (var left in run.BandLeft)
                Ui.Note(FontAwesomeIcon.Minus, Palette.TextMuted, BandLeftText(catalogue.Leve(left.Leve.Id)?.Name ?? $"#{left.Leve.Id}", left.Reason));
        }
        else
            using (Ui.F.Strong.Push()) Ui.Text(L("Run"));
        if (run.Active)
        {
            Ui.Note(FontAwesomeIcon.Play, Palette.Accent, run.Status);
            ImGui.Dummy(new Vector2(0, 4 * s));
            if (Ui.Button(L("Stop"), Ui.Kind.Secondary, FontAwesomeIcon.Stop)) module.StopRun();
        }
        else if (state != null)
        {
            Ui.Note(FontAwesomeIcon.PauseCircle, Palette.Warn, state.StopReason.Length > 0 ? state.StopReason : L("The run is waiting for you."));
            Ui.Wrapped(L("Continue checks your journal and bags first, then goes on from where it stopped. Forget drops the saved run and frees its items; it changes nothing in the game."), Palette.TextMuted);
            ImGui.Dummy(new Vector2(0, 4 * s));
            if (Ui.Button(L("Continue"), Ui.Kind.Primary, FontAwesomeIcon.Play)) module.ContinueRun();
            ImGui.SameLine(0, 10 * s);
            if (Ui.Button(L("Forget"), Ui.Kind.Ghost, FontAwesomeIcon.Times)) module.ForgetRun();
        }
        if (refused != null)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            Ui.Note(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, refused);
        }
        Ui.EndCard();
    }

    /// <summary>Why the last request couldn't be done, for 20 seconds after it was refused; else null.</summary>
    private string? Refused => DateTime.UtcNow - module.RequestRefusedAt < TimeSpan.FromSeconds(20) ? module.RequestRefused : null;

    private static string WaitingText(LeveRunState state) => state.StopReason.Length > 0 ? state.StopReason : L("The run is waiting for you.");

    /// <summary>Why the band run leaves a journal leve of its class alone.</summary>
    private static string BandLeftText(string name, LeftReason reason) => reason switch
    {
        LeftReason.OtherBand => L($"{name}: left in your journal, it isn't in this band."),
        LeftReason.LargeScaleOff => L($"{name}: left in your journal, large-scale leves are switched off in the settings."),
        LeftReason.TooHigh => L($"{name}: left in your journal, it is above your level."),
        _ => L($"{name}: left in your journal."),
    };

    // ------------------------------------------------------------------ one leve

    private void DrawPick(LeveCatalogue catalogue, LeveSnapshot snapshot, float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Take a leve"));
        Ui.Wrapped(L("One leve of this class: Provenance makes what your bags are short of, takes the leve at its counter, hands in every set and collects the reward."), Palette.TextMuted);
        ImGui.Dummy(new Vector2(0, 4 * s));
        var choices = module.Pickable;
        var picked = catalogue.Leve(module.Picked);
        if (picked != null && picked.Info.Job != snapshot.Job) { module.Picked = 0; picked = null; }
        if (Ui.DropdownField("##levepick", picked?.Name, L("Choose a leve"), Math.Min(Ui.CardInnerWidth, 420 * s),
                detail: picked != null ? L($"level {picked.Info.Level}") : null))
        {
            leveChoices = choices.ToList();
            leveItems = leveChoices.Select(l => new DropdownItem(l.Name, Detail: L($"level {l.Info.Level}"), Sub: CounterName(catalogue, l.Listing.Counter))).ToList();
        }
        var pick = Ui.DropdownList("##levepick", leveItems, picked == null ? -1 : leveChoices.FindIndex(l => l.Info.Id == picked.Info.Id), L("No leve of this class can be taken now."));
        if (pick >= 0 && pick < leveChoices.Count) { module.Picked = leveChoices[pick].Info.Id; picked = leveChoices[pick]; }
        if (picked == null)
        {
            if (choices.Count == 0) Ui.Wrapped(L("No leve of this class can be taken now (level, counter or recipes)."), Palette.TextMuted);
            Ui.EndCard();
            return;
        }
        var info = picked.Info;
        var adopted = snapshot.Journal.Any(e => e.Leve.Id == info.Id);
        ImGui.Dummy(new Vector2(0, 4 * s));
        foreach (var slot in info.Slots.GroupBy(x => x.ItemId))
            Ui.ItemLine(ItemIcon(slot.Key), L($"{slot.Sum(x => x.Count)} × {LeveRun.ItemName(slot.Key)} per set"));
        ImGui.Dummy(new Vector2(0, 2 * s));
        var sets = info.Sets == 1 ? L("One set.") : L($"Up to {info.Sets} sets, all handed in.");
        var cost = adopted ? L("Already in your journal: taken over without spending an allowance.")
            : info.AllowanceCost == 1 ? L("Costs 1 allowance.") : L($"Costs {info.AllowanceCost} allowances.");
        Ui.Wrapped($"{sets} {cost}", Palette.TextMuted);
        if (CounterName(catalogue, picked.Listing.Counter) is { Length: > 0 } counter) Ui.Wrapped(L($"Counter: {counter}"), Palette.TextMuted);
        var check = module.PickedCheckFor == info.Id ? module.PickedCheck : null;
        ImGui.Dummy(new Vector2(0, 4 * s));
        if (check == null) Ui.Wrapped(L("Reading your bags…"), Palette.TextMuted);
        else if (check.CanStart)
        {
            Ui.Note(FontAwesomeIcon.CheckCircle, Palette.Good, L("Your bags hold everything it asks for."));
            if (check.HighQualityUsed > 0)
                Ui.Note(FontAwesomeIcon.InfoCircle, Palette.Warn, check.HighQualityUsed == 1
                    ? L("1 high-quality item will be handed in where normal quality would do.")
                    : L($"{check.HighQualityUsed} high-quality items will be handed in where normal quality would do."));
        }
        else if (check.Missing.Count > 0)
        {
            Ui.Note(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, L("Your bags are short of these (protected items and items held for other activities don't count):"));
            ImGui.Indent(22 * s);
            foreach (var (item, count) in check.Missing) Ui.ItemLine(ItemIcon(item), L($"{count} × {LeveRun.ItemName(item)}"));
            ImGui.Unindent(22 * s);
            if (check.Producible) DrawProduction(module.PickedProduction);
        }
        else
        {
            Ui.Note(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, L("Each slot takes one stack. Put these into fewer, larger stacks:"));
            ImGui.Indent(22 * s);
            foreach (var item in check.Merge) Ui.ItemLine(ItemIcon(item), LeveRun.ItemName(item));
            ImGui.Unindent(22 * s);
        }
        ImGui.Dummy(new Vector2(0, 6 * s));
        var producible = check is { CanStart: false, Producible: true } && module.PickedProduction is { CanProduce: true };
        var can = (check is { CanStart: true } || producible) && !module.Run.Active && module.Run.State == null;
        var why = module.Run.Active || module.Run.State != null ? L("Finish or forget the run above first.")
            : check is { CanStart: false } && !producible ? L("Your bags don't hold the leve's items, and Provenance can't make all of them.") : null;
        if (Ui.Button(L("Start"), Ui.Kind.Primary, FontAwesomeIcon.Play, enabled: can, tooltip: why)) module.StartPicked(info.Id);
        Ui.EndCard();
    }

    /// <summary>What Provenance makes before taking the leve: crafts, catches, purchases and gathering, or why it can't.</summary>
    private void DrawProduction(ProductionPreview? production)
    {
        var s = Ui.S;
        ImGui.Dummy(new Vector2(0, 4 * s));
        if (production == null) { Ui.Wrapped(L("Working out what to make…"), Palette.TextMuted); return; }
        if (production.Problems.Count > 0)
        {
            Ui.Note(FontAwesomeIcon.Ban, Palette.Danger, L("Provenance can't make all of it:"));
            foreach (var problem in production.Problems) Ui.Note(FontAwesomeIcon.Minus, Palette.TextMuted, problem);
            return;
        }
        Ui.Note(FontAwesomeIcon.Hammer, Palette.TextMuted, L("Before taking the leve, Provenance makes them:"));
        ImGui.Indent(22 * s);
        foreach (var line in production.Plan.Lines.Where(l => l.Remaining > 0).OrderBy(l => l.Supply == Supply.Craft ? 1 : 0))
        {
            var name = LeveRun.ItemName(line.ItemId);
            var text = line.Supply switch
            {
                Supply.Craft => line.Crafts == 1 ? L($"Craft {line.Remaining} × {name} (1 craft)") : L($"Craft {line.Remaining} × {name} ({line.Crafts} crafts)"),
                Supply.Fish => L($"Catch {line.Remaining} × {name}"),
                Supply.Vendor => L($"Buy {line.Remaining} × {name}"),
                _ => L($"Gather {line.Remaining} × {name}"),
            };
            Ui.ItemLine(ItemIcon(line.ItemId), text);
        }
        ImGui.Unindent(22 * s);
    }

    // ------------------------------------------------------------------ allowances

    /// <summary>The allowances and when more come, as figures at the top of the class card.</summary>
    private static (string, string, Vector4?)[] AllowanceStats(LeveSnapshot snapshot, int level)
    {
        var left = snapshot.NextRefresh - DateTimeOffset.UtcNow;
        var when = snapshot.NextRefresh.ToLocalTime().ToString("HH:mm");
        var wait = left.TotalHours >= 1 ? L($"{(int)left.TotalHours} h {left.Minutes} min") : L($"{Math.Max(0, (int)Math.Ceiling(left.TotalMinutes))} min");
        var full = snapshot.Allowances >= MaxAllowances;
        return
        [
            (L($"{snapshot.Allowances} of {MaxAllowances}"), L("Allowances"), null),
            (full ? L("Full") : when, full ? L("None are added until you spend some.") : L($"Three more, in {wait}"), null),
            (level > 0 ? level.ToString(Culture) : level == 0 ? L("Not unlocked") : "–", L("Class level"), null),
        ];
    }

    private uint ItemIcon(uint item) => Plans.Catalog?.ItemIcon(item) ?? 0;

    // ------------------------------------------------------------------ class and bands

    private void DrawClass(LeveCatalogue catalogue, LeveSnapshot snapshot, float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        var job = Settings.Job;
        var jobs = LeveReader.Jobs;
        if (Ui.DropdownField("##levejob", SettingRows.JobName(job), L("Choose a class"), Math.Min(Ui.CardInnerWidth, 340 * s), job: job))
            jobItems = jobs.Select(j => new DropdownItem(SettingRows.JobName(j), Job: j)).ToList();
        var pick = Ui.DropdownList("##levejob", jobItems, Array.IndexOf(jobs, job), L("Choose a class"));
        if (pick >= 0)
        {
            Settings.Job = jobs[pick];
            Config.Save();
            module.ReadSoon();
        }
        ImGui.Dummy(new Vector2(0, 4 * s));
        Ui.StatRow(AllowanceStats(snapshot, snapshot.Job == job ? snapshot.Levels.GetValueOrDefault(job) : -1));
        ImGui.Dummy(new Vector2(0, 8 * s));
        using (Ui.F.Strong.Push()) Ui.Text(L("Bands"));
        Ui.Wrapped(L("Leves by level, ten levels to a band, with the counter that offers them."), Palette.TextMuted);
        if (snapshot.Job != job || snapshot.Bands.Count == 0 && catalogue.Listings.Any(l => l.Leve.Job == job))
        {
            Ui.Wrapped(L("Reading…"), Palette.TextMuted);
            Ui.EndCard();
            return;
        }
        var level = snapshot.Levels.GetValueOrDefault(job);
        if (snapshot.Bands.Count == 0) Ui.Wrapped(L("This class has no delivery leves."), Palette.TextMuted);
        var busy = module.Run.Active || module.Run.State != null;
        foreach (var band in snapshot.Bands)
        {
            ImGui.PushID(band.Band);
            var runnable = band.Doable > 0 && level > 0;
            var label = L($"Run band {LeveBands.Label(band.Band)}");
            var buttonW = runnable ? Ui.ButtonWidth(label, FontAwesomeIcon.Play) + 8 * s : 0;
            // Bands that can be run show what to check first; the rest stay folded.
            var open = band.Doable > 0 != flippedBands.Contains(band.Band);
            var counters = string.Join(" · ", band.Counters.Select(c => CounterName(catalogue, c)).Where(n => n.Length > 0));
            var chip = band.Ready > 0 ? new RowChip(L($"{band.Ready} ready"), Palette.Good, FontAwesomeIcon.BoxOpen)
                : band.Doable > 0 ? new RowChip(L($"{band.Doable} of {band.Total}"), Palette.Accent)
                : new RowChip(L($"0 of {band.Total}"), Palette.TextMuted);
            var at = Ui.ListRow(RowLead.Of(FontAwesomeIcon.LayerGroup, band.Doable > 0 ? Palette.Accent : Palette.TextMuted),
                L($"Level {LeveBands.Label(band.Band)}"), counters.Length > 0 ? counters : null, chip, actions: buttonW + 30 * s, done: band.Doable == 0);
            Ui.AtRowEnd(at, () =>
            {
                if (runnable)
                {
                    ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() - new Vector2(0, 2 * s));
                    if (Ui.Button(label, Ui.Kind.Secondary, FontAwesomeIcon.Play, enabled: !busy,
                            tooltip: busy ? L("Finish or forget the run above first.")
                                : L("Every leve of this band you can do: journal leves of this class first, then the most experience per allowance, until the run's limit or the class's target on the Character page."),
                            id: $"##leveband{band.Band}"))
                        module.StartBand(job, band.Band);
                    ImGui.SameLine(0, 8 * s);
                    ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(0, 2 * s));
                }
                if (Ui.FoldButton("##fold", open) && !flippedBands.Remove(band.Band)) flippedBands.Add(band.Band);
            });
            if (open)
            {
                ImGui.Indent(44 * s);
                DrawBand(band);
                ImGui.Unindent(44 * s);
            }
            ImGui.PopID();
        }
        Ui.EndCard();
    }

    private static void DrawBand(BandRow band)
    {
        var color = band.Doable > 0 ? Palette.Text : Palette.TextMuted;
        Ui.Wrapped(band.Doable == 1 ? L($"You can take 1 of its {band.Total} leves.") : L($"You can take {band.Doable} of its {band.Total} leves."), color);
        if (band.Ready > 0) Ui.Note(FontAwesomeIcon.BoxOpen, Palette.Good, L($"For {band.Ready}, your bags hold enough for a set."));
        if (band.Probable > 0) Ui.Note(FontAwesomeIcon.QuestionCircle, Palette.Warn, L($"{band.Probable} of them are at a counter that is probably open (not confirmed yet)."));
        if (band.Unknown > 0) Ui.Note(FontAwesomeIcon.QuestionCircle, Palette.TextMuted, L($"For {band.Unknown}, Provenance can't tell yet whether their counter is open."));
        if (band.Locked > 0) Ui.Note(FontAwesomeIcon.Lock, Palette.Warn, L($"{band.Locked} wait for the counter to be unlocked."));
        if (band.Unreachable > 0) Ui.Note(FontAwesomeIcon.MapMarkerAlt, Palette.Warn, L($"{band.Unreachable} are at a counter you can't travel to yet."));
        if (band.TooHigh > 0) Ui.Note(FontAwesomeIcon.LevelUpAlt, Palette.TextMuted, L($"{band.TooHigh} are above your level."));
        if (band.NeedBook > 0) Ui.Note(FontAwesomeIcon.Book, Palette.Warn, L($"{band.NeedBook} need a master recipe book you haven't read."));
        if (band.NoRecipe > 0) Ui.Note(FontAwesomeIcon.Ban, Palette.TextMuted, L($"{band.NoRecipe} ask for items this class can't craft."));
        if (band.LargeOff > 0) Ui.Note(FontAwesomeIcon.ToggleOff, Palette.TextMuted, L($"{band.LargeOff} are large-scale leves, switched off in the settings."));
    }

    private static string CounterName(LeveCatalogue catalogue, uint counter)
        => catalogue.Counters.TryGetValue(counter, out var c) ? c.NpcName.Length > 0 ? $"{c.NpcName}, {c.PlaceName}" : c.PlaceName : "";

    // ------------------------------------------------------------------ unlocks

    private void DrawUnlocks(LeveCatalogue catalogue, LeveSnapshot snapshot, float width)
    {
        var s = Ui.S;
        var mine = catalogue.Listings.Where(l => l.Leve.Job == snapshot.Job).Select(l => l.Counter).ToHashSet();
        var statuses = snapshot.Counters.Values.Where(c => mine.Contains(c.Counter.Counter))
            .OrderBy(c => c.Counter.Level).ThenBy(c => c.Counter.Counter).ToList();
        if (statuses.Count == 0) return;
        var next = LeveUnlocks.Next(statuses);
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Counters"));
        Ui.Wrapped(next == null ? L("No counter for this class waits on a quest.") : L("Each counter opens with a quest. The next one to unlock is marked."), Palette.TextMuted);
        var busy = module.Run.Active;
        foreach (var status in statuses)
        {
            ImGui.PushID((int)status.Counter.Counter);
            var access = LeveUnlocks.Access(status.State);
            var isNext = next is { } n && n.Counter.Counter == status.Counter.Counter;
            var (icon, tint, chip) = access switch
            {
                CounterAccess.Open => (FontAwesomeIcon.CheckCircle, Palette.Good, new RowChip(L("Open"), Palette.Good, FontAwesomeIcon.Check)),
                CounterAccess.ProbablyOpen => (FontAwesomeIcon.QuestionCircle, Palette.Warn, new RowChip(L("Probably open"), Palette.Warn)),
                CounterAccess.Unknown => (FontAwesomeIcon.QuestionCircle, Palette.TextMuted, new RowChip(L("Unknown"), Palette.TextMuted)),
                _ when isNext => (FontAwesomeIcon.Unlock, Palette.Accent, new RowChip(L("Up next"), Palette.Accent, FontAwesomeIcon.Unlock)),
                _ => (FontAwesomeIcon.Lock, Palette.TextMuted, new RowChip(L("Locked"), Palette.TextMuted, FontAwesomeIcon.Lock)),
            };
            // A battle quest stays the player's: the row offers the trip to its giver instead of the unlock.
            var visit = UnlockSteps.CanVisitGiver(status);
            var label = visit ? L("Go to the quest giver") : L("Unlock");
            var glyph = visit ? FontAwesomeIcon.MapMarkerAlt : FontAwesomeIcon.Unlock;
            var buttonW = isNext || visit ? Ui.ButtonWidth(label, glyph) : 0;
            var at = Ui.ListRow(RowLead.Of(icon, tint), CounterName(catalogue, status.Counter.Counter), chip: chip, actions: buttonW);
            if (buttonW > 0)
                Ui.AtRowEnd(at, () =>
                {
                    ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() - new Vector2(0, 2 * s));
                    if (!Ui.Button(label, Ui.Kind.Secondary, glyph, enabled: !busy,
                            tooltip: busy ? L("Wait until the run under way ends.")
                                : visit ? L("Provenance travels to the quest's giver and stops there. The quest needs a battle class; the fight is yours.")
                                : L("Provenance travels, takes the quest on and plays its talking and travelling; fights and scenes stay yours.")))
                        return;
                    if (visit) module.VisitGiver(status);
                    else module.UnlockNext(next!);
                });
            if (access != CounterAccess.Open)
            {
                ImGui.Indent(44 * s);
                Ui.Wrapped(UnlockText(catalogue, status), isNext ? Palette.Text : Palette.TextMuted);
                ImGui.Unindent(44 * s);
                ImGui.Dummy(new Vector2(0, 2 * s));
            }
            ImGui.PopID();
        }
        Ui.EndCard();
    }

    private static string UnlockText(LeveCatalogue catalogue, CounterStatus status)
    {
        var quest = catalogue.QuestName(status.Quest);
        var npc = catalogue.Counters.TryGetValue(status.Counter.Counter, out var c) ? c.NpcName : "";
        var gate = status.Counter.Quests.FirstOrDefault(q => q.Quest == status.Quest);
        return status.State switch
        {
            UnlockState.Open => L("Open."),
            UnlockState.ProbablyOpen => L($"Probably open: you completed {quest}, which should open it too (not confirmed yet)."),
            UnlockState.Unknown => L("Can't tell yet: Provenance doesn't know which quest opens it."),
            UnlockState.Accepted when status.Counter.BattleTrial => L($"{quest} is under way. It needs a battle class; you do the battle part."),
            UnlockState.Accepted => L($"{quest} is under way. Follow it in your Journal."),
            UnlockState.Available => L($"Speak to {npc} for {quest}."),
            UnlockState.NeedsQuest when status.Counter.Quests.Count > 1
                => L($"One of these opens this counter: {Names(catalogue, status.Counter.Quests.Select(q => q.Quest))}. Each needs its city's main scenario quest first."),
            UnlockState.NeedsQuest when gate is { PreviousAny: true }
                => L($"{quest} needs one of these completed first: {Names(catalogue, gate.Previous)}."),
            UnlockState.NeedsQuest => L($"{quest} needs {catalogue.QuestName(status.Missing)} completed first."),
            UnlockState.NeedsLevel when gate?.Classes == UnlockClasses.WarOrMagic => L($"{quest} needs a battle class at level {status.Level}; you do the battle part."),
            UnlockState.NeedsLevel when gate?.Classes == UnlockClasses.HandOrLand => L($"{quest} needs a crafting or gathering class at level {status.Level}."),
            UnlockState.NeedsLevel => L($"{quest} needs a class at level {status.Level}."),
            UnlockState.NeedsBattleTrial => L($"{quest} needs a battle class at level {status.Level}; you do the battle part."),
            _ => "",
        };
    }

    private static string Names(LeveCatalogue catalogue, IEnumerable<uint> quests)
        => string.Join(", ", quests.Select(catalogue.QuestName).Where(n => n.Length > 0));

    // ------------------------------------------------------------------ journal

    private static void DrawJournal(LeveSnapshot snapshot, float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("In your journal"));
        if (snapshot.Journal.Count == 0)
        {
            Ui.Wrapped(L("No leves in your journal."), Palette.TextMuted);
            Ui.EndCard();
            return;
        }
        Ui.Wrapped(L($"A run with {SettingRows.JobName(snapshot.Job)} takes over its own leves and leaves the rest as they are."), Palette.TextMuted);
        var names = snapshot.Journal.GroupBy(e => e.Leve.Id).ToDictionary(g => g.Key, g => g.First().Name);
        var delivery = snapshot.Journal.Where(e => e.Leve.Job != 0).Select(e => e.Leve.Id).ToHashSet();
        var (adopted, left) = LeveAdoption.Sort(snapshot.Journal.Select(e => e.Leve), snapshot.Job, delivery.Contains);
        foreach (var leve in adopted)
            Ui.ListRow(RowLead.Of(FontAwesomeIcon.Scroll, Palette.Accent), names[leve.Id], chip: new RowChip(L("Taken over"), Palette.Good, FontAwesomeIcon.Check));
        foreach (var leve in left)
        {
            var why = leve.Reason switch
            {
                LeftReason.OtherClass => L($"It belongs to {SettingRows.JobName(leve.Leve.Job)}."),
                LeftReason.NotDelivery => L("It isn't a delivery leve."),
                _ => L("Not supported yet."),
            };
            Ui.ListRow(RowLead.Of(FontAwesomeIcon.Scroll), names[leve.Leve.Id], why, new RowChip(L("Left alone"), Palette.TextMuted), done: true);
        }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ settings

    private static bool Allowance(string label, string hint, string id, ref int value, int min, StepperLayout layout)
    {
        using var setting = Ui.Setting(label, hint);
        if (layout.Stacked)
            Ui.Wrapped(label, Palette.Text);
        else
        {
            var start = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(start + new Vector2(0, layout.LabelY));
            Ui.Text(label);
            ImGui.SetCursorScreenPos(start + new Vector2(layout.FieldX, 0));
        }
        return Ui.Stepper(id, ref value, min, MaxAllowances, layout: layout);
    }

    private void DrawSettings(float width)
    {
        var s = Ui.S;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(L("Settings"));
        var keep = L("Allowances to keep");
        var perRun = L("Allowances per run");
        var labelWidth = MathF.Max(ImGui.CalcTextSize(keep).X, ImGui.CalcTextSize(perRun).X);
        float valueWidth;
        using (Ui.F.Strong.Push()) valueWidth = ImGui.CalcTextSize(MaxAllowances.ToString()).X;
        var layout = StepperLayout.Fit(Ui.CardInnerWidth, s, labelWidth, ImGui.GetTextLineHeight(), valueWidth);
        var reserve = Settings.Reserve;
        if (Allowance(keep, L("A run never spends these."), "##levereserve", ref reserve, 0, layout))
        { Settings.Reserve = reserve; Config.Save(); }
        ImGui.Dummy(new Vector2(0, 2 * s));
        var limit = Settings.RunLimit;
        if (Allowance(perRun, L("The most one run spends."), "##leverunlimit", ref limit, 1, layout))
        { Settings.RunLimit = limit; Config.Save(); }
        ImGui.Dummy(new Vector2(0, 2 * s));
        var hq = Settings.HqForNormalSlots;
        if (Ui.Checkbox(L("Hand in high quality when normal runs short"), ref hq, L("Off: your own high-quality items never go where a leve doesn't ask for high quality. A copy the run makes for the leve that comes out high quality still goes.")))
        { Settings.HqForNormalSlots = hq; Config.Save(); }
        ImGui.Dummy(new Vector2(0, 6 * s));
        using (Ui.F.Strong.Push()) Ui.Text(L("Not tried in the game yet"));
        Ui.Note(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, L("Leave this off unless you are testing it and can send a bug report."));
        var large = Settings.LargeScale;
        if (Ui.Checkbox(L("Take large-scale leves"), ref large, L("They cost ten allowances each.")))
        { Settings.LargeScale = large; Config.Save(); }
        var along = Settings.BatchSingle;
        if (Ui.Checkbox(L("Take more leves along with a single leve"), ref along, L("At the counter, a single leve's run also takes up to five more leves of that counter and level band, the way a band run does: only ones your bags hold or Provenance can make, within the allowances above. It hands each one in after yours. Off: only the leve you picked.")))
        { Settings.BatchSingle = along; Config.Save(); }
        Ui.EndCard();
    }

    // ------------------------------------------------------------------ compact card

    Page? ICompactView.Home => this;
    CompactClaim ICompactView.Claim => new(module.Run.Active, false, LeveRun.Owner, false);

    /// <summary>The saved run the card shows (none while a counter is being unlocked).</summary>
    private LeveRunState? CompactRun => module.Run.Unlocking ? null : module.Run.State;

    CompactState ICompactView.State
    {
        get
        {
            var run = module.Run;
            var state = CompactRun;
            var refused = run.Active ? null : Refused;
            var dot = run.Active ? Palette.Accent : refused != null || state != null ? Palette.Warn : Palette.TextMuted;
            var detail = run.Active ? run.Status : refused ?? (state != null ? WaitingText(state) : run.Status);
            if (state == null) return new(dot, L("Levequests"), detail, null, "");
            var progress = LeveRunView.Progress(state, module.RunUpcoming.Count);
            return new(dot, L("Levequests"), detail, progress.Fraction, Counted(state.Band == 0, progress.Done, progress.Total, module.Snapshot is { Allowances: >= 0 } read ? read.Allowances : null));
        }
    }

    /// <summary>
    /// How far the run is, with the allowances left when they have been read, each case one whole text so every language
    /// can order its words. A band run picks each leve when it gets there: its total is an estimate.
    /// </summary>
    private static string Counted(bool sets, int done, int total, int? allowances) => (sets, total == 1, allowances) switch
    {
        (true, true, null) => L($"{done} of 1 set handed in"),
        (true, true, 1) => L($"{done} of 1 set handed in, 1 allowance left"),
        (true, true, { } n) => L($"{done} of 1 set handed in, {n} allowances left"),
        (true, false, null) => L($"{done} of {total} sets handed in"),
        (true, false, 1) => L($"{done} of {total} sets handed in, 1 allowance left"),
        (true, false, { } n) => L($"{done} of {total} sets handed in, {n} allowances left"),
        (false, true, null) => L($"{done} of 1 leve done"),
        (false, true, 1) => L($"{done} of 1 leve done, 1 allowance left"),
        (false, true, { } n) => L($"{done} of 1 leve done, {n} allowances left"),
        (false, false, null) => L($"{done} of about {total} leves done"),
        (false, false, 1) => L($"{done} of about {total} leves done, 1 allowance left"),
        (false, false, { } n) => L($"{done} of about {total} leves done, {n} allowances left"),
    };

    /// <summary>Stop while it runs; Forget and Continue (primary, last) while a stopped run waits.</summary>
    IReadOnlyList<FooterAction> ICompactView.Actions
    {
        get
        {
            var run = module.Run;
            if (run.Active)
                return [new(L("Stop"), Ui.Kind.Danger, FontAwesomeIcon.Stop, module.StopRun,
                    Tooltip: run.Unlocking ? null : L("Stops the run and keeps it, so Continue can go on from there."))];
            if (run.State == null) return [];
            return
            [
                new(L("Forget"), Ui.Kind.Ghost, FontAwesomeIcon.Times, module.ForgetRun,
                    Tooltip: L("Drops the saved run and frees its items; it changes nothing in the game.")),
                new(L("Continue"), Ui.Kind.Primary, FontAwesomeIcon.Play, module.ContinueRun,
                    Tooltip: L("Checks your journal and bags first, then goes on from where it stopped.")),
            ];
        }
    }

    /// <summary>The leve worked on and its step, the band run's likely next leves, and the run's log.</summary>
    CompactDetails ICompactView.Details
    {
        get
        {
            var run = module.Run;
            var log = RunFeed.Latest(run.Lines);
            if (CompactRun is not { } state || module.Catalogue is not { } catalogue) return CompactDetails.Empty with { Glyph = Icon, Log = log };
            CompactNow? now = null;
            // Between two leves of a band run the finished one isn't shown as the one worked on.
            if (catalogue.Leve(state.Leve) is { } entry && !state.FinishedLeves.Contains(state.Leve))
                now = new(entry.Name, run.Active ? StepText(run.Stage, state, run.Status) : Refused ?? WaitingText(state), Job: state.Job);
            var next = CompactText.First(module.RunUpcoming.Select(l => new CompactStep(l.Name, L($"level {l.Info.Level}"), Job: l.Info.Job)), RunFeed.NextSteps);
            return new(Icon, now, next, log, "", L("Likely next"));
        }
    }

    /// <summary>The run's step with the leve, then what it is doing right now.</summary>
    private static string StepText(LeveStage stage, LeveRunState state, string status)
    {
        var step = stage switch
        {
            LeveStage.Making => L("Making items"),
            LeveStage.Accepting => L("Accepting"),
            LeveStage.HandingIn => L($"Handing in set {Math.Clamp(state.ConfirmedSets + 1, 1, Math.Max(1, state.ChosenSets))} of {Math.Max(1, state.ChosenSets)}"),
            _ => "",
        };
        return step.Length == 0 ? status : status.Length == 0 ? step : $"{step} · {status}";
    }
}
