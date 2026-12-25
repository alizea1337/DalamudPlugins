using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Planning;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Data;

/// <summary>
/// Everything worth knowing to understand a problem, as plain text to paste into a bug report: where the character
/// is and what it's doing, the gathering nodes around it, the order and its plan, what the run is doing (its own,
/// the gatherer's and the fisher's state) and its log, the settings, and the plugins loaded. Nothing that names the
/// player: no character name, world, retainer names or content ids.
/// </summary>
internal static class BugReport
{
    /// <summary>The repository's bug report form.</summary>
    private const string IssueForm = "https://github.com/alizea1337/DalamudPlugins/issues/new?template=bug_report.yml";

    /// <summary>
    /// The bug report form on GitHub with the plugin and this version filled in. The report itself is too long
    /// for a link: it's pasted into the form.
    /// </summary>
    public static string IssueFormUrl()
        => $"{IssueForm}&plugin=Provenance&version={Uri.EscapeDataString(CoreContext.Version)}";

    /// <summary>Gathering nodes this close are listed.</summary>
    private const float NodesWithin = 120f;

    public static string Build(CoreContext core)
    {
        var report = new ReportWriter();
        void Line(string text = "") => report.Line(text);
        void Section(string title) => report.Section(title);
        // Each part is written on its own: one that fails says so, and the rest of the report still comes.
        void Part(string what, Action body) => report.Part(what, body);

        var catalog = core.Plans.Catalog;
        string Name(uint id) => catalog?.ItemName(id) ?? "item " + id;

        Line("Provenance bug report");
        Part("The header", () =>
        {
            var now = DateTimeOffset.UtcNow;
            var schedule = GameState.ScheduleNow;
            Line($"Version {CoreContext.Version}, game language {Services.ClientState.ClientLanguage}, made {now.LocalDateTime:yyyy-MM-dd HH:mm} local ({now:HH:mm:ss} UTC)");
            Line($"Schedule {schedule:yyyy-MM-dd HH:mm:ss} UTC, offset from PC {schedule.ToUnixTimeSeconds() - now.ToUnixTimeSeconds():+0;-0;0}s, Eorzea {EorzeaTime(schedule)}");
            Line("No character name, world or retainer names are in this report.");
            Line($"Interface scale {core.Config.Window.Scale}%, text size {core.Config.Window.TextScale}%, Dalamud scale {Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale:0.00}; fonts: {UI.Ui.F.Describe()}");
            var colors = core.Config.Window.ActiveColors();
            if (core.Config.Window.SeaGlass == false) Line("Theme: Phoenix Ember");
            if (!colors.Matches(core.Config.Window.ThemeDefaults()))
                Line($"Colours: accent {Logic.Appearance.ThemeColors.ToHex(colors.Accent)}, background {Logic.Appearance.ThemeColors.ToHex(colors.Background)}, "
                     + $"cards {Logic.Appearance.ThemeColors.ToHex(colors.Cards)}, text {Logic.Appearance.ThemeColors.ToHex(colors.Text)}");
        });

        // ---------------------------------------------------------------- where and what
        var me = Services.Objects.LocalPlayer;
        Part("The character", () =>
        {
            Section("Character");
            var territory = Services.ClientState.TerritoryType;
            var zone = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory);
            Line($"Zone: {zone?.PlaceName.ValueNullable?.Name.ExtractText() ?? "?"} (territory {territory}, intended use {zone?.TerritoryIntendedUse.RowId})");
            if (me != null)
            {
                Line($"Position: {Xyz(me.Position)}, facing {me.Rotation:0.00}");
                var job = GameState.CurrentJob;
                Line($"Job: {ClassJobs.Abbreviation(job)} {GameState.JobLevel(job)}, GP {me.CurrentGp}/{me.MaxGp}, CP {me.CurrentCp}/{me.MaxCp}, HP {me.CurrentHp}/{me.MaxHp}");
            }
            else Line("Not logged in, or changing areas.");
            var nav = core.Config.Navigation;
            Line(core.Maps.Report(nav.BuildSpeed, nav.ShowPathAndMap));
            Line(core.Mover.Report(nav.TurnCamera));
            var flags = new[]
            {
                ConditionFlag.Mounted, ConditionFlag.InFlight, ConditionFlag.Gathering, ConditionFlag.ExecutingGatheringAction, ConditionFlag.Fishing,
                ConditionFlag.Crafting, ConditionFlag.InCombat, ConditionFlag.BetweenAreas, ConditionFlag.Occupied, ConditionFlag.Occupied39,
                ConditionFlag.OccupiedInQuestEvent, ConditionFlag.Casting, ConditionFlag.Jumping, ConditionFlag.Swimming, ConditionFlag.Diving, ConditionFlag.BoundByDuty,
            }.Where(f => Services.Condition[f]).ToList();
            Line("Conditions: " + (flags.Count > 0 ? string.Join(", ", flags) : "none of note"));
            Line("Levels: " + string.Join(", ", ClassJobs.Crafters.Concat(ClassJobs.Gatherers).Select(j => $"{ClassJobs.Abbreviation(j)} {PlanService.JobLevel(j)}")));
            Line($"Free inventory slots: {Stock.FreeSlots()}");
        });

        Part("The gathering nodes", () =>
        {
            Section($"Gathering nodes within {NodesWithin:0} yalms");
            var points = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.GatheringPoint>();
            var gatheringItems = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.GatheringItem>();
            var nodes = Services.Objects.Where(o => o.ObjectKind == ObjectKind.GatheringPoint && me != null && Vector3.Distance(o.Position, me.Position) <= NodesWithin)
                .OrderBy(o => Vector3.Distance(o.Position, me!.Position)).ToList();
            if (nodes.Count == 0) Line("None in view.");
            foreach (var o in nodes)
            {
                var row = points.GetRowOrDefault(o.BaseId);
                var pointBase = row?.GatheringPointBase.ValueNullable;
                var items = pointBase?.Item.Where(r => r.RowId != 0).Select(r => gatheringItems.GetRowOrDefault(r.RowId)?.Item.RowId ?? 0).Where(i => i != 0)
                    .Select(i => $"{Name(i)} ({i})").ToList() ?? new List<string>();
                Line($"- {o.Name.TextValue}: point {o.BaseId}, group {row?.GatheringPointBase.RowId}, level {pointBase?.GatheringLevel}, at {Xyz(o.Position)}, "
                     + $"{Vector3.Distance(o.Position, me!.Position):0.0} yalms, {(o.IsTargetable ? "can be opened" : "not targetable")}"
                     + (items.Count > 0 ? $"; items: {string.Join(", ", items)}" : ""));
            }
        });

        Part("The empty spots", () =>
        {
            var empty = Game.EmptySpotEvidence.Log.Lines();
            if (empty.Count == 0) return;
            Section($"Gather spots found empty (the last {empty.Count}, oldest first; near = gathering object data id@yalms, t can be opened, x not)");
            foreach (var l in empty) Line(l);
        });

        // ---------------------------------------------------------------- the order and its plan
        Part("The order", () =>
        {
            var order = core.Config.Order;
            Section($"Order \"{order.Name}\"");
            if (order.IsEmpty) Line("Empty.");
            foreach (var l in order.Lines.Where(l => l.Quantity > 0))
                Line($"- {l.Quantity}x {Name(l.ItemId)} ({l.ItemId}){(l.Hq ? ", HQ" : "")}{(l.RecipeId != 0 ? $", recipe {l.RecipeId}" : "")}{l.ModeNote()}{l.SourceNote()}{(l.Done ? ", done" : "")}");
            // What a module keeps about orders (the favourites saved).
            foreach (var section in core.ReportSections) section.WriteWithOrder(report);
        });

        Part("The plan", () =>
        {
            Section("Plan");
            var plan = core.Plans.Plan;
            if (core.Plans.LoadError is { } loadError) Line("Game data couldn't be read: " + loadError);
            foreach (var l in plan.Lines.OrderBy(l => l.Supply).ThenBy(l => Name(l.ItemId)))
            {
                var extra = new List<string>();
                if (l.Hq) extra.Add("HQ");
                if (l.Crafts > 0) extra.Add($"{l.Crafts} crafts");
                if (l.Supply == Supply.Vendor) extra.Add($"{l.VendorUnitPrice} gil each");
                if (l.Purchase is { } p) extra.Add((p.CanBuy ? "buys: " : "can't buy: ") + p.Text);
                if (l.ManualReason is { } why && l.Purchase == null) extra.Add("why: " + why);
                if (l.MissingBait > 0) extra.Add($"{l.MissingBait} bait missing");
                Line($"- {Name(l.ItemId)} ({l.ItemId}): {l.Supply}{(l.IsTarget ? ", ordered" : "")}, needs {l.Needed}, has {l.FromStock}, still {l.Remaining}"
                     + (extra.Count > 0 ? "; " + string.Join("; ", extra) : ""));
            }
            foreach (var issue in core.Plans.Readiness)
                Line($"Readiness{(issue.Blocking ? " (blocks the start)" : "")}: {(issue.ItemId != 0 ? Name(issue.ItemId) + ": " : "")}{issue.Text}");
            foreach (var t in core.Plans.ScripTasks)
                Line($"Scrips to earn: {t.Count}x {Name(t.Option.ItemId)} (+{t.Held} in the bags) for about {t.Expected} {Name(t.Option.Currency)}");
            Line($"Estimate: {Logic.Estimating.Estimator.Describe(core.Plans.Estimate.Total)}");
        });

        // ---------------------------------------------------------------- the modules
        // Each module writes its own part: the order run, the custom deliveries, the allied societies, Cosmic Exploration.
        // One that fails as a whole says so like any other part, and the rest of the report still comes.
        foreach (var section in core.ReportSections) report.Write(section);

        // What a game update broke: the last /prov selfcheck with its time, or that none was run (never one run here).
        Part("The self-check", () => Game.SelfCheck.Write(report));

        Part("The debug log", () =>
        {
            // The run going (or the last one) and the one before it, whole: a problem early in a long run still shows,
            // and after a crash the run that crashed comes along.
            var sessions = Game.DebugLog.Sessions();
            foreach (var (name, lines, total) in sessions)
            {
                Section($"Debug log: {name} ({(lines.Count < total ? $"the last {lines.Count} of {total} lines" : $"{total} lines")}, oldest first)");
                foreach (var l in lines) Line(l);
            }
            // Trips and actions since the last run (or with no run today) are only in the day's file.
            if (Game.DebugLog.TodayAfterLastRun(300) is { Count: > 0 } today)
            {
                Section(sessions.Count == 0
                    ? $"Debug log: the day's log, no run yet ({today.Count} lines, oldest first)"
                    : $"Debug log: the day's log after the last run's log ({today.Count} lines, oldest first)");
                foreach (var l in today) Line(l);
            }
            else if (sessions.Count == 0 && Game.DebugLog.Recent(300) is { Count: > 0 } recent)
            {
                Section("Debug log (no run yet; the last lines, oldest first)");
                foreach (var l in recent) Line(l);
            }
        });

        // ---------------------------------------------------------------- settings and plugins
        Part("The settings", () =>
        {
            Section("Settings");
            var c = core.Config;
            var settings = new Dictionary<string, object?>
            {
                ["Stock"] = c.Stock, ["Buying"] = c.Buying, ["Crafting"] = c.Crafting, ["Run"] = c.Run, ["Fishing"] = c.Fishing,
                // Places by kind and zone only: their names and labels can hold a house's world or the player's own words.
                ["Combat"] = c.Combat, ["AfterOrder"] = new { c.AfterOrder.Place, c.AfterOrder.AfterCosmic },
                ["Places"] = new
                {
                    c.Places.WhenNoPlace,
                    List = c.Places.List.Select(p => new { p.Id, p.Kind, p.Territory, p.District, p.HasPoint, p.Radius, p.CraftHere, p.AfterRun }).ToList(),
                },
                ["Security"] = c.Security,
                ["Consumables"] = c.Consumables, ["Import"] = c.Import, ["Browse"] = c.Browse, ["Window"] = c.Window, ["Timings"] = c.Timings,
            };
            foreach (var (name, value) in settings)
            {
                string json;
                try { json = JsonSerializer.Serialize(value, Json); }
                catch (Exception e) { json = "(couldn't be written: " + e.Message + ")"; }
                Line($"{name}: {json}");
            }
        });

        Part("The plugins", () =>
        {
            Section("Plugins loaded");
            Line(string.Join(", ", Services.PluginInterface.InstalledPlugins.Where(p => p.IsLoaded).OrderBy(p => p.InternalName).Select(p => $"{p.InternalName} {p.Version}")));
            // The ones a run pauses or steps aside for: as last looked at (about once a second), and whether Provenance is in their stop lists.
            Line(OtherPlugins.Describe(core.Config.Security.PauseOtherPlugins));
            Line(OtherPlugins.DescribeMore());
        });
        return report.ToString();
    }

    /// <summary>
    /// The report as players copy it: compressed (<see cref="Logic.Diagnostics.ReportCodec"/>), with how many lines
    /// the plain report has and how long the copy is, for the "Copied" note.
    /// </summary>
    public static (string Text, int Lines, int Length) BuildCompressed(CoreContext core)
    {
        var plain = Build(core);
        var packed = Logic.Diagnostics.ReportCodec.Encode(plain, CoreContext.Version);
        return (packed, plain.Count(c => c == '\n') + 1, packed.Length);
    }

    /// <summary>A size in plain words: "840 characters", "21 KB".</summary>
    public static string Size(int length) => length < 1024 ? L($"{length} characters") : L($"{Math.Max(1, (int)Math.Round(length / 1024.0))} KB");

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private static string Xyz(Vector3 p) => $"X {p.X:0.0}, Y {p.Y:0.0}, Z {p.Z:0.0}";

    private static string EorzeaTime(DateTimeOffset now)
    {
        var hour = Logic.Timing.Eorzea.Hour(now);
        var h = (int)hour;
        return $"{h:00}:{(int)((hour - h) * 60):00}";
    }
}
