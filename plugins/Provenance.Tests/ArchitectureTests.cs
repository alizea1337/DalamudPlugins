using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// The rules of the source tree, read from the files themselves: a core (<c>src/Core</c>) and the modules
/// (<c>src/Modules/Orders|Cosmic|Tribes|Deliveries</c>). Modules never reference each other, the core never
/// references a module, neither holds the plugin itself (they get the core object, <c>CoreContext</c>), and the
/// <c>Logic</c> folders stay free of Dalamud. Only <c>Plugin.cs</c>, <c>Services.cs</c> and
/// <c>Configuration.cs</c> in the root may know everything.
/// <para>
/// The check looks at namespaces (using lines and qualified names such as <c>Tribes.Run.X</c>), at the plugin type
/// and what is reached through the plugin object, and at the two places a module's things can be reached without
/// naming its namespace: its settings in the configuration (<c>Config.Cosmic</c>, under whatever name a file gives
/// the configuration) and its data in the catalogue (<c>catalog.Cosmic()</c>). It never looks at bare type names,
/// so nothing may bring a module's names in from outside the file: no global usings, no <c>Using</c> items in the
/// project, no alias of <c>Provenance</c> or <c>Provenance.Modules</c>. A breach that can't be removed yet is listed in
/// <see cref="KnownExceptions"/>, one entry per file and thing referenced; the list is empty and can only shrink: a
/// breach that isn't listed fails the test, and so does a listed one that no longer occurs.
/// </para>
/// </summary>
public class ArchitectureTests
{
    /// <summary>A place where a rule is still broken: the file, what it references, the knot it belongs to and why it's there.</summary>
    private sealed record Known(string File, string What, string Knot, string Why);

    // The knots of the restructuring brief were listed here; the connection points of stage 4 emptied the list.
    private static readonly Known[] KnownExceptions = { };

    /// <summary>What the plugin object holds for each module: reaching one of these from elsewhere reaches that module.</summary>
    private static readonly (string Member, string Module)[] PluginMembers =
    {
        ("Runs", "Orders"), ("Orders", "Orders"),
        ("Logbook", "Logbook"),
        ("CosmicLoop", "Cosmic"), ("CosmicPlanner", "Cosmic"), ("Cosmic", "Cosmic"),
        ("DeliveryLoop", "Deliveries"), ("DeliveryPlanning", "Deliveries"), ("Deliveries", "Deliveries"),
        ("TribeLoop", "Tribes"), ("TribePlanning", "Tribes"), ("Tribes", "Tribes"),
        ("GrandCompany", "GrandCompany"),
        ("Ocean", "Ocean"),
        ("Diadem", "Diadem"),
        ("Workbench", "Workbench"),
        ("Levequests", "Levequests"),
        ("Relics", "Relics"),
    };

    /// <summary>The folders a module may have, each a namespace of its own.</summary>
    private static readonly string[] ModuleFolders = { "Logic", "Data", "Game", "Run", "UI" };

    /// <summary>Libraries that need the game: nothing in a Logic folder may use them (the tests compile those folders alone).</summary>
    private static readonly string[] GameLibraries = { "Dalamud", "FFXIVClientStructs", "ECommons", "Lumina" };

    private sealed record Breach(string File, string What, int Line, string Text);

    [Fact]
    public void The_hunter_and_order_run_read_the_same_duty_flags()
    {
        var src = SourceFolder();
        foreach (var file in new[] { "Core/Workers/Hunter.cs", "Modules/Orders/Run/RunEngine.Safety.cs" })
        {
            var caller = CodeOnly(File.ReadAllText(Path.Combine(src, file)));
            Assert.Contains("GameState.InDuty", caller);
            Assert.DoesNotContain("ConditionFlag.BoundByDuty", caller);
        }

        var state = CodeOnly(File.ReadAllText(Path.Combine(src, "Core/Game/GameState.cs")));
        var duty = Regex.Match(state, @"\bInDuty\s*=>\s*([^;]+);").Groups[1].Value;
        var flags = Regex.Matches(duty, @"ConditionFlag\.(\w+)").Select(m => m.Groups[1].Value).Order();
        Assert.Equal(new[] { "BoundByDuty", "BoundByDuty56", "BoundByDuty95" }, flags);
    }

    [Fact]
    public void Craft_duration_requests_from_the_run_page_never_read_live_specialist_stock()
    {
        var src = SourceFolder();
        var plans = CodeOnly(File.ReadAllText(Path.Combine(src, "Core/Data/PlanService.cs")));
        var request = Regex.Match(plans, @"private RaphaelRequest\? Request\(.*?\n    \}", RegexOptions.Singleline);
        Assert.True(request.Success);
        Assert.DoesNotContain("GameState.Delineations", request.Value);
        Assert.DoesNotContain("GameState.BagCount", request.Value);
        var worker = CodeOnly(File.ReadAllText(Path.Combine(src, "Core/Workers/Crafter.cs")));
        Assert.Contains("GameState.Delineations", worker);
    }

    [Fact]
    public void A_rebuilt_order_checks_required_quality_before_sourcing_again()
    {
        var src = Path.Combine(SourceFolder(), "Modules/Orders/Run");
        var controls = CodeOnly(File.ReadAllText(Path.Combine(src, "RunEngine.Controls.cs")));
        var replan = Regex.Match(controls, @"private void PlanAgainForNewSettings\(\).*?\n    \}", RegexOptions.Singleline);
        Assert.True(replan.Success);
        Assert.DoesNotContain("BeginBookStop(", replan.Value);
        Assert.DoesNotContain("StartRetainers(", replan.Value);
        Assert.Contains("CheckBeforeSourcing(", replan.Value);
        var engine = CodeOnly(File.ReadAllText(Path.Combine(src, "RunEngine.cs")));
        Assert.Contains("CheckBeforeSourcing();", engine);
        var check = Regex.Match(engine, @"private void CheckBeforeSourcing\(.*?\n    \}", RegexOptions.Singleline);
        Assert.True(check.Success);
        Assert.Contains("qualityChecks = Crafter.CheckList(", check.Value);
        Assert.Contains("Stage = RunStage.CheckRecipes", check.Value);
        Assert.Contains("plans.CheckFloors(", engine);
    }

    [Fact]
    public void Active_order_checks_revalidate_the_plan_before_accepting_any_pending_result()
    {
        var engine = CodeOnly(File.ReadAllText(Path.Combine(SourceFolder(), "Modules/Orders/Run/RunEngine.cs")));
        var before = Regex.Match(engine, @"if \(Stage == RunStage\.CheckRecipes\).*?plans\.CheckFloors\(", RegexOptions.Singleline);
        Assert.True(before.Success);
        Assert.Contains("SettingsChangedSincePlanned", before.Value);
        Assert.Contains("plannedWith.OutOfDate(plans.PlannedSettings)", before.Value);
        Assert.Contains("PlanAgainForNewSettings()", before.Value);
        Assert.Contains("ReferenceEquals(qualityPlan, plans.Plan)", before.Value);
        Assert.Contains("CheckBeforeSourcing(previousPools, qualityChecks)", before.Value);
    }

    [Fact]
    public void Fishing_rechecks_grouped_departures_before_reusing_a_stand_or_travelling_to_a_new_one()
    {
        var folder = Path.Combine(SourceFolder(), "Core/Workers/Fishing");
        var rod = CodeOnly(File.ReadAllText(Path.Combine(folder, "Fisher.Rod.cs")));
        var start = Regex.Match(rod, @"private void StartStand\(.*?\n    \}", RegexOptions.Singleline);
        Assert.True(start.Success);
        var firstTrip = start.Value.IndexOf("TravelToStand(", StringComparison.Ordinal);
        Assert.True(firstTrip > 0);
        var departure = start.Value[..firstTrip];
        Assert.Contains("Ranked(fresh: true, departing: true)", departure);
        Assert.Contains("GameState.BagCount(bait)", departure);
        Assert.Contains("Go(Step.Bait)", departure);
        var choose = CodeOnly(File.ReadAllText(Path.Combine(folder, "Fisher.Choose.cs")));
        Assert.Contains("Vector3.Distance(from, standPos)", choose);
        Assert.Contains("rodCompanions.Prefer(", choose);
    }

    [Fact]
    public void Fishing_tries_an_ordinary_trip_before_a_stand_counts_as_failed()
    {
        var rod = CodeOnly(File.ReadAllText(Path.Combine(SourceFolder(), "Core/Workers/Fishing/Fisher.Rod.cs")));
        var tick = Regex.Match(rod, @"private void TravelTick\(.*?\n    \}", RegexOptions.Singleline).Value;
        var again = Regex.Match(tick, @"if \(StandTrips\.TryOrdinary\(.*?\n            \}", RegexOptions.Singleline);
        Assert.True(again.Success);
        Assert.Contains("ordinaryHole = spot.Id", again.Value);
        Assert.Contains("TravelToStand(spot)", again.Value);
        Assert.True(again.Index < tick.IndexOf("StandFailed(", StringComparison.Ordinal));
        // A refused or open ticket question ends the trip, and a trip that left the zone is not tried again from there.
        var ticket = tick.IndexOf("travel.TicketFailure", StringComparison.Ordinal);
        var left = Regex.Match(tick, @"if \(!sameZone && straightTrip\).*?\n            \}", RegexOptions.Singleline);
        Assert.True(ticket > 0 && left.Success && ticket < left.Index && left.Index < again.Index);
        Assert.Contains("Go(Step.Choose)", left.Value);
        Assert.DoesNotContain("Rest(", left.Value);
        Assert.Contains("LimitStandTravel(StandTrips.Straight(SharedTrip,", rod);
    }

    [Fact]
    public void A_changed_zone_stops_the_grouped_approach_before_using_old_stand_coordinates()
    {
        var worker = CodeOnly(File.ReadAllText(Path.Combine(SourceFolder(), "Core/Workers/Fishing/Fisher.cs")));
        var tick = Regex.Match(worker, @"public void Tick\(\).*?\n    \}", RegexOptions.Singleline);
        Assert.True(tick.Success);
        var dispatch = tick.Value.IndexOf("case Step.Travel:", StringComparison.Ordinal);
        Assert.True(dispatch > 0);
        var guard = Regex.Match(tick.Value[..dispatch], @"if \(StandTrips\.ChooseAgain\(SharedTrip.*?\n        \}", RegexOptions.Singleline);
        Assert.True(guard.Success);
        Assert.Contains("TerritoryType", guard.Value);
        foreach (var phase in new[] { "Land", "Face", "CastCheck", "Jiggle" })
            Assert.Contains("Step." + phase, guard.Value);
        // Travel itself tells a zone line the trip ran over from a player who left, and stops the run for the latter.
        Assert.DoesNotContain("Step.Travel", guard.Value);
        Assert.Contains("travel.Cancel()", guard.Value);
        Assert.Contains("Navigator.Stop()", guard.Value);
        Assert.Contains("Go(Step.Choose)", guard.Value);
    }

    [Fact]
    public void Modules_and_the_core_keep_to_themselves()
    {
        var src = SourceFolder();
        var breaches = Breaches(src);
        var found = breaches.Select(b => (b.File, b.What)).Distinct().ToHashSet();
        var listed = KnownExceptions.Select(k => (k.File, k.What)).ToList();

        Assert.True(listed.Count == listed.Distinct().Count(), "An exception is listed twice: "
            + string.Join(", ", listed.GroupBy(k => k).Where(g => g.Count() > 1).Select(g => $"{g.Key.File} -> {g.Key.What}")));

        var unlisted = breaches.Where(b => !listed.Contains((b.File, b.What))).ToList();
        var gone = listed.Where(k => !found.Contains(k)).ToList();
        var problems = new List<string>();
        if (unlisted.Count > 0)
            problems.Add("A rule of the source tree is broken (modules don't reference each other, the core references no module, "
                         + "neither holds the plugin, Logic folders use no game library):\n"
                         + string.Join("\n", unlisted.GroupBy(b => (b.File, b.What)).Select(g =>
                             $"  {g.Key.File} references {g.Key.What} (line {string.Join(", ", g.Select(b => b.Line).Distinct().Take(8))}): {g.First().Text}")));
        if (gone.Count > 0)
            problems.Add("These listed exceptions no longer occur; take them out of KnownExceptions:\n"
                         + string.Join("\n", gone.Select(k => $"  {k.File} -> {k.What}")));
        Assert.True(problems.Count == 0, string.Join("\n\n", problems));
    }

    [Fact]
    public void The_source_tree_is_the_root_files_the_core_and_the_modules()
    {
        var src = SourceFolder();
        Assert.Equal(new[] { "Configuration.cs", "Plugin.cs", "Services.cs" },
            Directory.GetFiles(src).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "Core", "Modules" },
            Directory.GetDirectories(src).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "Data", "Game", "Logic", "UI", "Workers" },
            Directory.GetDirectories(Path.Combine(src, "Core")).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        // Directly in Core sits its front door and nothing else: what a module is to the core, and the core as the modules get it.
        Assert.Equal(new[] { "CoreContext.cs", "Module.cs" },
            Directory.GetFiles(Path.Combine(src, "Core")).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        foreach (var module in Directory.GetDirectories(Path.Combine(src, "Modules")))
            foreach (var folder in Directory.GetDirectories(module).Select(Path.GetFileName))
                Assert.True(ModuleFolders.Contains(folder), $"{Path.GetFileName(module)} has a folder {folder}; a module has only {string.Join(", ", ModuleFolders)}.");
    }

    [Fact]
    public void Every_file_is_in_the_namespace_of_its_folder()
    {
        var src = SourceFolder();
        var wrong = new List<string>();
        foreach (var path in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var folder = Path.GetDirectoryName(Path.GetRelativePath(src, path))!.Replace('\\', '/');
            var expected = "Provenance" + (folder.Length > 0 ? "." + folder.Replace('/', '.') : "");
            var declared = Regex.Match(CodeOnly(File.ReadAllText(path)), @"^namespace\s+([\w.]+)\s*;", RegexOptions.Multiline).Groups[1].Value;
            if (declared != expected) wrong.Add($"{Path.GetRelativePath(src, path).Replace('\\', '/')}: namespace {declared}, expected {expected}");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Theory]
    // A module named in a comment or in a text is no reference.
    [InlineData("Modules/Tribes/Run/A.cs", "// see Provenance.Modules.Cosmic.Run\nclass A { string s = \"Cosmic.Run.X and plugin.CosmicLoop\"; }", "")]
    // A using line, a full name and a part name of another module are.
    [InlineData("Modules/Tribes/Run/A.cs", "using Provenance.Modules.Cosmic.Logic;\nclass A { }", "Modules.Cosmic")]
    [InlineData("Modules/Tribes/Run/A.cs", "using Planet = Provenance.Modules.Cosmic.Logic.Planet;\nclass A { }", "Modules.Cosmic")]
    [InlineData("Modules/Tribes/Run/A.cs", "class A { int x = Provenance.Modules.Cosmic.Game.Cosmic.Credits; }", "Modules.Cosmic")]
    [InlineData("Modules/Tribes/Run/A.cs", "class A { int x = Modules.Cosmic.Game.Cosmic.Credits; }", "Modules.Cosmic")]
    [InlineData("Modules/Tribes/Run/A.cs", "class A { int x = Cosmic.Game.Cosmic.Credits; }", "Modules.Cosmic")]
    [InlineData("Modules/Tribes/Run/A.cs", "class A { object x = new Cosmic.CosmicSettings(); }", "Modules.Cosmic")]
    // Also inside the braces of an interpolated text, which is code.
    [InlineData("Modules/Tribes/Run/A.cs", "class A { string s = $\"score {Cosmic.Game.Cosmic.Score:N0} \\\"x\\\"\"; }", "Modules.Cosmic")]
    // Its own module, by any name, is fine; so are members that are merely called like a module.
    [InlineData("Modules/Tribes/Run/A.cs", "using Provenance.Modules.Tribes.Logic;\nclass A { int x = Game.Tribes.Seed + Modules.Tribes.Game.Tribes.Seed; bool b = catalog.Tribes is { Tribes.Count: > 0 } && Cosmic.Count > 0; }", "")]
    // The core references no module.
    [InlineData("Core/Data/A.cs", "using Provenance.Modules.Tribes.Data;\nclass A { }", "Modules.Tribes")]
    [InlineData("Core/UI/A.cs", "class A { bool b = Modules.Deliveries.Game.Deliveries.Loaded; }", "Modules.Deliveries")]
    [InlineData("Core/UI/A.cs", "class A { int n = registry.Modules.Count; }", "")]
    // Reaching another module through the plugin object.
    [InlineData("Modules/Tribes/Run/A.cs", "class A { bool b = plugin.CosmicLoop.Active || Plugin.Runs.Active || plugin.TribeLoop.Active; }", "Plugin|plugin.CosmicLoop|plugin.Runs")]
    [InlineData("Modules/Tribes/Run/A.cs", "class A { bool b = plugin.Cosmic.Loop.Active || plugin.Tribes.Loop.Active; }", "plugin.Cosmic")]
    [InlineData("Modules/Levequests/UI/A.cs", "class A { object page = plugin.Relics.Page; }", "plugin.Relics")]
    [InlineData("Core/Workers/A.cs", "class A { bool b = this.plugin.TribeLoop.Active; object p = plugin.Plans; }", "plugin.TribeLoop")]
    // Neither the core nor a module holds the plugin: they get the core object.
    [InlineData("Modules/Tribes/Run/A.cs", "class A { A(Plugin plugin) { } }", "Plugin")]
    [InlineData("Core/Workers/A.cs", "class A { private readonly Plugin owner; }", "Plugin")]
    [InlineData("Core/Data/A.cs", "class A { string v = Plugin.Version; }", "Plugin")]
    [InlineData("Core/UI/A.cs", "class A { object o = (Plugin)x; object l = new List<Plugin>(); object t = typeof(Plugin); }", "Plugin")]
    [InlineData("Core/Workers/A.cs", "class A { private Plugin? owner; }", "Plugin")]
    [InlineData("Core/Workers/A.cs", "class A { private Plugin[] owners; private Plugin?[] others; }", "Plugin")]
    [InlineData("Core/Workers/A.cs", "class A { Func<Plugin, bool> f; }", "Plugin")]
    [InlineData("Modules/Orders/Run/A.cs", "class A { Dictionary<string, Plugin> d; }", "Plugin")]
    [InlineData("Modules/Orders/Run/A.cs", "class A { object p = host as Plugin; }", "Plugin")]
    [InlineData("Modules/Orders/Run/A.cs", "class A { bool b = host is Plugin; bool c = host is not Plugin; }", "Plugin")]
    [InlineData("Core/UI/A.cs", "class A : IDisposable, Plugin { }", "Plugin")]
    [InlineData("Core/UI/A.cs", "class A<T> where T : Plugin { }", "Plugin")]
    [InlineData("Core/Game/A.cs", "class A { string v = Provenance.Plugin.Version; }", "Plugin")]
    [InlineData("Core/Game/A.cs", "class A { global::Provenance.Plugin owner; }", "Plugin")]
    [InlineData("Modules/Tribes/Game/A.cs", "using Host = Provenance.Plugin;\nclass A { Host owner; }", "Plugin")]
    // Something merely called Plugin, another library's namespace, a comment and a text are no reference.
    [InlineData("Core/UI/A.cs", "using Dalamud.Plugin;\nusing Dalamud.Plugin.Services;\nclass A : IDalamudPlugin { IDalamudPluginInterface PluginInterface; List<PluginConflicts> c; "
                                + "Func<OtherPlugins, PluginStatus?> f; float w = ImGui.CalcTextSize(status.Plugin).X; string? n = status?.Plugin; PluginStatus[] all; bool b = x is PluginStatus; }", "")]
    [InlineData("Core/Logic/Run/A.cs", "record S(string Plugin, string State) { public bool Named => Plugin?.Length > 0 && (Plugin ?? State) != State; }", "")]
    [InlineData("Core/Logic/Run/A.cs", "record S(string Plugin, int N);\nclass A { string n = s.Plugin; } // Plugin.cs lists them", "")]
    [InlineData("Core/Game/A.cs", "using Dalamud.Plugin;\nusing Dalamud.Plugin.Services;\nclass A { string s = \"Plugin plugin\"; IDalamudPluginInterface i; OtherPlugins o; }", "")]
    // A module's settings, reached through the configuration.
    [InlineData("Core/UI/A.cs", "class A { bool b = core.Config.Cosmic.Classes.Count > 0; }", "Config.Cosmic")]
    [InlineData("Core/Data/A.cs", "class A { int n = config().Favourites.Count + config().Stock.Count; }", "Config.Favourites")]
    [InlineData("Modules/Orders/UI/A.cs", "class A { bool b = Context.Config.Tribes.Seen; int n = Config.Favourites.Count; }", "Config.Tribes")]
    [InlineData("Modules/Cosmic/UI/A.cs", "class A { bool b = Config.Cosmic.Classes.Count > 0 && core.Config.Order.IsEmpty && core.Config.Crafting.Hq; }", "")]
    // The configuration under another name: a parameter, a field, a local, with ! or ?, in a property pattern.
    [InlineData("Core/Data/A.cs", "class A { static int N(Configuration cfg) => cfg.Tribes.LeftOut.Count + cfg.Stock.Count; }", "Config.Tribes")]
    [InlineData("Core/Data/A.cs", "class A { void M() { var c = config(); var n = c.Cosmic.Classes.Count; } }", "Config.Cosmic")]
    [InlineData("Core/Workers/A.cs", "class A { private readonly Configuration? held; bool B => held!.Cosmic.UseConsumables; }", "Config.Cosmic")]
    [InlineData("Core/Workers/A.cs", "class A { void M() { var settings = core.Config; var n = settings!.Deliveries.Goal; var m = settings?.Favourites; } }", "Config.Deliveries|Config.Favourites")]
    [InlineData("Core/UI/A.cs", "class A { bool b = core.Config is { Cosmic.Classes.Count: > 0 }; bool c = core is { Config: { Tribes: not null } }; }", "Config.Cosmic|Config.Tribes")]
    [InlineData("Modules/Cosmic/Data/A.cs", "class A { void M() { var c = core.Config; var t = c.Tribes; var mine = c.Cosmic; } }", "Config.Tribes")]
    // Its own settings under any name are fine, and so is something else that has a member called like a module.
    [InlineData("Modules/Cosmic/Data/A.cs", "class A { void M(Configuration cfg) { var s = cfg.Cosmic; var c = core.Config; var o = c.Order; var g = c.Cosmic.Goal; } }", "")]
    [InlineData("Core/Workers/A.cs", "class A { void M() { var c = core.Config.Crafting; var job = Current; bool b = job.Cosmic && c.Hq && Current.Cosmic; var s = core.Config.Security; } }", "")]
    [InlineData("Core/Data/A.cs", "class A { void M(Configuration cfg) { var n = cfg.Crafting.Hq; var d = other.Deliveries.Count; var t = plan.Tribes; } }", "")]
    // A module's game data, reached through the catalogue.
    [InlineData("Modules/Tribes/Run/A.cs", "class A { object d = core.Plans.Catalog?.Cosmic(); object t = catalog.Tribes(); }", "Catalog.Cosmic")]
    [InlineData("Core/Data/A.cs", "class A { object d = catalog.Deliveries; object r = catalog.CosmicRecipe(1); }", "Catalog.Deliveries")]
    // A name for a parent of the modules would let them be reached without their own name showing.
    [InlineData("Core/Data/A.cs", "using M = Provenance.Modules;\nclass A { int x = M.Cosmic.Game.Cosmic.Credits; }", "alias Provenance.Modules")]
    [InlineData("Core/UI/A.cs", "using M = global::Provenance.Modules;\nclass A { }", "alias Provenance.Modules")]
    [InlineData("Modules/Tribes/Run/A.cs", "using P = Provenance;\nclass A { int x = P.Modules.Cosmic.Game.Cosmic.Credits; }", "alias Provenance")]
    [InlineData("Core/UI/A.cs", "using Provenance.Modules;\nclass A { int x = Cosmic.Game.Cosmic.Credits; }", "using Provenance.Modules")]
    // A name for its own module, for a type or for a part of the core is fine.
    [InlineData("Modules/Tribes/Run/A.cs", "using Step = Provenance.Modules.Tribes.Logic.Step;\nusing T = Provenance.Modules.Tribes;\nusing Jobs = Provenance.Core.Logic.Character.ClassJobs;\nusing Provenance.Core;\nclass A { }", "")]
    // Logic folders use no game library.
    [InlineData("Core/Logic/Fishing/A.cs", "using Dalamud.Game;\nclass A { }", "Dalamud")]
    [InlineData("Modules/Cosmic/Logic/A.cs", "class A { object o = Lumina.Excel.Sheets.Item.Empty; }", "Lumina")]
    [InlineData("Modules/Cosmic/Logic/A.cs", "// Follows Dalamud's own table.\nclass A { string s = \"ECommons.dll\"; }", "")]
    // The root files may know everything.
    [InlineData("Plugin.cs", "using Provenance.Modules.Cosmic.Run;\nclass Plugin { bool b = plugin.CosmicLoop.Active; }", "")]
    public void The_check_finds_what_it_should(string file, string source, string expected)
    {
        var modules = new[] { "Orders", "Cosmic", "Tribes", "Deliveries" };
        var rootTypes = new Dictionary<string, IReadOnlyCollection<string>> { ["Cosmic"] = new[] { "CosmicSettings" } };
        var settings = new Dictionary<string, string> { ["Favourites"] = "Orders", ["Cosmic"] = "Cosmic", ["Deliveries"] = "Deliveries", ["Tribes"] = "Tribes" };
        var found = BreachesIn(file, source, modules, rootTypes, settings).Select(b => b.What).Distinct().OrderBy(w => w, StringComparer.Ordinal);
        Assert.Equal(expected, string.Join("|", found));
    }

    [Fact]
    public void Nothing_brings_names_in_from_outside_the_file()
    {
        var src = SourceFolder();
        // A global using would open a namespace for every file at once, with nothing to see in the files that use it.
        var global = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Where(p => HasGlobalUsing(File.ReadAllText(p)))
            .Select(p => Path.GetRelativePath(src, p).Replace('\\', '/')).ToList();
        Assert.True(global.Count == 0, "A global using opens a namespace for every file, past this check: " + string.Join(", ", global));
        // So would a Using item in the project file, or in a Directory.Build file above it.
        var project = Path.GetFullPath(Path.Combine(src, ".."));
        var builds = Directory.GetFiles(project, "*.csproj").ToList();
        Assert.True(builds.Count > 0, "The plugin's project file wasn't found in " + project);
        for (var dir = new DirectoryInfo(project); dir != null; dir = dir.Parent)
        {
            builds.AddRange(new[] { "Directory.Build.props", "Directory.Build.targets" }.Select(n => Path.Combine(dir.FullName, n)).Where(File.Exists));
            if (Directory.Exists(Path.Combine(dir.FullName, ".git")) || File.Exists(Path.Combine(dir.FullName, ".git"))) break;
        }
        var withUsing = builds.Where(p => HasUsingItem(File.ReadAllText(p))).Select(Path.GetFileName).ToList();
        Assert.True(withUsing.Count == 0, "A <Using> item opens a namespace for every file, past this check: " + string.Join(", ", withUsing));
    }

    [Fact]
    public void The_root_files_keep_to_what_the_check_assumes()
    {
        var src = SourceFolder();
        // Who owns a setting is read from the type as Configuration.cs writes it: from Modules. on, with no using to shorten it.
        var configuration = CodeOnly(File.ReadAllText(Path.Combine(src, "Configuration.cs")));
        Assert.False(OpensTheModules(configuration),
            "Configuration.cs opens the modules' namespace with a using line: write the settings types in full (Modules.Cosmic.CosmicSettings), so the check can read whose they are.");
        // Services.cs is the game's services and nothing of Provenance: every file may use it.
        var services = CodeOnly(File.ReadAllText(Path.Combine(src, "Services.cs")));
        Assert.False(NamesThePluginOrAModule(services), "Services.cs names the plugin or a module: everything in the core and the modules reaches it.");
    }

    [Theory]
    [InlineData("global using System;\nnamespace N;", true)]
    [InlineData("  global using static Provenance.Modules.Cosmic.Game.Cosmic;", true)]
    [InlineData("using System;\n// global using System.Linq;\nclass A { string s = \"global using X;\"; int n = global::System.Math.Abs(1); }", false)]
    public void A_global_using_is_seen(string source, bool expected) => Assert.Equal(expected, HasGlobalUsing(source));

    [Theory]
    [InlineData("<Project><ItemGroup><Using Include=\"Provenance.Modules.Cosmic\" /></ItemGroup></Project>", true)]
    [InlineData("<Project><ItemGroup>\n  <Using\n    Include=\"System.Linq\" />\n</ItemGroup></Project>", true)]
    [InlineData("<Project><!-- <Using Include=\"X\" /> --><ItemGroup><PackageReference Include=\"UsingThings\" /><Usings>no</Usings></ItemGroup></Project>", false)]
    public void A_using_item_in_a_project_file_is_seen(string xml, bool expected) => Assert.Equal(expected, HasUsingItem(xml));

    [Theory]
    [InlineData("using Provenance.Modules.Cosmic;\nclass Configuration { public CosmicSettings Cosmic { get; set; } }", true)]
    [InlineData("using M = Provenance.Modules;\nclass Configuration { }", true)]
    [InlineData("using P = Provenance;\nclass Configuration { }", true)]
    [InlineData("using Provenance.Core.Logic.Orders;\nclass Configuration { public Modules.Cosmic.CosmicSettings Cosmic { get; set; } }", false)]
    public void A_using_that_opens_the_modules_is_seen(string source, bool expected) => Assert.Equal(expected, OpensTheModules(CodeOnly(source)));

    [Theory]
    [InlineData("class Services { internal static Plugin Owner; }", true)]
    [InlineData("class Services { internal static Modules.Orders.Run.RunEngine Runs; }", true)]
    [InlineData("using Dalamud.Plugin;\nusing Dalamud.Plugin.Services;\nclass Services { [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!; }", false)]
    public void The_plugin_or_a_module_named_in_a_root_file_is_seen(string source, bool expected) => Assert.Equal(expected, NamesThePluginOrAModule(CodeOnly(source)));

    /// <summary>A <c>global using</c> line (in code, not in a comment or a text).</summary>
    private static bool HasGlobalUsing(string source) => Regex.IsMatch(CodeOnly(source), @"^\s*global\s+using\b", RegexOptions.Multiline);

    /// <summary>A <c>Using</c> item in a project file (not one that is commented out).</summary>
    private static bool HasUsingItem(string xml) => Regex.IsMatch(Regex.Replace(xml, "<!--.*?-->", "", RegexOptions.Singleline), @"<Using[\s/>]");

    /// <summary>A using line (plain, static or an alias) for the modules' namespace, something in it, or all of Provenance by another name.</summary>
    private static bool OpensTheModules(string code)
        => Regex.IsMatch(code, @"\busing\b[^;]*\bProvenance\s*\.\s*Modules\b") || Regex.IsMatch(code, @"\busing\s+[A-Za-z_]\w*\s*=\s*(?:global\s*::\s*)?Provenance\s*;");

    private static bool NamesThePluginOrAModule(string code) => PluginTypeUses(code).Any() || Regex.IsMatch(code, @"(?<!\w)Modules\s*\.");

    // ---------------------------------------------------------------- the check

    private static List<Breach> Breaches(string src)
    {
        var modulesFolder = Path.Combine(src, "Modules");
        var modules = Directory.GetDirectories(modulesFolder).Select(d => Path.GetFileName(d)!).ToArray();
        // The types a module declares directly in its own folder (its settings): "Cosmic.CosmicSettings" names the module too.
        var rootTypes = modules.ToDictionary(m => m, m => (IReadOnlyCollection<string>)Directory.GetFiles(Path.Combine(modulesFolder, m), "*.cs")
            .SelectMany(f => Regex.Matches(CodeOnly(File.ReadAllText(f)), @"\b(?:class|struct|interface|enum|record)\s+(?:(?:struct|class)\s+)?([A-Za-z_]\w*)")
                .Select(x => x.Groups[1].Value))
            .Distinct().ToList());
        var settings = ModuleSettings(File.ReadAllText(Path.Combine(src, "Configuration.cs")), modules);
        var all = new List<Breach>();
        foreach (var path in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
            all.AddRange(BreachesIn(Path.GetRelativePath(src, path).Replace('\\', '/'), File.ReadAllText(path), modules, rootTypes, settings));
        return all;
    }

    /// <summary>
    /// The settings each module owns: the properties of the configuration whose type comes from that module
    /// (<c>public Modules.Cosmic.CosmicSettings Cosmic</c>), by name.
    /// </summary>
    private static Dictionary<string, string> ModuleSettings(string configuration, IReadOnlyList<string> modules)
    {
        var owned = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(CodeOnly(configuration), @"\bpublic\s+([\w.<>,\s]+?)\s+([A-Za-z_]\w*)\s*\{\s*get\s*;"))
            if (Regex.Match(m.Groups[1].Value, @"\bModules\s*\.\s*([A-Za-z_]\w*)") is { Success: true } type && modules.Contains(type.Groups[1].Value))
                owned[m.Groups[2].Value] = type.Groups[1].Value;
        return owned;
    }

    [Fact]
    public void The_check_knows_the_settings_of_the_modules()
    {
        var src = SourceFolder();
        var modules = Directory.GetDirectories(Path.Combine(src, "Modules")).Select(d => Path.GetFileName(d)!).ToArray();
        var settings = ModuleSettings(File.ReadAllText(Path.Combine(src, "Configuration.cs")), modules);
        Assert.Equal("Cosmic", settings.GetValueOrDefault("Cosmic"));
        Assert.Equal("Deliveries", settings.GetValueOrDefault("Deliveries"));
        Assert.Equal("Tribes", settings.GetValueOrDefault("Tribes"));
        Assert.Equal("Orders", settings.GetValueOrDefault("Favourites"));
        // The core's own settings are nobody's.
        Assert.False(settings.ContainsKey("Order"));
        Assert.False(settings.ContainsKey("Crafting"));
    }

    /// <summary>The rules one file breaks. <paramref name="file"/> is its path below <c>src</c>, with forward slashes.</summary>
    /// <param name="settings">The configuration's properties that are a module's settings, with the module (<see cref="ModuleSettings"/>).</param>
    private static List<Breach> BreachesIn(string file, string source, IReadOnlyList<string> modules, IReadOnlyDictionary<string, IReadOnlyCollection<string>> rootTypes,
        IReadOnlyDictionary<string, string> settings)
    {
        var found = new List<Breach>();
        var parts = file.Split('/');
        if (parts.Length == 1) return found; // Plugin.cs, Services.cs, Configuration.cs
        var code = CodeOnly(source);
        var lines = source.Split('\n');
        var inCore = parts[0] == "Core";
        var own = parts[0] == "Modules" ? parts[1] : null;

        void Add(string what, int index)
        {
            var line = code.AsSpan(0, index).Count('\n');
            found.Add(new Breach(file, what, line + 1, lines[line].Trim()));
        }

        const string notInAName = @"(?<![\w.])";
        const string dot = @"\s*\.\s*";

        // The full name (using lines and alias lines have it too) and the name from Provenance on: Modules.Y.
        foreach (Match m in Regex.Matches(code, notInAName + "(?:Provenance" + dot + ")?Modules" + dot + @"([A-Za-z_]\w*)"))
        {
            var module = m.Groups[1].Value;
            if (!modules.Contains(module)) continue;
            if (inCore || module != own) Add("Modules." + module, m.Index);
        }
        // From inside the modules, another module by its own name: Y.Logic., Y.Data., Y.Game., Y.Run., Y.UI., Y.<its settings type>.
        if (own != null)
            foreach (var module in modules.Where(m => m != own))
            {
                var next = ModuleFolders.Concat(rootTypes.TryGetValue(module, out var types) ? types : Array.Empty<string>());
                foreach (Match m in Regex.Matches(code, notInAName + module + dot + "(?:" + string.Join("|", next.Select(Regex.Escape)) + @")\b"))
                    Add("Modules." + module, m.Index);
            }
        // Through the plugin object: plugin.Runs, Plugin.CosmicLoop ...
        foreach (Match m in Regex.Matches(code, @"(?<!\w)[Pp]lugin" + dot + "(" + string.Join("|", PluginMembers.Select(p => p.Member)) + @")\b"))
        {
            var member = m.Groups[1].Value;
            var module = PluginMembers.First(p => p.Member == member).Module;
            if (inCore || module != own) Add("plugin." + member, m.Index);
        }
        // A name for a parent of the modules (using M = Provenance.Modules; using P = Provenance;), and in the core the
        // modules' namespace opened as a whole: a module could then be reached without the names above showing.
        foreach (Match m in Regex.Matches(code, @"\busing\s+[A-Za-z_]\w*\s*=\s*(?:global\s*::\s*)?(Provenance(?:" + dot + @"Modules)?)\s*;"))
            Add("alias " + Regex.Replace(m.Groups[1].Value, @"\s", ""), m.Index);
        if (inCore)
            foreach (Match m in Regex.Matches(code, @"\busing\s+(?:global\s*::\s*)?Provenance" + dot + @"Modules\s*;"))
                Add("using Provenance.Modules", m.Index);
        // The plugin itself: as a type (a field, a parameter, a cast, a type argument) or by a static member. The core and
        // the modules get the core object instead, which leads to no module.
        foreach (var index in PluginTypeUses(code))
            Add("Plugin", index);
        // A module's settings in the configuration, under whatever name this file has for it: Config.Cosmic,
        // core.Config!.Tribes, config().Deliveries, cfg.Cosmic, Config is { Cosmic: ... }.
        if (settings.Count > 0)
        {
            var configuration = "(?:" + string.Join("|", ConfigurationNames(code).Select(Regex.Escape)) + @")(?:\s*\(\s*\))?";
            var setting = "(" + string.Join("|", settings.Keys.Select(Regex.Escape)) + @")\b";
            var ways = new[]
            {
                @"\b" + configuration + @"\s*[!?]?" + dot + setting,
                @"\b" + configuration + @"\s*(?:!\s*)?(?:\bis\s+(?:not\s+)?|:\s*)\{\s*" + setting,
            };
            foreach (var way in ways)
                foreach (Match m in Regex.Matches(code, way))
                {
                    var member = m.Groups[1].Value;
                    if (inCore || settings[member] != own) Add("Config." + member, m.Index);
                }
        }
        // A module's game data in the catalogue: catalog.Cosmic(), Plans.Catalog?.Tribes() ...
        foreach (Match m in Regex.Matches(code, @"\b[Cc]atalog\s*\??" + dot + "(" + string.Join("|", modules.Select(Regex.Escape)) + @")\b"))
        {
            var module = m.Groups[1].Value;
            if (inCore || module != own) Add("Catalog." + module, m.Index);
        }
        // Logic folders: no game library, by using line or by full name.
        if (parts.Contains("Logic"))
            foreach (Match m in Regex.Matches(code, notInAName + "(" + string.Join("|", GameLibraries) + ")" + dot))
                Add(m.Groups[1].Value, m.Index);
        return found;
    }

    /// <summary>
    /// Where a file uses the plugin as a type or by its full name (positions in <paramref name="code"/>, which has its
    /// comments and texts blanked). Something merely called Plugin on another type (<c>status.Plugin</c>), a longer
    /// name (<c>IDalamudPlugin</c>, <c>PluginConflicts</c>) and Dalamud's own namespace (<c>Dalamud.Plugin.Services</c>)
    /// are none of it.
    /// </summary>
    private static IEnumerable<int> PluginTypeUses(string code)
    {
        const string name = @"(?<![\w.])Plugin\b";
        var ways = new[]
        {
            // Plugin plugin, Plugin Owner { get; }, Plugin.Version
            name + @"(?:\s+[A-Za-z_@]|\s*\.)",
            // Plugin? owner (not Plugin?.Length or Plugin ?? x on a member called Plugin), Plugin[], Plugin?[]
            name + @"\?(?![?.\[])",
            name + @"\??\s*\[[\s,]*\]",
            // (Plugin)x, typeof(Plugin), List<Plugin>
            @"[(<]\s*Plugin\s*\??\s*[)>]",
            // One type argument among others: Func<Plugin, bool>, Dictionary<string, Plugin>
            @"<[\w\s,.?\[\]<>]*?" + name + @"\s*\??\s*(?:\[[\s,]*\]\s*)?[,>]",
            // new Plugin, as Plugin, is Plugin, is not Plugin
            @"\b(?:new|as|is|is\s+not)\s+Plugin\b",
            // class A : Plugin, where T : Plugin
            @"\b(?:class|struct|record|interface)\s+[^{;]*?:\s*[^{;]*?" + name,
            @"\bwhere\s+\w+\s*:\s*[^{;=]*?" + name,
            // By its full name, whatever stands around it: Provenance.Plugin, global::Provenance.Plugin, an alias of it
            @"\bProvenance\s*\.\s*Plugin\b",
        };
        return ways.SelectMany(way => Regex.Matches(code, way).Select(m => m.Index));
    }

    /// <summary>
    /// The names the configuration goes by in a file: <c>Config</c> and <c>config</c> (the core object's and the
    /// pages' property, the plan service's <c>config()</c>), whatever is declared as a <c>Configuration</c> (a field,
    /// a parameter, a local) and a local taken straight from one (<c>var c = core.Config;</c>, <c>var cfg = config();</c>).
    /// Per file, not per scope: a name that is the configuration anywhere in the file counts everywhere in it.
    /// </summary>
    private static IReadOnlyCollection<string> ConfigurationNames(string code)
    {
        var names = new HashSet<string>(StringComparer.Ordinal) { "Config", "config" };
        foreach (Match m in Regex.Matches(code, @"(?<![\w.])Configuration\s*\??\s+([A-Za-z_]\w*)")) names.Add(m.Groups[1].Value);
        foreach (Match m in Regex.Matches(code, @"\bvar\s+([A-Za-z_]\w*)\s*=\s*[^;]*?\b[Cc]onfig(?:\s*\(\s*\))?\s*;")) names.Add(m.Groups[1].Value);
        return names;
    }

    // ---------------------------------------------------------------- reading the files

    /// <summary><c>plugins/Provenance/src</c>: beside this test's own folder, wherever the tests were built.</summary>
    private static string SourceFolder([CallerFilePath] string thisFile = "")
    {
        var candidates = new List<string>();
        if (Path.GetDirectoryName(thisFile) is { Length: > 0 } tests) candidates.Add(Path.Combine(tests, "..", "Provenance", "src"));
        // A build that maps paths gives no usable file name: go up from the test assembly instead.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            candidates.Add(Path.Combine(dir.FullName, "Provenance", "src"));
            candidates.Add(Path.Combine(dir.FullName, "plugins", "Provenance", "src"));
        }
        var found = candidates.Select(Path.GetFullPath).FirstOrDefault(c => File.Exists(Path.Combine(c, "Plugin.cs")) && Directory.Exists(Path.Combine(c, "Modules")));
        Assert.True(found != null, "The plugin's source folder (plugins/Provenance/src) wasn't found from " + AppContext.BaseDirectory);
        return found!;
    }

    /// <summary>
    /// A C# file with its comments and the contents of its texts blanked out, the same length as before. What stands in
    /// the braces of an interpolated text is code and stays.
    /// </summary>
    private static string CodeOnly(string source) => new Stripper(source).Run();

    private sealed class Stripper
    {
        private readonly string s;
        private readonly char[] o;

        public Stripper(string source)
        {
            s = source;
            o = source.ToCharArray();
        }

        public string Run()
        {
            Code(0, false);
            return new string(o);
        }

        private void Blank(int from, int to)
        {
            for (var i = from; i < to && i < o.Length; i++)
                if (o[i] != '\n' && o[i] != '\r') o[i] = ' ';
        }

        private bool At(int i, string what) => string.CompareOrdinal(s, i, what, 0, what.Length) == 0;

        /// <summary>Where the quote of a text starting at <paramref name="i"/> is ($ and @ before it counted), or -1.</summary>
        private int Quote(int i, out int dollars, out bool verbatim)
        {
            dollars = 0;
            verbatim = false;
            var j = i;
            while (j < s.Length && (s[j] == '$' || s[j] == '@'))
            {
                if (s[j] == '$') dollars++;
                else verbatim = true;
                j++;
            }
            return j < s.Length && s[j] == '"' ? j : -1;
        }

        /// <summary>Goes over code from <paramref name="i"/>; inside an interpolation hole it returns at the brace that closes it.</summary>
        private int Code(int i, bool hole)
        {
            var depth = 0;
            while (i < s.Length)
            {
                var c = s[i];
                if (c == '/' && At(i, "//"))
                {
                    var end = s.IndexOf('\n', i);
                    if (end < 0) end = s.Length;
                    Blank(i, end);
                    i = end;
                    continue;
                }
                if (c == '/' && At(i, "/*"))
                {
                    var end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? s.Length : end + 2;
                    Blank(i, end);
                    i = end;
                    continue;
                }
                if (c == '\'')
                {
                    var end = i + 1;
                    while (end < s.Length && s[end] != '\'') end += s[end] == '\\' ? 2 : 1;
                    Blank(i, end + 1);
                    i = end + 1;
                    continue;
                }
                if (c == '"' || ((c == '$' || c == '@') && Quote(i, out _, out _) >= 0))
                {
                    i = Text(i);
                    continue;
                }
                if (hole)
                {
                    if (c is '{' or '(' or '[') depth++;
                    else if (c is ')' or ']') depth--;
                    else if (c == '}')
                    {
                        if (depth == 0) return i;
                        depth--;
                    }
                }
                i++;
            }
            return i;
        }

        /// <summary>Blanks the text literal starting at <paramref name="i"/> (leaving its holes) and returns where it ends.</summary>
        private int Text(int i)
        {
            var quote = Quote(i, out var dollars, out var verbatim);
            var quotes = 0;
            var j = quote;
            while (j < s.Length && s[j] == '"')
            {
                quotes++;
                j++;
            }
            if (quotes >= 3)
            {
                // A raw text: it ends at as many quotes as it began with; a hole opens with as many braces as there are $.
                var closing = new string('"', quotes);
                var from = i;
                var k = j;
                while (k < s.Length)
                {
                    if (At(k, closing))
                    {
                        var end = k;
                        while (end < s.Length && s[end] == '"') end++;
                        Blank(from, end);
                        return end;
                    }
                    if (dollars > 0 && At(k, new string('{', dollars)) && !At(k, new string('{', dollars + 1)))
                    {
                        Blank(from, k + dollars);
                        var close = Code(k + dollars, true);
                        from = close;
                        k = close + dollars;
                        continue;
                    }
                    k++;
                }
                Blank(from, s.Length);
                return s.Length;
            }
            Blank(i, quote + 1);
            var p = quote + 1;
            while (p < s.Length)
            {
                var c = s[p];
                if (c == '"')
                {
                    if (verbatim && p + 1 < s.Length && s[p + 1] == '"')
                    {
                        Blank(p, p + 2);
                        p += 2;
                        continue;
                    }
                    Blank(p, p + 1);
                    return p + 1;
                }
                if (c == '\\' && !verbatim)
                {
                    Blank(p, p + 2);
                    p += 2;
                    continue;
                }
                if (dollars > 0 && c == '{')
                {
                    if (p + 1 < s.Length && s[p + 1] == '{')
                    {
                        Blank(p, p + 2);
                        p += 2;
                        continue;
                    }
                    Blank(p, p + 1);
                    var close = Code(p + 1, true);
                    if (close < s.Length) Blank(close, close + 1);
                    p = close + 1;
                    continue;
                }
                Blank(p, p + 1);
                p++;
            }
            return s.Length;
        }
    }
}
