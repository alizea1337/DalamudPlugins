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
    private uint selected;
    private int expanded = -1;
    private IReadOnlyList<DropdownItem>? jobOptions;

    public void Draw(CharacterProfile? profile, PlanService plans, Configuration config)
    {
        const string help = "Compare your gear's current melds with a full set of suggested replacements and advanced melds.";
        using var setting = Ui.Setting("Materia helper", help);
        if (Ui.Collecting || profile == null || plans.Catalog is not { } catalog) return;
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
                profile.Job(id) is { GearsetNumber: > 0 } j ? $"Gearset {j.GearsetNumber}" : "No saved gearset",
                Job: id, Keywords: ClassJobs.Abbreviation(id))).ToArray();
        var pick = Ui.DropdownList("##meldjob", jobOptions, Array.IndexOf(Jobs, selected), "No jobs found.");
        if (pick >= 0)
        {
            selected = Jobs[pick];
            expanded = -1;
            plans.CancelMeldPlan();
        }
        if (profile.Job(selected) is not { GearsetNumber: > 0 } job)
        {
            Ui.Wrapped("Save a gearset for this job in the game, then choose Check character.", Palette.TextMuted);
            return;
        }
        if (job.MeldGear == null || !job.MeldGearComplete || job.Stats.Length < 3)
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
        Ui.Wrapped($"Gearset {job.GearsetNumber} · {job.GearsetName}" + (job.WornGear ? " · currently worn" : ""), Palette.TextMuted);
        var gearOnly = job.Source == StatSource.GearOnly;
        if (gearOnly)
            Ui.Wrapped("These totals cover gear only. Check a job of this kind and level without food or medicine to use personal stat targets.", Palette.Warn);
        var weights = MeldPlanner.Weights(selected);
        Ui.Wrapped($"For {SettingRows.JobName(selected)}, each point of {ClassJobs.StatName(discipline, 0)} counts as {weights.Primary}, " +
            $"{ClassJobs.StatName(discipline, 1)} as {weights.Secondary}, and {ClassJobs.StatName(discipline, 2)} as {weights.Points}. " +
            "Your targets take priority. Equal results favour keeping your melds.", Palette.TextMuted);
        var targets = gearOnly ? default : Targets(profile, config, discipline);
        var task = plans.MeldPlanFor(job, targets, catalog);
        if (!task.IsCompletedSuccessfully)
        {
            Ui.Wrapped(task.IsFaulted ? "The meld plan could not be calculated. Choose Check character to try again." :
                "Comparing melds across this gearset…", task.IsFaulted ? Palette.Warn : Palette.TextMuted);
            return;
        }
        var plan = task.Result;
        for (var stat = 0; stat < 3; stat++)
        {
            var shortfall = targets[stat] - plan.After[stat];
            Ui.Wrapped($"{ClassJobs.StatName(discipline, stat)}   {job.Stats[stat]:N0} → {plan.After[stat]:N0}" +
                (targets[stat] > 0 ? $"   ·   target {targets[stat]:N0}" + (shortfall > 0 ? $" ({shortfall:N0} short)" : " met") : ""),
                shortfall > 0 ? Palette.Warn : Palette.Text);
        }
        if (plan.Items.All(i => i.Removed == 0 && i.Added == 0))
        {
            Ui.Wrapped("Keep your current melds. This gear cannot improve on them for these priorities.", Palette.Text);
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
        for (var stat = 0; stat < 3; stat++)
        {
            var value = targets[stat];
            ImGui.SetNextItemWidth(Math.Min(150 * Ui.S, Ui.RemainingWidth()));
            if (ImGui.InputInt(ClassJobs.StatName(discipline, stat) + "##meldtarget", ref value, 1, 10))
            {
                targets = targets.With(stat, Math.Clamp(value, 0, 99_999));
                if (targets == default) profile.MeldTargets.Remove(selected);
                else profile.MeldTargets[selected] = targets;
                config.Save();
            }
        }
        return targets;
    }

    private void DrawItem(ItemMeldPlan item, CharacterProfile profile, GameCatalog catalog, Discipline discipline)
    {
        var p = item.Piece;
        var slot = p.Slot >= 0 && p.Slot < Slots.Length ? Slots[p.Slot] : "Gear";
        var label = $"{slot} · {catalog.ItemName(p.ItemId)}" + (p.Hq ? " (HQ)" : "");
        if (Ui.LinkButton(label, Palette.Accent, expanded == p.Slot ? FontAwesomeIcon.AngleDown : FontAwesomeIcon.AngleRight,
                id: "##meldpiece" + p.Slot))
            expanded = expanded == p.Slot ? -1 : p.Slot;
        var gains = Enumerable.Range(0, 3).Where(s => item.Gain[s] != 0)
            .Select(s => $"{ClassJobs.StatName(discipline, s)} {item.Gain[s]:+0;-0}");
        Ui.Wrapped(string.Join("  ·  ", gains), Palette.Text);
        if (expanded != p.Slot) return;

        var shared = profile.Jobs.Where(j => j.ClassJobId != selected && j.MeldGear?.Any(g => g.Location == p.Location) == true)
            .Select(j => ClassJobs.Abbreviation(j.ClassJobId)).ToArray();
        if (shared.Length > 0)
            Ui.Wrapped($"This piece may also be worn by {string.Join(", ", shared)}. Changing it affects every job that wears it.", Palette.Warn);
        if (item.Removed > 0)
            Ui.Wrapped($"Retrieve materia from slot {p.Current.Length} back to slot {item.Kept + 1}. Retrieval can lose materia.", Palette.Warn);
        var choices = catalog.MeldMateriaFor(discipline);
        for (var i = 0; i < item.Melds.Length; i++)
        {
            var id = item.Melds[i];
            var name = catalog.ItemName(id);
            var action = i < item.Kept ? "Keep" : "Meld";
            var advanced = i >= p.Guaranteed;
            var chance = advanced && i >= item.Kept ? choices.FirstOrDefault(m => m.ItemId == id)?.Chance(p, i) : null;
            Ui.Wrapped($"Slot {i + 1}   {action} {name}" + (advanced ? $" · advanced{(chance.HasValue ? $", {chance}% chance" : "")}" : " · guaranteed"),
                Palette.Text);
        }
    }
}
