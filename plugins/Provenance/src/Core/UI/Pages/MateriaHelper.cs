using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Data;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Orders;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI.Pages;

/// <summary>
/// The meld plan for one job's gearset, in one card: the three totals before and after with their targets, the pieces to
/// change (each opening on its numbered melding order), the pieces that stay as they are folded into one line, and the
/// materia to get for the whole plan.
/// </summary>
internal sealed class MateriaHelper
{
    private static readonly uint[] Jobs = [.. ClassJobs.Crafters, .. ClassJobs.Gatherers];
    private static string[]? slotNames;
    private static string? slotLanguage;
    /// <summary>The slot names, built again only when the language changes.</summary>
    private static string[] Slots
    {
        get
        {
            var first = L("Main hand");
            if (slotNames != null && slotLanguage == first) return slotNames;
            slotLanguage = first;
            return slotNames = [first, L("Off hand"), L("Head"), L("Body"), L("Hands"), L("Waist"), L("Legs"), L("Feet"),
                L("Ears"), L("Neck"), L("Wrists"), L("Right ring"), L("Left ring")];
        }
    }
    /// <summary>Below this an advanced meld's chance shows in the warning colour.</summary>
    private const int LowChance = 25;
    private static readonly TimeSpan NoteFor = TimeSpan.FromSeconds(30);

    private bool open;
    private bool editTargets;
    private bool showKept;
    private JobStats? comparedJob;
    private MeldStats comparedTargets;
    private long budget = MeldPlanner.DefaultSearchBudget;
    private uint selected;
    /// <summary>The character <see cref="selected"/> was picked for: another character starts from its own worn or saved job.</summary>
    private ulong selectedFor;
    private int expanded = -1;
    private MeldPlan? sharedPlan;
    private readonly List<string> sharedWarnings = new();
    private IReadOnlyList<MateriaNeed> shopping = Array.Empty<MateriaNeed>();
    /// <summary>The materia on the list some exchange sells, and whether one open to the character does.</summary>
    private Dictionary<uint, bool> soldForScrips = new();
    private readonly Dictionary<int, IReadOnlyList<MeldStep>> pieceSteps = new();
    private readonly Dictionary<int, string> pieceCounts = new();
    private string totalCounts = "";
    private (string Text, bool Problem, DateTime At)? orderNote;
    private IReadOnlyList<DropdownItem>? jobOptions;

    public void Draw(CharacterProfile? profile, PlanService plans, Configuration config)
    {
        var help = L("Compare your gear's current melds with a full set of suggested replacements and advanced melds.");
        using var setting = Ui.Setting(L("Materia helper"), help);
        if (Ui.Collecting)
        {
            foreach (var d in new[] { Discipline.Hand, Discipline.Land })
            {
                var checkedJob = profile?.Job(selected);
                var visible = open && editTargets && checkedJob is { MeldGearComplete: true, MeldGear.Count: > 0 } &&
                    checkedJob.BaselineForMelds().Source is StatSource.Measured or StatSource.GearAndBase && ClassJobs.Of(selected) == d;
                var parent = profile == null ? CharacterPage.NotChecked : setting.Ref;
                var note = profile == null ? L("Choose Check character to read your gear first.") :
                    d == Discipline.Hand ? L("Open the materia helper, pick a crafter with checked stats and choose Edit stat targets.")
                    : L("Open the materia helper, pick a gatherer with checked stats and choose Edit stat targets.");
                using var reveal = Ui.Reveal(visible, parent, note);
                TargetFields(default, d, out _);
            }
            return;
        }
        if (profile == null) return;
        if (plans.Catalog is not { } catalog)
        {
            Ui.Wrapped(L("Reading game data for the materia helper…"), Palette.TextMuted);
            return;
        }
        ImGui.Dummy(new Vector2(0, 6 * Ui.S));
        using (Ui.F.Strong.Push()) Ui.Text(L("Materia helper"));
        if (Ui.Button(open ? L("Hide meld plan") : L("Plan materia melds"), Ui.Kind.Secondary))
        {
            open = !open;
            if (!open) plans.CancelMeldPlan();
        }
        if (!open) return;

        if (profile.ContentId != selectedFor)
        {
            selectedFor = profile.ContentId;
            selected = 0;
            expanded = -1;
            showKept = false;
        }
        if (selected == 0)
            selected = profile.Jobs.FirstOrDefault(j => j.WornGear)?.ClassJobId ??
                profile.Jobs.FirstOrDefault(j => j.GearsetNumber > 0)?.ClassJobId ?? Jobs[0];
        if (Ui.DropdownField("##meldjob", SettingRows.JobName(selected), L("Pick a job"),
            Math.Min(300 * Ui.S, Ui.RemainingWidth()), prefix: L("Job"), job: selected))
            jobOptions = Jobs.Select(id => new DropdownItem(SettingRows.JobName(id),
                profile.Job(id) is { GearsetNumber: > 0 } j ? L($"Gearset {j.GearsetNumber}") :
                    profile.Job(id)?.WornGear == true ? L("Currently worn") : L("No saved gearset"),
                Job: id, Keywords: ClassJobs.Abbreviation(id))).ToArray();
        var pick = Ui.DropdownList("##meldjob", jobOptions, Array.IndexOf(Jobs, selected), L("No jobs found."));
        if (pick >= 0)
        {
            selected = Jobs[pick];
            expanded = -1;
            showKept = false;
            plans.CancelMeldPlan();
        }
        if (profile.Job(selected) is not { } job || (job.GearsetNumber == 0 && !job.WornGear))
        {
            Ui.Wrapped(L("Save a gearset for this job in the game, then choose Check character."), Palette.TextMuted);
            return;
        }
        var baseline = job.BaselineForMelds();
        if (job.MeldGear == null || !job.MeldGearComplete || baseline.Source == StatSource.None)
        {
            Ui.Wrapped(job.MeldGear == null ? L("Choose Check character to read this gearset's melds.") :
                L("Some gear could not be identified. Equip this set and choose Check character."), Palette.Warn);
            return;
        }
        if (job.MeldGear.Count == 0)
        {
            Ui.Wrapped(L("This gearset has no materia slots."), Palette.TextMuted);
            return;
        }

        ImGui.Dummy(new Vector2(0, 2 * Ui.S));
        // As wide as the page up to the 760 column the other list pages use.
        Ui.BeginCard(width: MathF.Min(760 * Ui.S, ImGui.GetContentRegionAvail().X));
        DrawPlan(profile, job, baseline, plans, config, catalog);
        Ui.EndCard();
    }

    private void DrawPlan(CharacterProfile profile, JobStats job, MeldBaseline baseline, PlanService plans, Configuration config, GameCatalog catalog)
    {
        var s = Ui.S;
        var discipline = ClassJobs.Of(selected);
        var gearOnly = baseline.Source == StatSource.GearOnly;
        Header(job, discipline, enableTargets: !gearOnly);
        if (gearOnly)
            Ui.Wrapped(L("These totals cover gear only. Check a job of this kind and level without food or medicine to use personal stat targets."), Palette.Warn);
        var targets = gearOnly ? default : Targets(profile, config, discipline);
        if (!ReferenceEquals(comparedJob, job) || comparedTargets != targets)
        {
            comparedJob = job;
            comparedTargets = targets;
            budget = MeldPlanner.DefaultSearchBudget;
        }
        var task = plans.MeldPlanFor(profile, job, targets, catalog, budget);
        if (!task.IsCompletedSuccessfully)
        {
            Ui.Wrapped(task.IsFaulted ? L("The meld plan could not be calculated. Choose Check character to try again.") :
                L("Comparing melds across this gearset…"), task.IsFaulted ? Palette.Warn : Palette.TextMuted);
            return;
        }
        var plan = task.Result;
        var choices = catalog.MeldMateriaFor(discipline);
        if (!ReferenceEquals(sharedPlan, plan)) Prepare(plan, profile, catalog, choices);

        ImGui.Dummy(new Vector2(0, 4 * s));
        Totals(plan, baseline.Stats, discipline);
        if (plan.Goal is { } goal)
        {
            var needs = string.Join(L(" and "), Enumerable.Range(0, 2).Where(st => goal.Required[st] > 0)
                .Select(st => $"{goal.Required[st]:N0} {ClassJobs.StatName(discipline, st)}"));
            Ui.Wrapped(L($"{catalog.ItemName(goal.ItemId)} needs {needs}. The automatic plan uses those minimums."), Palette.TextMuted);
        }
        if (!plan.Complete)
        {
            Ui.Wrapped(L("Best set found so far. A longer comparison can check more requirements and meld combinations."), Palette.Warn);
            if (Ui.LinkButton(L("Compare more sets"), Palette.Accent)) budget = budget > long.MaxValue / 4 ? long.MaxValue : budget * 4;
        }
        var changed = plan.Items.Where(i => i.Removed != 0 || i.Added != 0).ToArray();
        if (changed.Length == 0)
        {
            ImGui.Dummy(new Vector2(0, 4 * s));
            Ui.Wrapped(plan.Complete ? L("Keep your current melds. This gear cannot improve on them for these priorities.") :
                L("The sets compared so far favour keeping your current melds."), Palette.Text);
            return;
        }
        foreach (var warning in sharedWarnings) Notice(warning);

        // The pieces to change, then the ones that stay as they are folded into one line.
        ImGui.Dummy(new Vector2(0, 8 * s));
        SubTitle(L("Pieces to change"), totalCounts);
        foreach (var item in changed) PieceRow(item, profile, catalog, choices, discipline);
        var kept = plan.Items.Where(i => i.Removed == 0 && i.Added == 0).ToArray();
        if (kept.Length > 0)
        {
            ImGui.Dummy(new Vector2(0, 2 * s));
            var label = kept.Length == 1 ? L("1 piece keeps its melds") : L($"{kept.Length} pieces keep their melds");
            if (Ui.LinkButton(label, Palette.TextMuted, showKept ? FontAwesomeIcon.AngleDown : FontAwesomeIcon.AngleRight, id: "##meldkept"))
                showKept = !showKept;
            if (showKept)
                foreach (var item in kept) PieceRow(item, profile, catalog, choices, discipline);
        }

        ImGui.Dummy(new Vector2(0, 10 * s));
        Shopping(profile, plans, config, catalog);
    }

    /// <summary>
    /// Works out once per plan what doesn't change from frame to frame: the shopping list, the counts, and what the plan
    /// would do to other jobs that wear the same pieces.
    /// </summary>
    private void Prepare(MeldPlan plan, CharacterProfile profile, GameCatalog catalog, IReadOnlyList<MeldMateria> choices)
    {
        sharedPlan = plan;
        shopping = MeldSteps.Shopping(plan.Items, choices);
        soldForScrips = shopping.Where(n => catalog.Exchanges.For(n.ItemId).Count > 0)
            .ToDictionary(n => n.ItemId, n => catalog.Exchanges.For(n.ItemId).Any(o => ShopAccess.Lock(o.Gate) == null));
        totalCounts = CountText(MeldSteps.Count(plan.Items));
        pieceSteps.Clear();
        pieceCounts.Clear();
        foreach (var item in plan.Items)
        {
            pieceSteps[item.Piece.Slot] = MeldSteps.Of(item, choices);
            pieceCounts[item.Piece.Slot] = CountText(MeldSteps.Count(item));
        }
        sharedWarnings.Clear();
        foreach (var jobWithTarget in profile.Jobs.Where(j => j.ClassJobId != selected && j.MeldGearComplete &&
                     j.MeldGear != null && profile.MeldTargets.ContainsKey(j.ClassJobId)))
        {
            var snapshot = jobWithTarget.BaselineForMelds();
            if (snapshot.Source is not (StatSource.Measured or StatSource.GearAndBase)) continue;
            var other = ClassJobs.Of(jobWithTarget.ClassJobId);
            var (low, high) = plan.SharedChange(jobWithTarget.MeldGear!, catalog.MeldMateriaFor(other));
            var target = profile.MeldTargets[jobWithTarget.ClassJobId];
            for (var stat = 0; stat < 3; stat++)
            {
                var after = snapshot.Stats[stat] + low[stat];
                if (low[stat] >= 0 || after >= target[stat]) continue;
                var abbreviation = ClassJobs.Abbreviation(jobWithTarget.ClassJobId);
                var statName = ClassJobs.StatName(other, stat);
                sharedWarnings.Add(low[stat] == high[stat]
                    ? L($"With the full set of changes, {abbreviation} {statName} would fall to {after:N0}, below its target of {target[stat]:N0}.")
                    : L($"With the full set of changes, {abbreviation} {statName} could fall as low as {after:N0}, below its target of {target[stat]:N0}."));
            }
        }
    }

    /// <summary>The gearset's name with an info icon explaining the priorities, and "Edit stat targets" at the right.</summary>
    private void Header(JobStats job, Discipline discipline, bool enableTargets)
    {
        var s = Ui.S;
        var start = ImGui.GetCursorScreenPos();
        var width = Ui.CardInnerWidth;
        var name = job.GearsetNumber == 0 ? L("Currently worn gear")
            : job.WornGear ? L($"Gearset {job.GearsetNumber} · {job.GearsetName} · currently worn") : L($"Gearset {job.GearsetNumber} · {job.GearsetName}");
        var link = editTargets ? L("Hide stat targets") : L("Edit stat targets");
        var linkSize = enableTargets ? Ui.LinkButtonSize(link, FontAwesomeIcon.Bullseye) : Vector2.Zero;
        float lineH;
        using (Ui.F.Strong.Push())
        {
            lineH = ImGui.GetTextLineHeight();
            var room = width - linkSize.X - 40 * s;
            ImGui.TextColored(Palette.Text, Ui.Fit(name, MathF.Max(40 * s, room)));
        }
        ImGui.SameLine(0, 8 * s);
        ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X, start.Y + (lineH - Ui.IconSize(FontAwesomeIcon.InfoCircle, true).Y) / 2));
        Ui.Icon(FontAwesomeIcon.InfoCircle, Palette.TextMuted, small: true);
        var weights = MeldPlanner.Weights(selected);
        var meaning = discipline == Discipline.Hand ? L("Craftsmanship increases progress, Control increases quality and CP pays for crafting actions.") :
            selected == 18 ? L("Gathering helps land fish, Perception helps with large catches and GP pays for fishing actions.") :
            L("Gathering helps you gather successfully, Perception helps with Gatherer's Boon and GP pays for gathering actions.");
        Ui.Tooltip(meaning + "\n\n" + L($"For {SettingRows.JobName(selected)}, each point of {ClassJobs.StatName(discipline, 0)} counts as {weights.Primary}, {ClassJobs.StatName(discipline, 1)} as {weights.Secondary}, and {ClassJobs.StatName(discipline, 2)} as {weights.Points}. Your targets take priority. After them, a change has to be worth the materia it can be expected to use up: failed advanced melds and removed materia that doesn't come back."));
        if (enableTargets)
        {
            ImGui.SetCursorScreenPos(new Vector2(start.X + width - linkSize.X, start.Y + (lineH - linkSize.Y) / 2));
            if (Ui.LinkButton(link, Palette.Accent, FontAwesomeIcon.Bullseye,
                    L("Set the unbuffed total to aim for in each stat. Without one, the plan follows the priorities in the info tip."), "##meldtargets"))
                editTargets = !editTargets;
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + MathF.Max(lineH, linkSize.Y) + 6 * s));
        ImGui.Dummy(Vector2.Zero);
    }

    private MeldStats Targets(CharacterProfile profile, Configuration config, Discipline discipline)
    {
        var targets = profile.MeldTargets.GetValueOrDefault(selected);
        if (!editTargets) return targets;
        Ui.Wrapped(L("Set an unbuffed total for each stat you want to prioritise. Zero uses the automatic priority."), Palette.TextMuted);
        var edited = TargetFields(targets, discipline, out var finished);
        if (edited != targets)
        {
            if (edited == default) profile.MeldTargets.Remove(selected);
            else profile.MeldTargets[selected] = edited;
        }
        // The plan follows every digit; saving waits for the end of the edit, as it writes the whole settings file.
        if (finished) config.Save();
        return edited;
    }

    /// <param name="finished">An edit in one of the fields ended this frame (the field was left, + or - let go).</param>
    private static MeldStats TargetFields(MeldStats targets, Discipline discipline, out bool finished)
    {
        finished = false;
        for (var stat = 0; stat < 3; stat++)
        {
            var name = ClassJobs.StatName(discipline, stat);
            using var field = Ui.Setting(L($"{name} meld target"), L($"The unbuffed {name} total to aim for when planning materia."));
            if (Ui.Collecting) continue;
            var value = targets[stat];
            ImGui.SetNextItemWidth(Math.Min(150 * Ui.S, Ui.RemainingWidth()));
            if (ImGui.InputInt(name + "##meldtarget", ref value, 1, 10))
                targets = targets.With(stat, Math.Clamp(value, 0, 99_999));
            finished |= ImGui.IsItemDeactivatedAfterEdit();
        }
        return targets;
    }

    /// <summary>
    /// Three equal columns: the planned total over the stat's name, the change from today's total, and the target as a
    /// chip ("Target 3,240 met" or "120 short of 3,240").
    /// </summary>
    private static void Totals(MeldPlan plan, MeldStats before, Discipline discipline)
    {
        var s = Ui.S;
        var start = ImGui.GetCursorScreenPos();
        var column = Ui.CardInnerWidth / 3;
        var bottom = start.Y;
        for (var stat = 0; stat < 3; stat++)
        {
            ImGui.SetCursorScreenPos(start + new Vector2(column * stat, 0));
            ImGui.BeginGroup();
            var after = plan.After[stat];
            var target = plan.Targets[stat];
            var shortfall = target - after;
            Ui.Stat($"{after:N0}", ClassJobs.StatName(discipline, stat), shortfall > 0 ? Palette.Warn : null);
            var change = after - before[stat];
            using (Ui.F.Small.Push())
            {
                if (change == 0) ImGui.TextColored(Palette.TextMuted, L("No change"));
                else
                {
                    ImGui.TextColored(change > 0 ? Palette.Good : Palette.Warn, $"{change:+#,0;-#,0}");
                    ImGui.SameLine(0, 4 * s);
                    ImGui.TextColored(Palette.TextMuted, L($"from {before[stat]:N0}"));
                }
            }
            if (target > 0)
            {
                ImGui.Dummy(new Vector2(0, 0));
                if (shortfall > 0) Ui.Chip(L($"{shortfall:N0} short of {target:N0}"), Palette.Warn, FontAwesomeIcon.ExclamationTriangle);
                else Ui.Chip(L($"Target {target:N0} met"), Palette.Good, FontAwesomeIcon.Check);
            }
            ImGui.EndGroup();
            bottom = MathF.Max(bottom, ImGui.GetItemRectMax().Y);
        }
        ImGui.SetCursorScreenPos(new Vector2(start.X, bottom + 8 * s));
        ImGui.Dummy(Vector2.Zero);
    }

    /// <summary>A Strong heading with a muted note after it on the same line.</summary>
    private static void SubTitle(string title, string? note = null)
    {
        using (Ui.F.Strong.Push()) Ui.Text(title);
        if (string.IsNullOrEmpty(note)) return;
        ImGui.SameLine(0, 10 * Ui.S);
        using (Ui.F.Small.Push())
        {
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + 2 * Ui.S);
            ImGui.TextColored(Palette.TextMuted, Ui.Fit(note, Ui.RemainingWidth()));
        }
    }

    private static void Notice(string text)
    {
        Ui.Icon(FontAwesomeIcon.ExclamationTriangle, Palette.Warn, small: true);
        ImGui.SameLine(0, 8 * Ui.S);
        Ui.Wrapped(text, Palette.Warn);
    }

    /// <summary>"12 melds, 3 removals, 5 advanced", leaving out what is zero.</summary>
    private static string CountText(MeldCount count)
    {
        var parts = new List<string>();
        if (count.Melds > 0) parts.Add(count.Melds == 1 ? L("1 meld") : L($"{count.Melds} melds"));
        if (count.Removals > 0) parts.Add(count.Removals == 1 ? L("1 removal") : L($"{count.Removals} removals"));
        if (count.Advanced > 0) parts.Add(L($"{count.Advanced} advanced"));
        return string.Join(L(", "), parts);
    }

    private void PieceRow(ItemMeldPlan item, CharacterProfile profile, GameCatalog catalog, IReadOnlyList<MeldMateria> choices, Discipline discipline)
    {
        var s = Ui.S;
        var p = item.Piece;
        var slot = p.Slot >= 0 && p.Slot < Slots.Length ? Slots[p.Slot] : L("Gear");
        var title = $"{slot} · {catalog.ItemName(p.ItemId)}";
        var unchanged = item.Removed == 0 && item.Added == 0;
        if (unchanged)
        {
            Ui.ListRow(RowLead.Item(catalog.ItemIcon(p.ItemId), p.Hq), title, chip: new RowChip(L("No change"), Palette.TextMuted), done: true);
            return;
        }
        var gains = string.Join("  ·  ", Enumerable.Range(0, 3).Where(st => item.Gain[st] != 0)
            .Select(st => $"{ClassJobs.StatName(discipline, st)} {item.Gain[st]:+#,0;-#,0}"));
        var open = expanded == p.Slot;
        var at = Ui.ListRow(RowLead.Item(catalog.ItemIcon(p.ItemId), p.Hq), title, gains.Length > 0 ? gains : null,
            value: pieceCounts.GetValueOrDefault(p.Slot), actions: 30 * s);
        Ui.AtRowEnd(at, () =>
        {
            if (Ui.IconButton("##meldpiece" + p.Slot, open ? FontAwesomeIcon.AngleDown : FontAwesomeIcon.AngleRight,
                    open ? L("Hide the melding order") : L("Show the melding order")))
                expanded = open ? -1 : p.Slot;
        });
        if (!open) return;

        var shared = profile.Jobs.Where(j => j.ClassJobId != selected && j.MeldGear?.Any(p.MayBeSameCopy) == true)
            .Select(j => ClassJobs.Abbreviation(j.ClassJobId)).ToArray();
        var indent = 44 * s;
        ImGui.Indent(indent);
        try
        {
            if (shared.Length > 0)
                Notice(L($"This piece may also be worn by {string.Join(", ", shared)}. Changing it affects every job that wears it."));
            if (item.Kept > 0)
                Ui.Wrapped(item.Kept == 1 ? L("Keeps the meld in slot 1.") : L($"Keeps the melds in slots 1 to {item.Kept}."), Palette.TextMuted);
            var number = 0;
            foreach (var step in pieceSteps.GetValueOrDefault(p.Slot) ?? MeldSteps.Of(item, choices))
                if (step.Kind != MeldStepKind.Keep) StepRow(++number, step, catalog);
            ImGui.Dummy(new Vector2(0, 4 * s));
        }
        finally { ImGui.Unindent(indent); }
    }

    /// <summary>One numbered step: the number, the materia's icon, what to do, and for advanced melds the chance as a chip.</summary>
    private static void StepRow(int number, MeldStep step, GameCatalog catalog)
    {
        var s = Ui.S;
        var start = ImGui.GetCursorScreenPos();
        var width = Ui.RemainingWidth();
        var h = 26 * s;
        var dl = ImGui.GetWindowDrawList();
        var name = catalog.ItemName(step.ItemId);
        var text = step.Kind == MeldStepKind.Remove ? L($"Remove {name} from slot {step.Slot + 1}") : L($"Meld {name} into slot {step.Slot + 1}");
        string? chip = null;
        var chipColor = Palette.TextMuted;
        string tip;
        if (step.Kind == MeldStepKind.Remove)
        {
            tip = step.Chance >= 100 ? L("Removing costs nothing, and this materia always comes back to your bags.")
                : L($"Removing costs nothing, but this materia comes back only {step.Chance}% of the time; otherwise it is lost.");
            if (step.Chance < 100) (chip, chipColor) = (L($"{step.Chance}% comes back"), Palette.Warn);
        }
        else if (step.Advanced)
        {
            tip = L($"An advanced meld: it succeeds {step.Chance}% of the time, and each failed try uses up the materia.");
            (chip, chipColor) = (L($"{step.Chance}% chance"), step.Chance < LowChance ? Palette.Warn : Palette.TextMuted);
        }
        else tip = L("A guaranteed meld: it always succeeds.");

        float smallH, bodyH = ImGui.GetTextLineHeight();
        using (Ui.F.Small.Push())
        {
            smallH = ImGui.GetTextLineHeight();
            var n = number.ToString();
            dl.AddText(new Vector2(start.X + 16 * s - ImGui.CalcTextSize(n).X, start.Y + (h - smallH) / 2), Palette.U32(Palette.TextMuted), n);
        }
        var iconD = 20 * s;
        Ui.DrawItemIcon(dl, catalog.ItemIcon(step.ItemId), new Vector2(start.X + 24 * s, start.Y + (h - iconD) / 2), iconD);
        var textX = start.X + 24 * s + iconD + 10 * s;
        var chipW = chip != null ? Ui.ChipWidth(chip) : 0;
        var textRoom = MathF.Max(20 * s, start.X + width - textX - (chipW > 0 ? chipW + 10 * s : 0));
        var shown = Ui.Fit(text, textRoom);
        dl.AddText(new Vector2(textX, start.Y + (h - bodyH) / 2), Palette.U32(step.Kind == MeldStepKind.Remove ? Palette.TextMuted : Palette.Text), shown);
        if (chip != null)
        {
            ImGui.SetCursorScreenPos(new Vector2(start.X + width - chipW, start.Y + (h - 20 * s) / 2));
            Ui.Chip(chip, chipColor);
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(width, h));
        if (ImGui.IsItemHovered()) Ui.ShowTooltip(shown == text ? tip : text + "\n\n" + tip);
    }

    /// <summary>
    /// Each materia the plan melds: how many, how many you have, how many to get (with the expected failures of advanced
    /// melds), and a way to put the missing ones on the order when a scrip exchange sells them. When the materia in the
    /// bags moved since the check that read the gear, the list would be off: it asks for a new check instead.
    /// </summary>
    private void Shopping(CharacterProfile profile, PlanService plans, Configuration config, GameCatalog catalog)
    {
        if (shopping.Count == 0) return;
        var owned = plans.Owned;
        var start = ImGui.GetCursorScreenPos();
        SubTitle(L("Materia to get"));
        if (MeldSteps.Changed(shopping, profile.MateriaAtCheck, owned))
        {
            Ui.Wrapped(L("Your materia changed since your character was last checked, so the plan and this list may be off. Check again to bring them up to date."), Palette.TextMuted);
            if (Ui.Button(L("Check again"), Ui.Kind.Secondary, FontAwesomeIcon.UserCheck, id: "##meldcheck")) plans.CheckCharacter();
            return;
        }
        // Those only a closed exchange sells don't offer the button; when others do, they go along to be named with what they need.
        var missing = shopping.Where(n => soldForScrips.ContainsKey(n.ItemId) && n.ToGet(owned.GetValueOrDefault(n.ItemId)) > 0).ToArray();
        if (missing.Any(n => soldForScrips[n.ItemId]))
        {
            var after = ImGui.GetCursorScreenPos();
            var label = L("Add missing materia to the order");
            var size = Ui.LinkButtonSize(label, FontAwesomeIcon.Plus);
            float lineH;
            using (Ui.F.Strong.Push()) lineH = ImGui.GetTextLineHeight();
            ImGui.SetCursorScreenPos(new Vector2(start.X + Ui.CardInnerWidth - size.X, start.Y + (lineH - size.Y) / 2));
            if (Ui.LinkButton(label, Palette.Accent, FontAwesomeIcon.Plus,
                    L("Puts the materia still missing that a scrip exchange sells on the order. The run earns the scrips with collectables if needed, then buys them; you meld them yourself."),
                    "##meldorder"))
                AddToOrder(missing, plans, config, catalog);
            ImGui.SetCursorScreenPos(after);
            ImGui.Dummy(Vector2.Zero);
        }
        if (orderNote is { } note)
        {
            if (DateTime.UtcNow - note.At > NoteFor) orderNote = null;
            else Ui.Wrapped(note.Text, note.Problem ? Palette.Warn : Palette.Accent);
        }
        foreach (var need in shopping)
        {
            var have = owned.GetValueOrDefault(need.ItemId);
            var get = need.ToGet(have);
            var detail = L($"{need.Count} to meld · you have {have:N0}");
            if (need.Extra > 0) detail += L($" · +~{need.Extra} for failed advanced melds");
            if (need.Returned > 0) detail += L($" · {need.Returned} back from removals");
            Ui.ListRow(RowLead.Item(catalog.ItemIcon(need.ItemId)), catalog.ItemName(need.ItemId), detail,
                value: get > 0 ? L($"Get {get:N0}") : L("Enough"), valueColor: get > 0 ? Palette.Warn : Palette.Good);
        }
        Ui.Wrapped(L("\"You have\" counts the places ticked under Settings, General, Items you already have. Advanced melds can fail and use up materia, so the list adds what they can be expected to cost."), Palette.TextMuted);
    }

    /// <summary>
    /// Puts what is still missing on the order as a one-off amount ("make more", like the page's other buys), raising a
    /// line that asks for too little, leaving out what a run can't get by itself, and says what happened.
    /// </summary>
    private void AddToOrder(IReadOnlyList<MateriaNeed> needs, PlanService plans, Configuration config, GameCatalog catalog)
    {
        var owned = plans.Owned;
        var onOrder = new Dictionary<uint, int>();
        foreach (var line in config.Order.Lines.Where(l => l.Quantity > 0))
            onOrder[line.ItemId] = onOrder.GetValueOrDefault(line.ItemId) + (line.Mode == OrderMode.RestockTo
                ? Math.Max(0, line.Quantity - owned.GetValueOrDefault(line.ItemId)) : line.Quantity);
        var added = 0;
        var skipped = new List<string>();
        foreach (var (id, amount) in MeldSteps.ForOrder(needs, owned, onOrder))
        {
            if (plans.BookBlocker(id) is { } why) { skipped.Add($"{catalog.ItemName(id)} ({why})"); continue; }
            config.Order.Add(id, amount, 0, false);
            added++;
        }
        if (added > 0)
        {
            config.Save();
            plans.Invalidate();
        }
        var text = added switch
        {
            0 when skipped.Count == 0 => L("The order already asks for enough of this materia."),
            0 => L("Nothing added."),
            1 => L("Added 1 materia to the order."),
            _ => L($"Added {added} materia to the order."),
        };
        if (skipped.Count > 0) text += L($" Left out {skipped.Count}, which a run can't get: {string.Join("; ", skipped)}.");
        orderNote = (text, skipped.Count > 0, DateTime.UtcNow);
    }
}
