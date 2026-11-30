using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Data;
using Provenance.Core.Logic.Character;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI.Pages;

internal sealed class MateriaHelper
{
    private static readonly uint[] Jobs = [.. ClassJobs.Crafters, .. ClassJobs.Gatherers];
    private static readonly string[] Slots = ["Main hand", "Off hand", "Head", "Body", "Hands", "Waist", "Legs", "Feet",
        "Ears", "Neck", "Wrists", "Right ring", "Left ring"];
    private bool open;
    private bool editTargets;
    private JobStats? comparedJob;
    private MeldStats comparedTargets;
    private long budget = MeldPlanner.DefaultSearchBudget;
    private uint selected;
    private int expanded = -1;
    private IReadOnlyList<DropdownItem>? jobOptions;

    public void Draw(CharacterProfile? profile, PlanService plans, Configuration config)
    {
        const string help = "Compare your gear's current melds with a full set of suggested replacements and advanced melds.";
        using var setting = Ui.Setting("Materia helper", help);
        if (Ui.Collecting)
        {
            foreach (var d in new[] { Discipline.Hand, Discipline.Land })
            {
                var checkedJob = profile?.Job(selected);
                var visible = open && editTargets && checkedJob?.MeldGearComplete == true &&
                    checkedJob.BaselineForMelds().Source is StatSource.Measured or StatSource.GearAndBase && ClassJobs.Of(selected) == d;
                using var reveal = Ui.Reveal(visible, setting.Ref, $"Open the materia helper, pick a {(d == Discipline.Hand ? "crafter" : "gatherer")} with checked stats and choose Edit stat targets.");
                TargetFields(default, d);
            }
            return;
        }
        if (profile == null || plans.Catalog is not { } catalog) return;
        ImGui.Dummy(new Vector2(0, 6 * Ui.S));
        using (Ui.F.Strong.Push()) Ui.Text("Materia helper");
        if (Ui.Button(open ? "Hide meld plan" : "Plan materia melds", Ui.Kind.Secondary))
        {
            open = !open;
            if (!open) plans.CancelMeldPlan();
        }
        if (!open) return;

        if (selected == 0)
            selected = profile.Jobs.FirstOrDefault(j => j.WornGear)?.ClassJobId ??
                profile.Jobs.FirstOrDefault(j => j.GearsetNumber > 0)?.ClassJobId ?? Jobs[0];
        if (Ui.DropdownField("##meldjob", SettingRows.JobName(selected), "Pick a job",
            Math.Min(300 * Ui.S, Ui.RemainingWidth()), prefix: "Job", job: selected))
            jobOptions = Jobs.Select(id => new DropdownItem(SettingRows.JobName(id),
                profile.Job(id) is { GearsetNumber: > 0 } j ? $"Gearset {j.GearsetNumber}" :
                    profile.Job(id)?.WornGear == true ? "Currently worn" : "No saved gearset",
                Job: id, Keywords: ClassJobs.Abbreviation(id))).ToArray();
        var pick = Ui.DropdownList("##meldjob", jobOptions, Array.IndexOf(Jobs, selected), "No jobs found.");
        if (pick >= 0)
        {
            selected = Jobs[pick];
            expanded = -1;
            plans.CancelMeldPlan();
        }
        if (profile.Job(selected) is not { } job || (job.GearsetNumber == 0 && !job.WornGear))
        {
            Ui.Wrapped("Save a gearset for this job in the game, then choose Check character.", Palette.TextMuted);
            return;
        }
        var baseline = job.BaselineForMelds();
        if (job.MeldGear == null || !job.MeldGearComplete || baseline.Source == StatSource.None)
        {
            Ui.Wrapped(job.MeldGear == null ? "Choose Check character to read this gearset's melds." :
                "Some gear could not be identified. Equip this set and choose Check character.", Palette.Warn);
            return;
        }
        if (job.MeldGear.Count == 0)
        {
            Ui.Wrapped("This gearset has no materia slots.", Palette.TextMuted);
            return;
        }

        var discipline = ClassJobs.Of(selected);
        Ui.Wrapped(job.GearsetNumber == 0 ? "Currently worn gear" :
            $"Gearset {job.GearsetNumber} · {job.GearsetName}" + (job.WornGear ? " · currently worn" : ""), Palette.TextMuted);
        var gearOnly = baseline.Source == StatSource.GearOnly;
        if (gearOnly)
            Ui.Wrapped("These totals cover gear only. Check a job of this kind and level without food or medicine to use personal stat targets.", Palette.Warn);
        var weights = MeldPlanner.Weights(selected);
        Ui.Wrapped($"For {SettingRows.JobName(selected)}, each point of {ClassJobs.StatName(discipline, 0)} counts as {weights.Primary}, " +
            $"{ClassJobs.StatName(discipline, 1)} as {weights.Secondary}, and {ClassJobs.StatName(discipline, 2)} as {weights.Points}. " +
            "Your targets take priority. Equal results favour keeping your melds.", Palette.TextMuted);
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
            Ui.Wrapped(task.IsFaulted ? "The meld plan could not be calculated. Choose Check character to try again." :
                "Comparing melds across this gearset…", task.IsFaulted ? Palette.Warn : Palette.TextMuted);
            return;
        }
        var plan = task.Result;
        if (plan.Goal is { } goal)
        {
            var needs = string.Join(" and ", Enumerable.Range(0, 2).Where(s => goal.Required[s] > 0)
                .Select(s => $"{goal.Required[s]:N0} {ClassJobs.StatName(discipline, s)}"));
            Ui.Wrapped($"{catalog.ItemName(goal.ItemId)} needs {needs}. The automatic plan uses those minimums.", Palette.Text);
        }
        else Ui.Wrapped(discipline == Discipline.Hand ? "Craftsmanship increases progress, Control increases quality and CP pays for crafting actions." :
            selected == 18 ? "Gathering helps land fish, Perception helps with large catches and GP pays for fishing actions." :
            "Gathering helps you gather successfully, Perception helps with Gatherer's Boon and GP pays for gathering actions.", Palette.TextMuted);
        if (!plan.Complete)
        {
            Ui.Wrapped("Best set found so far. Another combination may come closer to your targets or need fewer replacements.", Palette.Warn);
            if (Ui.LinkButton("Compare more sets", Palette.Accent)) budget = budget > long.MaxValue / 4 ? long.MaxValue : budget * 4;
        }
        targets = plan.Targets;
        for (var stat = 0; stat < 3; stat++)
        {
            var shortfall = targets[stat] - plan.After[stat];
            Ui.Wrapped($"{ClassJobs.StatName(discipline, stat)}   {baseline.Stats[stat]:N0} → {plan.After[stat]:N0}" +
                (targets[stat] > 0 ? $"   ·   target {targets[stat]:N0}" + (shortfall > 0 ? $" ({shortfall:N0} short)" : " met") : ""),
                shortfall > 0 ? Palette.Warn : Palette.Text);
        }
        if (plan.Items.All(i => i.Removed == 0 && i.Added == 0))
        {
            Ui.Wrapped(plan.Complete ? "Keep your current melds. This gear cannot improve on them for these priorities." :
                "The sets compared so far favour keeping your current melds.", Palette.Text);
            return;
        }
        Ui.Wrapped("Choose a piece to see the melding order. Advanced melds can fail and consume materia.", Palette.TextMuted);
        foreach (var item in plan.Items)
            if (item.Removed != 0 || item.Added != 0) DrawItem(item, profile, catalog, discipline);
    }

    private MeldStats Targets(CharacterProfile profile, Configuration config, Discipline discipline)
    {
        var targets = profile.MeldTargets.GetValueOrDefault(selected);
        if (Ui.LinkButton(editTargets ? "Hide stat targets" : "Edit stat targets", Palette.Accent)) editTargets = !editTargets;
        if (!editTargets) return targets;
        Ui.Wrapped("Set an unbuffed total for each stat you want to prioritise. Zero uses the automatic priority.", Palette.TextMuted);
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
            using var field = Ui.Setting(name + " meld target", $"The unbuffed {name} total to aim for when planning materia.");
            if (Ui.Collecting) continue;
            var value = targets[stat];
            ImGui.SetNextItemWidth(Math.Min(150 * Ui.S, Ui.RemainingWidth()));
            if (ImGui.InputInt(ClassJobs.StatName(discipline, stat) + "##meldtarget", ref value, 1, 10))
                targets = targets.With(stat, Math.Clamp(value, 0, 99_999));
        }
        return targets;
    }

    private void DrawItem(ItemMeldPlan item, CharacterProfile profile, GameCatalog catalog, Discipline discipline)
    {
        var p = item.Piece;
        var slot = p.Slot >= 0 && p.Slot < Slots.Length ? Slots[p.Slot] : "Gear";
        var label = $"{slot} · {catalog.ItemName(p.ItemId)}" + (p.Hq ? " (HQ)" : "");
        var fits = Ui.Fit(label, Math.Max(1, Ui.RemainingWidth() - 42 * Ui.S));
        if (Ui.LinkButton(fits, Palette.Accent, expanded == p.Slot ? FontAwesomeIcon.AngleDown : FontAwesomeIcon.AngleRight,
                fits == label ? null : label, "##meldpiece" + p.Slot))
            expanded = expanded == p.Slot ? -1 : p.Slot;
        var gains = Enumerable.Range(0, 3).Where(s => item.Gain[s] != 0)
            .Select(s => $"{ClassJobs.StatName(discipline, s)} {item.Gain[s]:+0;-0}");
        Ui.Wrapped(string.Join("  ·  ", gains), Palette.Text);
        if (expanded != p.Slot) return;

        var shared = new List<string>();
        foreach (var job in profile.Jobs.Where(j => j.ClassJobId != selected))
        {
            var copy = job.MeldGear?.FirstOrDefault(p.MayBeSameCopy);
            if (copy == null) continue;
            var name = ClassJobs.Abbreviation(job.ClassJobId);
            shared.Add(name);
            var baseline = job.BaselineForMelds();
            if (baseline.Source is StatSource.GearOnly or StatSource.None) continue;
            var other = ClassJobs.Of(job.ClassJobId);
            var gain = item.GainOn(copy, catalog.MeldMateriaFor(other));
            var targets = profile.MeldTargets.GetValueOrDefault(job.ClassJobId);
            for (var stat = 0; stat < 3; stat++)
            {
                var after = baseline.Stats[stat] + gain[stat];
                if (gain[stat] < 0 && after < targets[stat])
                    Ui.Wrapped($"If {name} wears this piece, this change takes its {ClassJobs.StatName(other, stat)} to {after:N0}, " +
                        $"{targets[stat] - after:N0} below its target.", Palette.Warn);
            }
        }
        if (shared.Count > 0)
            Ui.Wrapped($"This piece may also be worn by {string.Join(", ", shared)}. Changing it affects every job that wears it.", Palette.Warn);
        if (item.Removed > 0)
            Ui.Wrapped($"Retrieve materia from slot {p.Current.Length} back to slot {item.Kept + 1}. Retrieval can lose materia.", Palette.Warn);
        var choices = catalog.MeldMateriaFor(discipline);
        for (var i = 0; i < item.Melds.Length; i++)
        {
            var id = item.Melds[i];
            var name = catalog.ItemName(id);
            var action = i < item.Kept ? "Keep " + name : i >= p.Current.Length ? "Meld " + name :
                p.Current[i] == id ? "Re-meld " + name : $"Replace {catalog.ItemName(p.Current[i])} with {name}";
            var advanced = i >= p.Guaranteed;
            var chance = advanced && i >= item.Kept ? choices.FirstOrDefault(m => m.ItemId == id)?.Chance(p, i) : null;
            Ui.Wrapped($"Slot {i + 1}   {action}" + (advanced ? $" · advanced{(chance.HasValue ? $", {chance}% chance" : "")}" : " · guaranteed"),
                Palette.Text);
        }
    }
}
