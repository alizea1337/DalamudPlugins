using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Diagnostics;

/// <summary>What a fragile point is: how the plugin depends on the game there.</summary>
public enum CheckKind
{
    /// <summary>A byte pattern Provenance scans the game's code for itself.</summary>
    Signature,
    /// <summary>A hook on a game function.</summary>
    Hook,
    /// <summary>A game function (or static address) from FFXIVClientStructs that Provenance calls.</summary>
    Function,
    /// <summary>A game structure read from memory, checked for plausible values.</summary>
    Structure,
    /// <summary>A sheet of game data (or rows and texts in it).</summary>
    Data,
    /// <summary>A table shipped with the plugin, built by a tool from the game's files.</summary>
    Table,
    /// <summary>A game window clicked or read: only checked when it is open.</summary>
    Window,
}

public enum CheckState
{
    Ok,
    Broken,
    /// <summary>Can only be checked while the window is open: done as the windows come up.</summary>
    WhenSeen,
}

/// <summary>
/// One fragile point and how it stands: the feature it serves in plain words ("Own navigation"), what it is ("walking
/// input"), and when broken what is wrong, what that does to the feature, and for a table the command that rebuilds it.
/// </summary>
public sealed record CheckItem(string Feature, CheckKind Kind, string What, CheckState State, string Problem = "", string Effect = "", string Fix = "")
{
    public static CheckItem Ok(string feature, CheckKind kind, string what) => new(feature, kind, what, CheckState.Ok);

    public static CheckItem Broken(string feature, CheckKind kind, string what, string problem, string effect, string fix = "")
        => new(feature, kind, what, CheckState.Broken, problem, effect, fix);

    /// <summary>A window that is only checked while it is open.</summary>
    public static CheckItem WhenSeen(string feature, string window, string note = "")
        => new(feature, CheckKind.Window, window, CheckState.WhenSeen, note);

    /// <summary>"Own navigation: the walking hook wasn't found; own navigation is off until it's fixed."</summary>
    public string Sentence => State switch
    {
        CheckState.Broken => $"{Feature}: {Problem}; {Effect}." + (Fix.Length > 0 ? " Rebuild needed: " + Fix : ""),
        CheckState.WhenSeen => Problem.Length > 0 ? $"{Feature}: {Problem}" : $"{Feature}: checked when the window is open.",
        _ => $"{Feature}: ok.",
    };

    /// <summary><see cref="Sentence"/> in the language of the chat (the logs and the bug report keep English).</summary>
    public string ChatSentence => State switch
    {
        CheckState.Broken => Fix.Length > 0 ? L($"{Feature}: {Problem}; {Effect}. Rebuild needed: {Fix}") : L($"{Feature}: {Problem}; {Effect}."),
        CheckState.WhenSeen => Problem.Length > 0 ? $"{Feature}: {Problem}" : L($"{Feature}: checked when the window is open."),
        _ => L($"{Feature}: ok."),
    };
}

/// <summary>
/// A finished self-check: the counts for the chat, the broken points in plain sentences, and the full list for the
/// debug log and the bug report.
/// </summary>
public sealed class SelfCheckResult
{
    public SelfCheckResult(IEnumerable<CheckItem> items, TimeSpan took, DateTime? at = null)
    {
        Items = items.ToList();
        Took = took;
        At = at ?? DateTime.Now;
    }

    public IReadOnlyList<CheckItem> Items { get; }
    public TimeSpan Took { get; }
    public DateTime At { get; }

    public int Ok => Items.Count(i => i.State == CheckState.Ok);
    public int Broken => Items.Count(i => i.State == CheckState.Broken);
    public int WhenSeen => Items.Count(i => i.State == CheckState.WhenSeen);

    public string Summary => $"Self-check: {Ok} ok, {Broken} broken, {WhenSeen} to check when seen ({Took.TotalSeconds:0.0} s).";

    /// <summary><see cref="Summary"/> in the language of the chat.</summary>
    public string ChatSummary => L($"Self-check: {Ok} ok, {Broken} broken, {WhenSeen} to check when seen ({Took.TotalSeconds:0.0} s).");

    /// <summary>"signatures 6 of 7 ok, hooks 6 of 6 ok, …, windows 30 to check when seen", in the order of <see cref="CheckKind"/>.</summary>
    public string Kinds => string.Join(", ", Items.GroupBy(i => i.Kind).OrderBy(g => g.Key).Select(g =>
    {
        var name = KindName(g.Key) + "s";
        var seen = g.Count(i => i.State == CheckState.WhenSeen);
        var counted = g.Count(i => i.State != CheckState.WhenSeen);
        var ok = g.Count(i => i.State == CheckState.Ok);
        var parts = new List<string>();
        if (counted > 0) parts.Add($"{ok} of {counted} ok");
        if (seen > 0) parts.Add($"{seen} to check when seen");
        return $"{name} {string.Join(", ", parts)}";
    }));

    /// <summary>
    /// For the chat: the summary, then one line per feature and effect that is broken (several problems of one feature
    /// with the same effect in one line), at most <paramref name="most"/>, then where the rest are.
    /// </summary>
    public IReadOnlyList<string> ChatLines(int most = 8)
    {
        var lines = new List<string> { ChatSummary };
        var broken = Items.Where(i => i.State == CheckState.Broken)
            .GroupBy(i => (i.Feature, i.Effect, i.Fix))
            .Select(g =>
            {
                var problems = g.Select(i => i.Problem).Distinct().ToList();
                if (problems.Count == 1) return g.First().ChatSentence;
                return (g.First() with { Problem = L($"{problems.Count} problems ({problems[0]}, and {problems.Count - 1} more)") }).ChatSentence;
            })
            .ToList();
        if (broken.Count == 0)
        {
            lines.Add(L("Nothing broken. The full list is in the debug log."));
            return lines;
        }
        lines.AddRange(broken.Take(most));
        if (broken.Count > most) lines.Add(L($"… and {broken.Count - most} more; the full list is in the debug log (/prov bugreport has it too)."));
        return lines;
    }

    /// <summary>The full list, one line each: broken first, then those to check when seen, then the good ones, by feature.</summary>
    public IEnumerable<string> Lines()
        => Items.OrderBy(i => i.State switch { CheckState.Broken => 0, CheckState.WhenSeen => 1, _ => 2 })
            .ThenBy(i => i.Feature, StringComparer.Ordinal)
            .ThenBy(i => i.Kind)
            .ThenBy(i => i.What, StringComparer.Ordinal)
            .Select(Line);

    private static string Line(CheckItem i) => i.State switch
    {
        CheckState.Broken => $"[broken] {i.Feature} · {KindName(i.Kind)} · {i.What}: {i.Sentence}",
        CheckState.WhenSeen => $"[when seen] {i.Feature} · {KindName(i.Kind)} · {i.What}" + (i.Problem.Length > 0 ? ": " + i.Problem : ""),
        _ => $"[ok] {i.Feature} · {KindName(i.Kind)} · {i.What}",
    };

    /// <summary>The self-check's part of the bug report.</summary>
    public void Write(ReportWriter report)
    {
        report.Section($"Self-check ({At:yyyy-MM-dd HH:mm})");
        report.Line(Summary);
        report.Line(Kinds);
        foreach (var line in Lines().Where(l => !l.StartsWith("[ok]", StringComparison.Ordinal))) report.Line(line);
    }

    public static string KindName(CheckKind kind) => kind switch
    {
        CheckKind.Signature => "signature",
        CheckKind.Hook => "hook",
        CheckKind.Function => "game function",
        CheckKind.Structure => "game structure",
        CheckKind.Data => "game data",
        CheckKind.Table => "shipped table",
        _ => "window",
    };
}

/// <summary>Checks of a shipped table against the game's own data: ids it has that the game lost, rows the game has that it lacks.</summary>
public static class TableCheck
{
    /// <summary>Listed ids at most, before "…".</summary>
    private const int Listed = 5;

    /// <summary>Every id in the table is still in the game (<paramref name="exists"/>).</summary>
    /// <param name="noun">What the ids are, plural: "fishing spots".</param>
    public static CheckItem Ids(string feature, string table, string noun, IReadOnlyCollection<uint> ids, Func<uint, bool> exists, string effect, string fix)
    {
        var what = $"{table} ({ids.Count} {noun})";
        if (ids.Count == 0) return CheckItem.Broken(feature, CheckKind.Table, what, $"the table has no {noun} (missing or unreadable)", effect, fix);
        var missing = ids.Where(id => !exists(id)).OrderBy(id => id).ToList();
        return missing.Count == 0
            ? CheckItem.Ok(feature, CheckKind.Table, what)
            : CheckItem.Broken(feature, CheckKind.Table, what, $"{missing.Count} of {ids.Count} {noun} aren't in the game any more ({List(missing)})", effect, fix);
    }

    /// <summary>The table has every row the game has (<paramref name="game"/>): new content after a patch is missing otherwise.</summary>
    public static CheckItem Covers(string feature, string table, string noun, IReadOnlyCollection<uint> ids, IEnumerable<uint> game, string effect, string fix)
    {
        var what = $"{table} ({ids.Count} {noun})";
        var have = ids.ToHashSet();
        var lacking = game.Where(id => !have.Contains(id)).Distinct().OrderBy(id => id).ToList();
        return lacking.Count == 0
            ? CheckItem.Ok(feature, CheckKind.Table, what)
            : CheckItem.Broken(feature, CheckKind.Table, what, $"the table lacks {lacking.Count} of the game's {noun} ({List(lacking)})", effect, fix);
    }

    /// <summary>Each warp costs in the game what the table says; one the game no longer has (null) is for <see cref="Ids"/>.</summary>
    public static CheckItem Fares(string feature, string table, IReadOnlyCollection<(uint Warp, int Gil)> shipped, Func<uint, int?> game, string effect, string fix)
    {
        var what = $"{table} ({shipped.Count} fares)";
        var changed = shipped.OrderBy(s => s.Warp).Select(s => (s.Warp, s.Gil, Now: game(s.Warp) ?? s.Gil)).Where(s => s.Now != s.Gil).ToList();
        return changed.Count == 0
            ? CheckItem.Ok(feature, CheckKind.Table, what)
            : CheckItem.Broken(feature, CheckKind.Table, what, $"the game charges another fare for {changed.Count} of {shipped.Count} warps "
                + $"({string.Join("; ", changed.Take(Listed).Select(s => $"{s.Warp}: {s.Gil} gil, now {s.Now}"))}{(changed.Count > Listed ? "; …" : "")})", effect, fix);
    }

    private static string List(IReadOnlyList<uint> ids)
        => string.Join(", ", ids.Take(Listed)) + (ids.Count > Listed ? ", …" : "");
}

/// <summary>Which feature a piece of Provenance's code serves, in the words the window uses, from where the code lives.</summary>
public static class CodeFeatures
{
    /// <summary>Types in <c>Core/Workers</c> (and <c>Core/Game</c>) that are a feature of their own.</summary>
    private static readonly Dictionary<string, string> Types = new(StringComparer.Ordinal)
    {
        ["Crafter"] = "Crafting",
        ["CraftActions"] = "Crafting",
        ["Cordials"] = "Gathering",
        ["Shopper"] = "Vendors",
        ["RetainerRun"] = "Retainers",
        ["BookBuyer"] = "Master books",
        ["Appraiser"] = "Collectables for scrips",
        ["Hunter"] = "Monster drops",
        ["Guard"] = "Security checks",
        ["Homecoming"] = "Places",
        ["PlaceCapture"] = "Places",
        ["PlaceChooser"] = "Places",
        ["PlaceDoors"] = "Places",
        ["PlaceReach"] = "Places",
        ["PlaceTest"] = "Places",
        ["PlaceWatch"] = "Places",
        ["PlaceWords"] = "Places",
        ["Teleporter"] = "Travel",
        ["Travel"] = "Travel",
        ["Interact"] = "Travel",
        ["AchievementWatch"] = "Achievement lists",
    };

    /// <summary>Namespaces (from the most specific), each with its feature.</summary>
    private static readonly (string Prefix, string Feature)[] Spaces =
    {
        ("Provenance.Core.Game.Nav", "Own navigation"),
        ("Provenance.Core.Logic.Nav", "Own navigation"),
        ("Provenance.Core.Game.Fishing", "Fishing"),
        ("Provenance.Core.Workers.Fishing", "Fishing"),
        ("Provenance.Core.Logic.Fishing", "Fishing"),
        ("Provenance.Core.Workers.Gathering", "Gathering"),
        ("Provenance.Core.Logic.Gathering", "Gathering"),
        ("Provenance.Core.Workers.Combat", "Monster drops"),
        ("Provenance.Core.Logic.Crafting", "Crafting"),
        ("Provenance.Core.Data", "Plan and recipes"),
        ("Provenance.Core.Logic.Planning", "Plan and recipes"),
        ("Provenance.Core.UI", "Window"),
        ("Provenance.Modules.Cosmic", "Cosmic Exploration"),
        ("Provenance.Modules.Tribes", "Allied societies"),
        ("Provenance.Modules.Deliveries", "Custom deliveries"),
        ("Provenance.Modules.Orders", "Order run"),
    };

    /// <param name="ns">The type's namespace.</param>
    /// <param name="type">The type's name; a nested or compiler-made type ("Crafter+&lt;&gt;c") counts as its outer type.</param>
    public static string Of(string? ns, string type)
    {
        var outer = type.Split('+', '`')[0];
        foreach (var (prefix, feature) in Spaces)
            if (ns != null && (ns == prefix || ns.StartsWith(prefix + ".", StringComparison.Ordinal))) return feature;
        if (ns is "Provenance.Core.Workers" or "Provenance.Core.Game" && Types.TryGetValue(outer, out var named)) return named;
        return ns != null && ns.StartsWith("Provenance.Core", StringComparison.Ordinal) ? "Provenance's core" : "Provenance";
    }
}
