using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Tour;
using Provenance.Core.UI.Theme;

namespace Provenance.Core.UI.Pages;

/// <summary>
/// Settings drawn in more than one place: on their own settings page, and on a step of the tour. One piece of code
/// each, so what's set in the tour is the setting itself. With <c>tour</c> on, each carries its "Recommended" tag.
/// Like the pages, they draw side-effect free while the search reads them (<see cref="Ui.Collecting"/>).
/// </summary>
internal static class SettingRows
{
    private static Ui.Recommend? Tick(bool tour, bool value, bool recommended) => Ui.Recommendation(tour, value, recommended);

    // ------------------------------------------------------------------ owned items (General)

    public static void Saddlebag(CoreContext core, bool tour = false)
    {
        var st = core.Config.Stock;
        var v = st.Saddlebag;
        if (Ui.Checkbox("Saddlebag", ref v, "Counted once you've opened the saddlebag this session.", tag: Tick(tour, v, Recommended.Saddlebag)))
        { st.Saddlebag = v; core.Changed(); }
    }

    /// <summary>The retainers tick, and under it what each known retainer held when last opened.</summary>
    public static void Retainers(CoreContext core, bool tour = false)
    {
        var s = Ui.S;
        var st = core.Config.Stock;
        var v = st.Retainers;
        var known = Services.PlayerState.IsLoaded ? Data.RetainerCache.For(core.Config, Services.PlayerState.ContentId) : null;
        var hint = known is { Count: > 0 }
            ? $"Counts what your {known.Count} known retainers held when last opened; a run takes it out at a summoning bell."
            : "Open each retainer once at a summoning bell so Provenance knows what they hold; a run then takes it out.";
        if (Ui.Checkbox("Retainers", ref v, hint, tag: Tick(tour, v, Recommended.Retainers))) { st.Retainers = v; core.Changed(); }
        if (!st.Retainers || known is not { Count: > 0 }) return;
        foreach (var r in known.Values.OrderBy(r => r.Name))
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
            using (Ui.F.Small.Push()) Ui.Muted($"{r.Name}: {r.Items.Count} kinds of items, seen {Ago(r.SeenUtc)}");
        }
    }

    private static string Ago(DateTime utc)
    {
        var span = DateTime.UtcNow - utc;
        return span.TotalHours < 1 ? $"{Math.Max(1, (int)span.TotalMinutes)} min ago" : span.TotalDays < 1 ? $"{(int)span.TotalHours} h ago" : utc.ToLocalTime().ToString("d MMM");
    }

    // ------------------------------------------------------------------ crafting, gathering, fishing

    public static void RepairBelow(CoreContext core, bool tour = false)
    {
        var cr = core.Config.Crafting;
        var repair = cr.RepairBelow;
        if (Ui.SliderSetting("Repair gear below", "##repair", ref repair, 0, 99, repair == 0 ? "never" : "%d%%",
                "Self-repair needs Dark Matter of a high enough grade in your bags.",
                tag: Ui.Recommendation(tour, repair == Recommended.RepairBelow, $"{Recommended.RepairBelow}%")))
        { cr.RepairBelow = repair; core.Config.Save(); }
    }

    /// <summary>Waiting for GP before collectables, and under it drinking cordials instead.</summary>
    public static void CollectableGp(CoreContext core, bool tour = false)
    {
        var s = Ui.S;
        var rs = core.Config.Run;
        var v = rs.WaitForCollectableGp;
        if (Ui.Checkbox("Wait for GP before collectables", ref v, "The top reward needs the full collectable rotation (Scrutiny, Solid Reason), which takes 600 GP. On regular nodes the run waits next to the node until the GP is back; timed nodes are never waited for.",
                tag: Tick(tour, v, Recommended.WaitForCollectableGp)))
        { rs.WaitForCollectableGp = v; core.Config.Save(); }
        using var waiting = Ui.Reveal(rs.WaitForCollectableGp, Ui.Last);
        if (!waiting) return;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
        v = rs.UseCordials;
        if (Ui.Checkbox("Drink cordials instead of waiting", ref v, "Uses a Hi-Cordial, Cordial or Watered Cordial from your bags, the smallest that fills the gap, whenever one is off cooldown. Never buys any.",
                tag: Tick(tour, v, Recommended.GatheringCordials)))
        { rs.UseCordials = v; core.Config.Save(); }
    }

    public static void FishingCordials(CoreContext core, bool tour = false)
    {
        var f = core.Config.Fishing;
        var v = f.UseCordials;
        if (Ui.Checkbox("Drink cordials for GP", ref v, "Uses a Hi-Cordial, Cordial or Watered Cordial from your bags when a buff the catch needs is short of GP. Never buys any.",
                tag: Tick(tour, v, Recommended.FishingCordials)))
        { f.UseCordials = v; core.Config.Save(); }
    }

    // ------------------------------------------------------------------ monster drops

    private static List<uint> combatJobs = new();
    private static List<DropdownItem>? combatJobItems;

    /// <summary>A field with the picked job; it opens a searchable list of combat jobs with a saved gearset.</summary>
    public static void CombatJob(CoreContext core)
    {
        var s = Ui.S;
        var c = core.Config.Combat;
        using var setting = Ui.Setting("Combat job", "The job monsters are fought on, in its highest item level gearset. Only jobs with a saved gearset are listed.");
        var picked = c.ClassJob != 0;
        if (Ui.DropdownField("##combatjob", picked ? JobName(c.ClassJob) : null, "Pick a combat job", 340 * s, FontAwesomeIcon.FistRaised,
                job: c.ClassJob, detail: picked ? $"level {Data.PlanService.JobLevel(c.ClassJob)}" : null))
        {
            combatJobs = Workers.Combat.BasicCombo.Jobs.Where(j => GameState.BestGearset(j) >= 0)
                .OrderBy(j => Logic.Character.ClassJobs.RoleOf(j)).ThenBy(JobName).ToList();
            combatJobItems = combatJobs.Select(j => new DropdownItem(JobName(j), $"level {Data.PlanService.JobLevel(j)}",
                Keywords: Logic.Character.ClassJobs.Abbreviation(j), Job: j)).ToList();
        }
        var pick = Ui.DropdownList("##combatjob", combatJobItems, combatJobs.IndexOf(c.ClassJob), "Save a gearset for a combat job first.");
        if (pick >= 0) { c.ClassJob = combatJobs[pick]; core.Config.Save(); }
    }

    /// <summary>The job's name as the game has it, each word capitalised ("Paladin"); its abbreviation when the name is missing.</summary>
    public static string JobName(uint classJob)
    {
        var name = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().GetRowOrDefault(classJob)?.Name.ExtractText() ?? "";
        return name.Length == 0 ? Logic.Character.ClassJobs.Abbreviation(classJob)
            : string.Join(' ', name.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));
    }

    private static readonly string[] Stances = { "Free", "Defender", "Attacker", "Healer" };

    /// <summary>Calling the chocobo, and under it its stance.</summary>
    public static void Chocobo(CoreContext core, bool tour = false)
    {
        var s = Ui.S;
        var c = core.Config.Combat;
        var v = c.Chocobo;
        // The bags aren't asked while the search reads the page.
        var greens = Ui.Collecting ? 0 : GameState.BagCount(Workers.Combat.Chocobo.GysahlGreens);
        if (Ui.Checkbox("Call the chocobo", ref v, greens > 0
                ? $"Uses Gysahl Greens from your bags ({greens} there) and puts the chocobo in the stance below."
                : "Needs Gysahl Greens in your bags; without them the run fights alone.", tag: Tick(tour, v, Recommended.Chocobo)))
        { c.Chocobo = v; core.Config.Save(); }
        using var chocobo = Ui.Reveal(c.Chocobo, Ui.Last);
        if (!chocobo) return;
        var stance = (int)Math.Clamp(c.ChocoboStance, 4, 7) - 4;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
        using (Ui.Setting("Chocobo stance", string.Join(", ", Stances)))
            if (Ui.Segmented("##stance", Stances, ref stance, 320 * s)) { c.ChocoboStance = (uint)(stance + 4); core.Config.Save(); }
        Ui.Tag(Ui.Recommendation(tour, c.ChocoboStance == Recommended.ChocoboStance, Stances[Recommended.ChocoboStance - 4]));
    }

    // ------------------------------------------------------------------ security

    /// <summary>Pausing YesAlready and TextAdvance while a run works.</summary>
    public static void PauseOtherPlugins(CoreContext core, bool tour = false)
    {
        var c = core.Config.Security;
        var v = c.PauseOtherPlugins;
        if (Ui.Checkbox(PluginConflicts.PauseSetting, ref v,
                "Both stand aside while a run works and carry on as soon as it pauses, finishes or stops; their own settings stay as they are. "
                + "Off: only YesAlready is paused, and only while custom deliveries are handed in.", tag: Tick(tour, v, Recommended.PauseOtherPlugins)))
        { c.PauseOtherPlugins = v; core.Config.Save(); }
    }

    /// <summary>Refusing trade requests, and under it only while a run is going.</summary>
    public static void Trades(CoreContext core, bool tour = false)
    {
        var s = Ui.S;
        var c = core.Config.Security;
        var v = c.DeclineTrades;
        if (Ui.Checkbox("Refuse trade requests", ref v, tag: Tick(tour, v, Recommended.DeclineTrades))) { c.DeclineTrades = v; core.Config.Save(); }
        using var refusing = Ui.Reveal(c.DeclineTrades, Ui.Last);
        if (!refusing) return;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 30 * s);
        v = c.TradesOnlyDuringRuns;
        if (Ui.Checkbox("Only while a run is going", ref v, tag: Tick(tour, v, Recommended.TradesOnlyDuringRuns))) { c.TradesOnlyDuringRuns = v; core.Config.Save(); }
    }

    /// <summary>The tripwire's four stops, and how near counts as close by.</summary>
    public static void Tripwire(CoreContext core, bool tour = false)
    {
        var c = core.Config.Security;
        var v = c.StopWhenMoved;
        if (Ui.Checkbox("Stop when the character is moved", ref v,
                "Another zone, or far across this one in an instant, with no teleport, aethernet, door or knock-out before it. "
                + "A game master can summon a character, for example.", tag: Tick(tour, v, Recommended.StopWhenMoved)))
        { c.StopWhenMoved = v; core.Config.Save(); }
        v = c.StopForGameMaster;
        if (Ui.Checkbox("Stop when a game master is around", ref v, "Anyone the game shows as a game master, at any distance.",
                tag: Tick(tour, v, Recommended.StopForGameMaster)))
        { c.StopForGameMaster = v; core.Config.Save(); }
        v = c.StopWhenPlayerAppears;
        if (Ui.Checkbox("Stop when a player appears close by", ref v,
                "Someone who didn't walk there. Arrivals at an aetheryte don't count, but in busy places players also log in or come back from a duty right next to you.",
                tag: Tick(tour, v, Recommended.StopWhenPlayerAppears)))
        { c.StopWhenPlayerAppears = v; core.Config.Save(); }
        var appears = Ui.Last;
        v = c.StopForHiddenPlayer;
        if (Ui.Checkbox("Stop when a hidden player is close by", ref v,
                "Someone the game knows is there but doesn't draw, for 3 seconds. A low character display limit hides players in busy places too. "
                + "A game master the game doesn't send to you at all can't be seen by any plugin.", tag: Tick(tour, v, Recommended.StopForHiddenPlayer)))
        { c.StopForHiddenPlayer = v; core.Config.Save(); }
        using var watching = Ui.Reveal(c.StopWhenPlayerAppears || c.StopForHiddenPlayer, appears);
        if (watching)
            Slider(core, "Close by", "##nearby", c.NearbyYalms, 5, 50, "within %d yalms", x => c.NearbyYalms = x,
                "How near, in yalms, a player has to be for the two settings above to count them.",
                Ui.Recommendation(tour, c.NearbyYalms == Recommended.NearbyYalms, $"{Recommended.NearbyYalms} yalms"));
    }

    public static void GilLimit(CoreContext core, bool tour = false)
    {
        var s = Ui.S;
        var c = core.Config.Security;
        const string hint = "gil at vendors per run";
        using var setting = Ui.Setting("Gil to spend", hint);
        Ui.Text("Gil to spend");
        ImGui.SameLine(LabelWidth * s);
        ImGui.SetNextItemWidth(160 * s);
        var value = c.MaxGilPerRun;
        if (ImGui.InputInt("##gil", ref value, 1000, 10000)) { c.MaxGilPerRun = Math.Clamp(value, 0, 99_999_999); core.Config.Save(); }
        ImGui.SameLine(0, 8 * s);
        Ui.Muted(hint);
        Ui.Tag(Ui.Recommendation(tour, c.MaxGilPerRun == Recommended.MaxGilPerRun, Limit(Recommended.MaxGilPerRun, $"{Recommended.MaxGilPerRun:N0} gil")));
    }

    public static void TimeLimit(CoreContext core, bool tour = false)
    {
        var c = core.Config.Security;
        Slider(core, "Time limit", "##minutes", c.MaxRunMinutes, 0, 600, c.MaxRunMinutes == 0 ? "no limit" : "%d minutes", x => c.MaxRunMinutes = x,
            "Minutes a run may take before it stops itself; 0 means no limit.",
            Ui.Recommendation(tour, c.MaxRunMinutes == Recommended.MaxRunMinutes, Limit(Recommended.MaxRunMinutes, $"{Recommended.MaxRunMinutes} minutes")));
    }

    /// <summary>How a recommended limit reads in its tag: "no limit" for 0.</summary>
    private static string Limit(int value, string text) => value == 0 ? "no limit" : text;

    public static void FreeSlots(CoreContext core, bool tour = false)
    {
        var c = core.Config.Security;
        Slider(core, "Free slots", "##slots", c.MinFreeSlots, 1, 20, "stop at %d free inventory slots", x => c.MinFreeSlots = x,
            "The run stops when the inventory is down to this many free slots.",
            Ui.Recommendation(tour, c.MinFreeSlots == Recommended.MinFreeSlots, Recommended.MinFreeSlots.ToString()));
    }

    /// <summary>The label column of the Security page's sliders and fields.</summary>
    public const float LabelWidth = 130;

    /// <param name="text">What it means, for the search (the page shows the slider's own words).</param>
    public static void Slider(CoreContext core, string label, string id, int value, int min, int max, string format, Action<int> set, string text,
        Ui.Recommend? tag = null)
    {
        if (Ui.SliderSetting(label, id, ref value, min, max, format, text, labelWidth: LabelWidth, width: 260, showText: false, tag: tag))
        { set(value); core.Config.Save(); }
    }

    /// <summary>
    /// One row for each of the three plugins in a run's way that's loaded: its name, its state as a chip (an icon and
    /// words, never the colour alone) and a sentence more where that helps. Names and states each keep to a column.
    /// </summary>
    public static void OtherPluginStatuses(bool pauseOthers)
    {
        var s = Ui.S;
        var statuses = PluginConflicts.Statuses(OtherPlugins.State, pauseOthers, OtherPlugins.Held);
        ImGui.Dummy(new Vector2(0, 2 * s));
        if (statuses.Count == 0)
        {
            Ui.Wrapped("YesAlready, TextAdvance and Questionable aren't loaded, so none of them is in a run's way.", Palette.TextMuted);
            return;
        }

        var column = 130 * s;
        using (Ui.F.Strong.Push())
            foreach (var status in statuses) column = MathF.Max(column, ImGui.CalcTextSize(status.Plugin).X + 14 * s);
        var chipH = 20 * s;
        var dl = ImGui.GetWindowDrawList();
        foreach (var status in statuses)
        {
            var (color, icon) = status.Tone switch
            {
                StatusTone.Fine => (Palette.Accent, FontAwesomeIcon.Pause),
                StatusTone.Warning => (Palette.Warn, FontAwesomeIcon.ExclamationTriangle),
                _ => (Palette.TextMuted, FontAwesomeIcon.InfoCircle),
            };
            var start = ImGui.GetCursorScreenPos();
            // Beside the name; under it when the card is too narrow (or the text too large) for both.
            var beside = column + Ui.ChipWidth(status.State, icon) <= Ui.CardInnerWidth;
            if (beside)
            {
                // The chip is taller than a line of text: the name sits on its middle.
                using (Ui.F.Strong.Push())
                    dl.AddText(new Vector2(start.X, start.Y + (chipH - ImGui.GetTextLineHeight()) / 2), Palette.U32(Palette.Text), status.Plugin);
                ImGui.SetCursorScreenPos(new Vector2(start.X + column, start.Y));
            }
            else
            {
                using (Ui.F.Strong.Push()) Ui.Text(status.Plugin);
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() - 4 * s);
            }
            Ui.Chip(status.State, color, icon);
            if (status.Note == null) continue;
            // The sentence belongs to its chip: under it, and closer to it than to the next row.
            ImGui.SetCursorScreenPos(new Vector2(start.X + (beside ? column : 0), ImGui.GetCursorScreenPos().Y - 6 * s));
            using (Ui.F.Small.Push()) Ui.Wrapped(status.Note, Palette.TextMuted);
        }
    }

    // ------------------------------------------------------------------ interface

    public static void ReduceMotion(CoreContext core, bool tour = false)
    {
        var win = core.Config.Window;
        var v = win.ReduceMotion;
        if (Ui.Checkbox("Reduce motion", ref v, "Pages, the sidebar and switches change in place instead of sliding. Fades stay, shorter.",
                tag: Tick(tour, v, Recommended.ReduceMotion)))
        { win.ReduceMotion = v; core.Config.Save(); }
    }

    private static readonly string[] TooltipSizeNames = { "Small", "Normal", "Large", "Larger", "Largest" };
    private static readonly List<DropdownItem> TooltipSizeItems = TooltipSizeNames
        .Select(n => new DropdownItem(n, n == "Normal" ? "default" : null)).ToList();

    /// <summary>The tooltip size recommended: the plugin's own first size.</summary>
    public const TooltipSize RecommendedTooltipSize = TooltipSize.Normal;

    /// <summary>The tooltip size field, with a sample to hover next to it.</summary>
    public static void TooltipSizePicker(CoreContext core, bool tour = false)
    {
        var s = Ui.S;
        const string label = "Tooltip size";
        using var setting = Ui.Setting(label, string.Join(", ", TooltipSizeNames));
        Ui.Text(label);
        var current = (int)core.Config.Window.TooltipSize;
        Ui.DropdownField("##tooltipsize", TooltipSizeNames[current], "Pick a size", 220 * s, FontAwesomeIcon.CommentAlt);
        ImGui.SameLine(0, 14 * s);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (34 * s - ImGui.GetTextLineHeight()) / 2);
        using (Ui.Group())
        {
            Ui.Icon(FontAwesomeIcon.InfoCircle, Palette.TextFaint, small: true);
            ImGui.SameLine(0, 6 * s);
            Ui.Muted("Hover for a sample");
        }
        Ui.Tooltip("Tooltips look like this. They explain the chips, buttons and plan rows you hover across Provenance.");
        Ui.Tag(Ui.Recommendation(tour, core.Config.Window.TooltipSize == RecommendedTooltipSize, TooltipSizeNames[(int)RecommendedTooltipSize]));
        var pick = Ui.DropdownList("##tooltipsize", TooltipSizeItems, current, "");
        if (pick >= 0) { core.Config.Window.TooltipSize = (TooltipSize)pick; core.Config.Save(); }
    }
}
