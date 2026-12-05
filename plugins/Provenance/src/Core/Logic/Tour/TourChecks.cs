using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Text;

namespace Provenance.Core.Logic.Tour;

/// <summary>Whether a plugin Provenance needs is there.</summary>
public enum PluginPresence { NotInstalled, Disabled, Loaded }

/// <summary>What the tour looks at for one player, read live by the window: plugins, character, places, food, safety.</summary>
public readonly record struct SetupFacts
{
    public PluginPresence Vnav { get; init; }
    /// <summary>"Use Provenance's own navigation" is on (Settings › Navigation): then a run doesn't need vnavmesh.</summary>
    public bool OwnNavigation { get; init; }
    public OtherPluginState Others { get; init; }
    /// <summary>The Security page's "Pause YesAlready and TextAdvance while a run is going".</summary>
    public bool PauseOthers { get; init; }
    public bool CharacterChecked { get; init; }
    public int CraftersWithGearset { get; init; }
    public int GatherersWithGearset { get; init; }
    /// <summary>Unlocked crafters and gatherers with no gearset saved, by abbreviation ("CUL"), in the game's order.</summary>
    public IReadOnlyList<string>? JobsWithoutGearset { get; init; }
    /// <summary>The combat job's name; null while none is picked.</summary>
    public string? CombatJob { get; init; }
    /// <summary>Places ticked "Craft here".</summary>
    public int CraftPlaces { get; init; }
    public bool RandomOrderCraftingPlace { get; init; }
    /// <summary>"Craft where it's safe" was kept on purpose in the tour.</summary>
    public bool KeptSafeCrafting { get; init; }
    public bool CraftFood { get; init; }
    public bool GatherFood { get; init; }
    public SafetySnapshot Safety { get; init; }
}

/// <summary>The Security page's stops, trades and limits as the tour talks about them.</summary>
public readonly record struct SafetySnapshot
{
    public bool StopWhenMoved { get; init; }
    public bool StopForGameMaster { get; init; }
    public bool StopWhenPlayerAppears { get; init; }
    public bool StopForHiddenPlayer { get; init; }
    public int NearbyYalms { get; init; }
    public bool DeclineTrades { get; init; }
    public bool TradesOnlyDuringRuns { get; init; }
    public int MaxRunMinutes { get; init; }
    public int MaxGil { get; init; }

    /// <summary>How many of the four tripwire stops are on (moved, game master, player appears, hidden player).</summary>
    public int StopsOn => (StopWhenMoved ? 1 : 0) + (StopForGameMaster ? 1 : 0) + (StopWhenPlayerAppears ? 1 : 0) + (StopForHiddenPlayer ? 1 : 0);
}

/// <summary>How a line of the tour's summary reads: set, an important gap (amber), or only a suggestion.</summary>
public enum SummaryTone { Set, Missing, Optional }

/// <summary>One line of the summary at the end of the tour: the part, and what it comes to.</summary>
public sealed record SummaryLine(string Part, string Text, SummaryTone Tone);

/// <summary>One plugin's line on the tour's plugin step: a tick (fine) or a cross (in the way, or missing).</summary>
public sealed record PluginLine(string Plugin, bool Ok, string State, string Note);

/// <summary>
/// What the tour says about a player's setup: what's important and still missing (the skip warning, the plan page's
/// note), the summary at the end, and the plugin step's lines. Food is only ever a suggestion.
/// </summary>
public static class TourChecks
{
    public const string Vnavmesh = "vnavmesh";

    /// <summary>Where the tour can be taken again, the same wherever it's said.</summary>
    public const string Later = "You can take the tour later under Settings › General.";

    /// <summary>The important things still missing, as short phrases ("a combat job"), in the tour's order.</summary>
    public static IReadOnlyList<string> Missing(SetupFacts f)
    {
        var list = new List<string>();
        if (!f.OwnNavigation && f.Vnav != PluginPresence.Loaded) list.Add("the vnavmesh plugin");
        if (NotPaused(f) is { } who) list.Add("pausing " + who);
        if (!f.CharacterChecked) list.Add("a character check");
        else if (f.JobsWithoutGearset is { Count: > 0 } jobs)
            list.Add(jobs.Count == 1 ? "a gearset for " + jobs[0] : "gearsets for " + Join(jobs));
        if (f.CombatJob == null) list.Add("a combat job");
        if (f.CraftPlaces == 0 && !f.KeptSafeCrafting) list.Add("a crafting place");
        return list;
    }

    /// <summary>The warning behind "Skip tour".</summary>
    public static string SkipWarning(SetupFacts f)
    {
        var missing = Missing(f);
        return missing.Count == 0
            ? "Everything important is set. " + Later
            : $"You haven't set: {string.Join(", ", missing)}. Runs may stop early or not do what you expect. " + Later;
    }

    /// <summary>The summary at the end of the tour, one line per part.</summary>
    public static IReadOnlyList<SummaryLine> Summary(SetupFacts f)
    {
        var lines = new List<SummaryLine>(6);

        var notPaused = NotPaused(f);
        lines.Add(f.Vnav switch
        {
            _ when f.OwnNavigation && notPaused != null => new SummaryLine("Plugins", $"{notPaused} {(notPaused.Contains(" and ") ? "aren't" : "isn't")} paused", SummaryTone.Missing),
            _ when f.OwnNavigation => new SummaryLine("Plugins", "Provenance's own navigation moves a run", SummaryTone.Set),
            PluginPresence.NotInstalled => new SummaryLine("Plugins", "vnavmesh isn't installed, so a run can't move", SummaryTone.Missing),
            PluginPresence.Disabled => new SummaryLine("Plugins", "vnavmesh is installed but disabled", SummaryTone.Missing),
            _ when notPaused != null => new SummaryLine("Plugins", $"vnavmesh is ready, but {notPaused} {(notPaused.Contains(" and ") ? "aren't" : "isn't")} paused", SummaryTone.Missing),
            _ => new SummaryLine("Plugins", "vnavmesh is ready", SummaryTone.Set),
        });

        if (!f.CharacterChecked) lines.Add(new SummaryLine("Character", "Not checked yet", SummaryTone.Missing));
        else if (f.JobsWithoutGearset is { Count: > 0 } jobs)
            lines.Add(new SummaryLine("Character", "No gearset for " + string.Join(", ", jobs), SummaryTone.Missing));
        else lines.Add(new SummaryLine("Character",
            $"{Words.Count(f.CraftersWithGearset, "crafter")} and {Words.Count(f.GatherersWithGearset, "gatherer")} with a gearset", SummaryTone.Set));

        lines.Add(f.CombatJob is { } job
            ? new SummaryLine("Combat job", job, SummaryTone.Set)
            : new SummaryLine("Combat job", "None yet: monster drops and battle dailies wait for one", SummaryTone.Missing));

        lines.Add(f.CraftPlaces switch
        {
            1 => new SummaryLine("Crafting", "At your crafting place when reachable under your travel rule", SummaryTone.Set),
            > 1 => new SummaryLine("Crafting", f.RandomOrderCraftingPlace
                ? $"Random choice from {f.CraftPlaces} places when reachable"
                : $"Nearest of {f.CraftPlaces} places when reachable", SummaryTone.Set),
            _ when f.KeptSafeCrafting => new SummaryLine("Crafting", "Where it's safe", SummaryTone.Set),
            _ => new SummaryLine("Crafting", "No crafting place picked", SummaryTone.Missing),
        });

        lines.Add((f.CraftFood, f.GatherFood) switch
        {
            (true, true) => new SummaryLine("Food", "Picked for crafters and gatherers", SummaryTone.Set),
            (true, false) => new SummaryLine("Food", "Picked for crafters only", SummaryTone.Optional),
            (false, true) => new SummaryLine("Food", "Picked for gatherers only", SummaryTone.Optional),
            _ => new SummaryLine("Food", "None picked", SummaryTone.Optional),
        });

        var safety = f.Safety;
        var parts = new List<string> { safety.StopsOn == 0 ? "no stops on" : Words.Count(safety.StopsOn, "stop") + " on" };
        if (safety.MaxRunMinutes <= 0 && safety.MaxGil <= 0) parts.Add("no time or gil limit");
        else
        {
            parts.Add(TimeLimit(safety.MaxRunMinutes));
            parts.Add(safety.MaxGil <= 0 ? "no gil limit" : $"at most {Gil(safety.MaxGil)} gil");
        }
        lines.Add(new SummaryLine("Safety", string.Join(", ", parts), safety.StopsOn > 0 ? SummaryTone.Set : SummaryTone.Optional));
        return lines;
    }

    /// <summary>The safety settings that are on, in plain words ("refuse trade requests during runs").</summary>
    public static IReadOnlyList<string> SafetyWords(SafetySnapshot s)
    {
        var stops = new List<string>();
        if (s.StopWhenMoved) stops.Add("the character is moved");
        if (s.StopForGameMaster) stops.Add("a game master is around");
        if (s.StopWhenPlayerAppears) stops.Add("a player appears close by");
        if (s.StopForHiddenPlayer) stops.Add("a hidden player is close by");
        var on = new List<string>();
        if (stops.Count > 0)
            on.Add("stop when " + Join(stops, " or ") + (s.StopWhenPlayerAppears || s.StopForHiddenPlayer ? $" (within {s.NearbyYalms} yalms)" : ""));
        if (s.DeclineTrades) on.Add(s.TradesOnlyDuringRuns ? "refuse trade requests during runs" : "refuse trade requests");
        if (s.MaxRunMinutes > 0) on.Add(TimeLimit(s.MaxRunMinutes));
        if (s.MaxGil > 0) on.Add($"a {Gil(s.MaxGil)} gil limit");
        return on;
    }

    /// <summary>"a 4-hour time limit", "a 90-minute time limit", "no time limit".</summary>
    public static string TimeLimit(int minutes)
        => minutes <= 0 ? "no time limit" : minutes % 60 == 0 ? $"a {minutes / 60}-hour time limit" : $"a {minutes}-minute time limit";

    private static string Gil(int gil) => gil.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>"a, b and c" (or "a, b or c").</summary>
    public static string Join(IReadOnlyList<string> parts, string last = " and ")
        => parts.Count <= 1 ? string.Join("", parts) : string.Join(", ", parts.Take(parts.Count - 1)) + last + parts[^1];

    /// <summary>The plugin step: vnavmesh, then the three that get in a run's way, each with a line whether loaded or not.</summary>
    public static IReadOnlyList<PluginLine> PluginLines(SetupFacts f)
    {
        var o = f.Others;
        var pause = f.PauseOthers;
        return new[]
        {
            f.Vnav switch
            {
                _ when f.OwnNavigation => new PluginLine(Vnavmesh, true, "not needed", VnavNotNeeded),
                PluginPresence.Loaded => new PluginLine(Vnavmesh, true, "installed and enabled", VnavRole),
                PluginPresence.Disabled => new PluginLine(Vnavmesh, false, "installed but disabled", VnavRole),
                _ => new PluginLine(Vnavmesh, false, "not installed", VnavRole),
            },
            !o.YesAlready ? new PluginLine(PluginConflicts.YesAlready, true, "not loaded", YesAlreadyRole)
                : pause ? new PluginLine(PluginConflicts.YesAlready, true, "paused while a run is going", YesAlreadyRole)
                : new PluginLine(PluginConflicts.YesAlready, false, "not paused", YesAlreadyRole),
            !o.TextAdvance ? new PluginLine(PluginConflicts.TextAdvance, true, "not loaded", TextAdvanceRole)
                : pause ? new PluginLine(PluginConflicts.TextAdvance, true, "paused while a run is going", TextAdvanceRole)
                : o.TextAdvanceActs ? new PluginLine(PluginConflicts.TextAdvance, false, "not paused", TextAdvanceRole)
                : new PluginLine(PluginConflicts.TextAdvance, true, "switched off", TextAdvanceRole),
            !o.Questionable ? new PluginLine(PluginConflicts.Questionable, true, "not loaded", QuestionableRole)
                : o.QuestionableRunning switch
                {
                    true => new PluginLine(PluginConflicts.Questionable, false, "running now", "A run won't start until it's stopped."),
                    false => new PluginLine(PluginConflicts.Questionable, true, "not running", QuestionableRole),
                    null => new PluginLine(PluginConflicts.Questionable, true, "not answering",
                        "Provenance can't tell whether it's running, so stop it yourself before a run."),
                },
        };
    }

    private const string VnavRole = "Walks and flies to vendors, summoning bells, nodes, fishing spots and monsters. "
                                    + "A run needs it while Provenance's own navigation is switched off.";
    private const string VnavNotNeeded = "Provenance's own navigation moves a run. vnavmesh is only needed if you switch it off under Settings › Navigation.";
    private const string YesAlreadyRole = "Answers the game's windows by itself. Paused, it stands aside while a run works.";
    private const string TextAdvanceRole = "Clicks through dialogue by itself. Paused, it stands aside while a run works.";
    private const string QuestionableRole = "Can't be paused from outside: a run won't start while it runs its quests.";

    /// <summary>"YesAlready", "TextAdvance" or both, when loaded (TextAdvance switched on) and pausing them is off; else null.</summary>
    private static string? NotPaused(SetupFacts f)
    {
        if (f.PauseOthers) return null;
        var yes = f.Others.YesAlready;
        var text = f.Others.TextAdvanceActs;
        return yes && text ? "YesAlready and TextAdvance" : yes ? "YesAlready" : text ? "TextAdvance" : null;
    }

}
