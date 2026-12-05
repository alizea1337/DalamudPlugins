using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Data;
using Provenance.Core.Logic.Character;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI.Pages;

internal sealed class MateriaHelper
{
    private static readonly uint[] Jobs = [.. ClassJobs.Crafters, .. ClassJobs.Gatherers];
    private static string[] Slots => [L("Main hand"), L("Off hand"), L("Head"), L("Body"), L("Hands"), L("Waist"), L("Legs"), L("Feet"),
        L("Ears"), L("Neck"), L("Wrists"), L("Right ring"), L("Left ring")];
    private bool open;
    private bool editTargets;
    private JobStats? comparedJob;
    private MeldStats comparedTargets;
    private long budget = MeldPlanner.DefaultSearchBudget;
    private uint selected;
    private int expanded = -1;
    private MeldPlan? sharedPlan;
    private readonly List<string> sharedWarnings = new();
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
                TargetFields(default, d);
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

        var discipline = ClassJobs.Of(selected);
        Ui.Wrapped(job.GearsetNumber == 0 ? L("Currently worn gear")
            : job.WornGear ? L($"Gearset {job.GearsetNumber} · {job.GearsetName} · currently worn") : L($"Gearset {job.GearsetNumber} · {job.GearsetName}"), Palette.TextMuted);
        var gearOnly = baseline.Source == StatSource.GearOnly;
        if (gearOnly)
            Ui.Wrapped(L("These totals cover gear only. Check a job of this kind and level without food or medicine to use personal stat targets."), Palette.Warn);
        var weights = MeldPlanner.Weights(selected);
        Ui.Wrapped(L($"For {SettingRows.JobName(selected)}, each point of {ClassJobs.StatName(discipline, 0)} counts as {weights.Primary}, {ClassJobs.StatName(discipline, 1)} as {weights.Secondary}, and {ClassJobs.StatName(discipline, 2)} as {weights.Points}. Your targets take priority. Equal results favour keeping your melds."), Palette.TextMuted);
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
        if (plan.Goal is { } goal)
        {
            var needs = string.Join(L(" and "), Enumerable.Range(0, 2).Where(s => goal.Required[s] > 0)
                .Select(s => $"{goal.Required[s]:N0} {ClassJobs.StatName(discipline, s)}"));
            Ui.Wrapped(L($"{catalog.ItemName(goal.ItemId)} needs {needs}. The automatic plan uses those minimums."), Palette.Text);
        }
        else Ui.Wrapped(discipline == Discipline.Hand ? L("Craftsmanship increases progress, Control increases quality and CP pays for crafting actions.") :
            selected == 18 ? L("Gathering helps land fish, Perception helps with large catches and GP pays for fishing actions.") :
            L("Gathering helps you gather successfully, Perception helps with Gatherer's Boon and GP pays for gathering actions."), Palette.TextMuted);
        if (!plan.Complete)
        {
            Ui.Wrapped(L("Best set found so far. A longer comparison can check more requirements and meld combinations."), Palette.Warn);
            if (Ui.LinkButton(L("Compare more sets"), Palette.Accent)) budget = budget > long.MaxValue / 4 ? long.MaxValue : budget * 4;
        }
        targets = plan.Targets;
        for (var stat = 0; stat < 3; stat++)
        {
            var shortfall = targets[stat] - plan.After[stat];
            Ui.Wrapped($"{ClassJobs.StatName(discipline, stat)}   {baseline.Stats[stat]:N0} → {plan.After[stat]:N0}" +
                (targets[stat] <= 0 ? "" : shortfall > 0 ? L($"   ·   target {targets[stat]:N0} ({shortfall:N0} short)") : L($"   ·   target {targets[stat]:N0} met")),
                shortfall > 0 ? Palette.Warn : Palette.Text);
        }
        if (plan.Items.All(i => i.Removed == 0 && i.Added == 0))
        {
            Ui.Wrapped(plan.Complete ? L("Keep your current melds. This gear cannot improve on them for these priorities.") :
                L("The sets compared so far favour keeping your current melds."), Palette.Text);
            return;
        }
        if (!ReferenceEquals(sharedPlan, plan))
        {
            sharedPlan = plan;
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
        foreach (var warning in sharedWarnings) Ui.Wrapped(warning, Palette.Warn);
        Ui.Wrapped(L("Choose a piece to see the melding order. Advanced melds can fail and consume materia."), Palette.TextMuted);
        foreach (var item in plan.Items)
            if (item.Removed != 0 || item.Added != 0) DrawItem(item, profile, catalog, discipline);
    }

    private MeldStats Targets(CharacterProfile profile, Configuration config, Discipline discipline)
    {
        var targets = profile.MeldTargets.GetValueOrDefault(selected);
        if (Ui.LinkButton(editTargets ? L("Hide stat targets") : L("Edit stat targets"), Palette.Accent)) editTargets = !editTargets;
        if (!editTargets) return targets;
        Ui.Wrapped(L("Set an unbuffed total for each stat you want to prioritise. Zero uses the automatic priority."), Palette.TextMuted);
        var edited = TargetFields(targets, discipline);
        if (edited != targets)
        {
            if (edited == default) profile.MeldTargets.Remove(selected);
            else profile.MeldTargets[selected] = edited;
            config.Save();
        }
        return edited;
    }

    private static MeldStats TargetFields(MeldStats targets, Discipline discipline)
    {
        for (var stat = 0; stat < 3; stat++)
        {
            var name = ClassJobs.StatName(discipline, stat);
            using var field = Ui.Setting(L($"{name} meld target"), L($"The unbuffed {name} total to aim for when planning materia."));
            if (Ui.Collecting) continue;
            var value = targets[stat];
            ImGui.SetNextItemWidth(Math.Min(150 * Ui.S, Ui.RemainingWidth()));
            if (ImGui.InputInt(name + "##meldtarget", ref value, 1, 10))
                targets = targets.With(stat, Math.Clamp(value, 0, 99_999));
        }
        return targets;
    }

    private void DrawItem(ItemMeldPlan item, CharacterProfile profile, GameCatalog catalog, Discipline discipline)
    {
        var p = item.Piece;
        var slot = p.Slot >= 0 && p.Slot < Slots.Length ? Slots[p.Slot] : L("Gear");
        var label = $"{slot} · {catalog.ItemName(p.ItemId)}" + (p.Hq ? " (HQ)" : "");
        var fits = Ui.Fit(label, Math.Max(1, Ui.RemainingWidth() - 42 * Ui.S));
        if (Ui.LinkButton(fits, Palette.Accent, expanded == p.Slot ? FontAwesomeIcon.AngleDown : FontAwesomeIcon.AngleRight,
                fits == label ? null : label, "##meldpiece" + p.Slot))
            expanded = expanded == p.Slot ? -1 : p.Slot;
        var gains = Enumerable.Range(0, 3).Where(s => item.Gain[s] != 0)
            .Select(s => $"{ClassJobs.StatName(discipline, s)} {item.Gain[s]:+0;-0}");
        Ui.Wrapped(string.Join("  ·  ", gains), Palette.Text);
        if (expanded != p.Slot) return;

        var shared = profile.Jobs.Where(j => j.ClassJobId != selected && j.MeldGear?.Any(p.MayBeSameCopy) == true)
            .Select(j => ClassJobs.Abbreviation(j.ClassJobId)).ToArray();
        if (shared.Length > 0)
            {
            var sharers = string.Join(", ", shared);
            Ui.Wrapped(L($"This piece may also be worn by {sharers}. Changing it affects every job that wears it."), Palette.Warn);
        }
        if (item.Removed > 0)
            Ui.Wrapped(L($"Retrieve materia from slot {p.Current.Length} back to slot {item.Kept + 1}. Retrieval can lose materia."), Palette.Warn);
        var choices = catalog.MeldMateriaFor(discipline);
        for (var i = 0; i < item.Melds.Length; i++)
        {
            var id = item.Melds[i];
            var name = catalog.ItemName(id);
            var action = i < item.Kept ? L($"Keep {name}") : i >= p.Current.Length ? L($"Meld {name}") :
                p.Current[i] == id ? L($"Re-meld {name}") : L($"Replace {catalog.ItemName(p.Current[i])} with {name}");
            var advanced = i >= p.Guaranteed;
            var chance = advanced && i >= item.Kept ? choices.FirstOrDefault(m => m.ItemId == id)?.Chance(p, i) : null;
            Ui.Wrapped(L($"Slot {i + 1}   {action}") + (!advanced ? L(" · guaranteed") : chance.HasValue ? L($" · advanced, {chance}% chance") : L(" · advanced")),
                Palette.Text);
        }
    }
}
