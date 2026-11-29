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
/// references a module, and the <c>Logic</c> folders stay free of Dalamud. Only <c>Plugin.cs</c>,
/// <c>Services.cs</c> and <c>Configuration.cs</c> in the root may know everything.
/// <para>
/// The check looks at namespaces (using lines and qualified names such as <c>Tribes.Run.X</c>) and at what is
/// reached through the plugin object, never at bare type names. What still breaks a rule today is listed in
/// <see cref="KnownExceptions"/>, one entry per file and thing referenced. The list can only shrink: a breach that
/// isn't listed fails the test, and so does a listed one that no longer occurs.
/// </para>
/// </summary>
public class ArchitectureTests
{
    /// <summary>A place where a rule is still broken: the file, what it references, the knot it belongs to and why it's there.</summary>
    private sealed record Known(string File, string What, string Knot, string Why);

    // The knots are the ones of the restructuring brief; stage 4 (connection points) empties this list.
    private const string Knot3 = "3: the game catalogue builds the modules' data itself";
    private const string Knot4 = "4: the Plan page draws the Deliveries, Tribes and Cosmic sections itself";
    private const string Knot5 = "5: the main window and the server bar know the order run and the loops";
    private const string Knot6 = "6: the bug report writes every module's section itself";
    private const string Knot13 = "13: PlanPage is one class across two modules (PlanPage.Cosmic.cs sits in Orders)";
    private const string KnotGo = "not in the brief: a module's page names another module's page to go to it";

    private static readonly Known[] KnownExceptions =
    {
        // Knot 3
        new("Core/Data/GameCatalog.cs", "Modules.Cosmic", Knot3, "builds and holds CosmicData"),
        new("Core/Data/GameCatalog.cs", "Modules.Deliveries", Knot3, "builds and holds DeliveryData"),
        new("Core/Data/GameCatalog.cs", "Modules.Tribes", Knot3, "builds and holds TribeData"),

        // Knot 4
        new("Modules/Orders/UI/PlanPage.cs", "Modules.Deliveries", Knot4, "DrawDeliveries: the week's plan, drawn by DeliveriesPage's own code"),
        new("Modules/Orders/UI/PlanPage.cs", "plugin.DeliveryLoop", Knot4, "DrawDeliveries shows while the delivery run is under way"),
        new("Modules/Orders/UI/PlanPage.cs", "plugin.DeliveryPlanning", Knot4, "DrawDeliveries shows when the week has a plan"),
        new("Modules/Orders/UI/PlanPage.cs", "Modules.Tribes", Knot4, "DrawTribes: the day's plan, drawn by TribesPage's own code"),
        new("Modules/Orders/UI/PlanPage.cs", "plugin.TribeLoop", Knot4, "DrawTribes shows while the society run is under way"),
        new("Modules/Orders/UI/PlanPage.cs", "plugin.TribePlanning", Knot4, "DrawTribes shows when the day has a plan"),

        // Knot 13
        new("Modules/Orders/UI/PlanPage.Cosmic.cs", "Modules.Cosmic", Knot13, "the Cosmic plan section: its data, logic, settings and page"),
        new("Modules/Orders/UI/PlanPage.Cosmic.cs", "plugin.CosmicLoop", Knot13, "the section follows the loop while it's under way"),
        new("Modules/Orders/UI/PlanPage.Cosmic.cs", "plugin.CosmicPlanner", Knot13, "the section draws the Cosmic plan"),

        // Knot 5
        new("Core/UI/MainWindow.cs", "Modules.Orders", Knot5, "the compact strip of the order run: its phase, its Run page's buttons"),
        new("Core/UI/MainWindow.cs", "plugin.Runs", Knot5, "the compact strip of the order run"),
        new("Core/UI/MainWindow.cs", "Modules.Cosmic", Knot5, "CosmicCompact: the Cosmic page's buttons, the goal from its settings"),
        new("Core/UI/MainWindow.cs", "plugin.CosmicLoop", Knot5, "CosmicCompact"),
        new("Core/UI/MainWindow.cs", "Modules.Deliveries", Knot5, "DeliveryCompact: the Deliveries page's buttons, what's left this week"),
        new("Core/UI/MainWindow.cs", "plugin.DeliveryLoop", Knot5, "DeliveryCompact"),
        new("Core/UI/MainWindow.cs", "Modules.Tribes", Knot5, "TribeCompact: the Tribes page's buttons, the allowances left"),
        new("Core/UI/MainWindow.cs", "plugin.TribeLoop", Knot5, "TribeCompact"),
        new("Core/Game/ServerBar.cs", "Modules.Orders", Knot5, "the tooltip says whether the order run is paused (RunPhase)"),
        new("Core/Game/ServerBar.cs", "plugin.Runs", Knot5, "the tooltip's line for the order run"),
        new("Core/Game/ServerBar.cs", "plugin.CosmicLoop", Knot5, "the tooltip's line for the Cosmic loop"),
        new("Core/Game/ServerBar.cs", "plugin.DeliveryLoop", Knot5, "the tooltip's line for the delivery run"),
        new("Core/Game/ServerBar.cs", "plugin.TribeLoop", Knot5, "the tooltip's line for the society run"),

        // Knot 6
        new("Core/Data/BugReport.cs", "plugin.Runs", Knot6, "the Run, Gatherer, Fisher and Run log sections"),
        new("Core/Data/BugReport.cs", "Modules.Deliveries", Knot6, "the Custom deliveries section reads the game's delivery state"),
        new("Core/Data/BugReport.cs", "plugin.DeliveryLoop", Knot6, "the Custom deliveries section: the run's state and log"),
        new("Core/Data/BugReport.cs", "Modules.Tribes", Knot6, "the Tribes sections read the game's society state and the quest watch"),
        new("Core/Data/BugReport.cs", "plugin.TribeLoop", Knot6, "the Tribes run section: its state and log"),
        new("Core/Data/BugReport.cs", "plugin.TribePlanning", Knot6, "the Tribes run section: the plan it would go by"),
        new("Core/Data/BugReport.cs", "Modules.Cosmic", Knot6, "the Cosmic Exploration section reads the mission state, the research and the goal"),
        new("Core/Data/BugReport.cs", "plugin.CosmicLoop", Knot6, "the Cosmic Exploration section: the loop's state and log"),

        // Found by this check
        new("Modules/Cosmic/UI/CosmicPage.cs", "Modules.Orders", KnotGo, "\"See the plan\" opens the Plan page (Go<PlanPage>)"),
    };

    /// <summary>What the plugin object holds for each module: reaching one of these from elsewhere reaches that module.</summary>
    private static readonly (string Member, string Module)[] PluginMembers =
    {
        ("Runs", "Orders"),
        ("CosmicLoop", "Cosmic"), ("CosmicPlanner", "Cosmic"),
        ("DeliveryLoop", "Deliveries"), ("DeliveryPlanning", "Deliveries"),
        ("TribeLoop", "Tribes"), ("TribePlanning", "Tribes"),
    };

    /// <summary>The folders a module may have, each a namespace of its own.</summary>
    private static readonly string[] ModuleFolders = { "Logic", "Data", "Game", "Run", "UI" };

    /// <summary>Libraries that need the game: nothing in a Logic folder may use them (the tests compile those folders alone).</summary>
    private static readonly string[] GameLibraries = { "Dalamud", "FFXIVClientStructs", "ECommons", "Lumina" };

    private sealed record Breach(string File, string What, int Line, string Text);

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
                         + "Logic folders use no game library):\n"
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
    [InlineData("Modules/Tribes/Run/A.cs", "class A { bool b = plugin.CosmicLoop.Active || Plugin.Runs.Active || plugin.TribeLoop.Active; }", "plugin.CosmicLoop|plugin.Runs")]
    [InlineData("Core/Workers/A.cs", "class A { bool b = this.plugin.TribeLoop.Active; object p = plugin.Plans; }", "plugin.TribeLoop")]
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
        var found = BreachesIn(file, source, modules, rootTypes).Select(b => b.What).Distinct().OrderBy(w => w, StringComparer.Ordinal);
        Assert.Equal(expected, string.Join("|", found));
    }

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
        var all = new List<Breach>();
        foreach (var path in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
            all.AddRange(BreachesIn(Path.GetRelativePath(src, path).Replace('\\', '/'), File.ReadAllText(path), modules, rootTypes));
        return all;
    }

    /// <summary>The rules one file breaks. <paramref name="file"/> is its path below <c>src</c>, with forward slashes.</summary>
    private static List<Breach> BreachesIn(string file, string source, IReadOnlyList<string> modules, IReadOnlyDictionary<string, IReadOnlyCollection<string>> rootTypes)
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
        // Logic folders: no game library, by using line or by full name.
        if (parts.Contains("Logic"))
            foreach (Match m in Regex.Matches(code, notInAName + "(" + string.Join("|", GameLibraries) + ")" + dot))
                Add(m.Groups[1].Value, m.Index);
        return found;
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
