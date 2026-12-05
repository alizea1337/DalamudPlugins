using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Text;
using static Provenance.Core.Logic.Text.Loc;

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
    public static string Later => L("You can take the tour later under Settings › General.");

    /// <summary>The important things still missing, as short phrases ("a combat job"), in the tour's order.</summary>
    public static IReadOnlyList<string> Missing(SetupFacts f)
    {
        var list = new List<string>();
        if (!f.OwnNavigation && f.Vnav != PluginPresence.Loaded) list.Add(L("the vnavmesh plugin"));
        if (NotPaused(f) is { } who) list.Add(L($"pausing {who}"));
        if (!f.CharacterChecked) list.Add(L("a character check"));
        else if (f.JobsWithoutGearset is { Count: > 0 } jobs)
            list.Add(jobs.Count == 1 ? L($"a gearset for {jobs[0]}") : L($"gearsets for {Join(jobs)}"));
        if (f.CombatJob == null) list.Add(L("a combat job"));
        if (f.CraftPlaces == 0 && !f.KeptSafeCrafting) list.Add(L("a crafting place"));
        return list;
    }

    /// <summary>The warning behind "Skip tour".</summary>
    public static string SkipWarning(SetupFacts f)
    {
        var missing = Missing(f);
        var list = string.Join(", ", missing);
        return missing.Count == 0
            ? L($"Everything important is set. {Later}")
            : L($"You haven't set: {list}. Runs may stop early or not do what you expect. {Later}");
    }

    /// <summary>The summary at the end of the tour, one line per part.</summary>
    public static IReadOnlyList<SummaryLine> Summary(SetupFacts f)
    {
        var lines = new List<SummaryLine>(6);

        var notPaused = NotPaused(f);
        var both = f.Others.YesAlready && f.Others.TextAdvanceActs;
        lines.Add(f.Vnav switch
        {
            _ when f.OwnNavigation && notPaused != null => new SummaryLine(L("Plugins"), (both ? L($"{notPaused} aren't paused") : L($"{notPaused} isn't paused")), SummaryTone.Missing),
            _ when f.OwnNavigation => new SummaryLine(L("Plugins"), L("Provenance's own navigation moves a run"), SummaryTone.Set),
            PluginPresence.NotInstalled => new SummaryLine(L("Plugins"), L("vnavmesh isn't installed, so a run can't move"), SummaryTone.Missing),
            PluginPresence.Disabled => new SummaryLine(L("Plugins"), L("vnavmesh is installed but disabled"), SummaryTone.Missing),
            _ when notPaused != null => new SummaryLine(L("Plugins"), (both ? L($"vnavmesh is ready, but {notPaused} aren't paused") : L($"vnavmesh is ready, but {notPaused} isn't paused")), SummaryTone.Missing),
            _ => new SummaryLine(L("Plugins"), L("vnavmesh is ready"), SummaryTone.Set),
        });

        if (!f.CharacterChecked) lines.Add(new SummaryLine(L("Character"), L("Not checked yet"), SummaryTone.Missing));
        else if (f.JobsWithoutGearset is { Count: > 0 } jobs)
        {
            var jobList = string.Join(", ", jobs);
            lines.Add(new SummaryLine(L("Character"), L($"No gearset for {jobList}"), SummaryTone.Missing));
        }
        else
        {
            var crafters = f.CraftersWithGearset == 1 ? L("1 crafter") : L($"{f.CraftersWithGearset} crafters");
            var gatherers = f.GatherersWithGearset == 1 ? L("1 gatherer") : L($"{f.GatherersWithGearset} gatherers");
            lines.Add(new SummaryLine(L("Character"), L($"{crafters} and {gatherers} with a gearset"), SummaryTone.Set));
        }

        lines.Add(f.CombatJob is { } job
            ? new SummaryLine(L("Combat job"), job, SummaryTone.Set)
            : new SummaryLine(L("Combat job"), L("None yet: monster drops and battle dailies wait for one"), SummaryTone.Missing));

        lines.Add(f.CraftPlaces switch
        {
            1 => new SummaryLine(L("Crafting"), L("At your crafting place when reachable under your travel rule"), SummaryTone.Set),
            > 1 => new SummaryLine(L("Crafting"), f.RandomOrderCraftingPlace
                ? L($"Random choice from {f.CraftPlaces} places when reachable")
                : L($"Nearest of {f.CraftPlaces} places when reachable"), SummaryTone.Set),
            _ when f.KeptSafeCrafting => new SummaryLine(L("Crafting"), L("Where it's safe"), SummaryTone.Set),
            _ => new SummaryLine(L("Crafting"), L("No crafting place picked"), SummaryTone.Missing),
        });

        lines.Add((f.CraftFood, f.GatherFood) switch
        {
            (true, true) => new SummaryLine(L("Food"), L("Picked for crafters and gatherers"), SummaryTone.Set),
            (true, false) => new SummaryLine(L("Food"), L("Picked for crafters only"), SummaryTone.Optional),
            (false, true) => new SummaryLine(L("Food"), L("Picked for gatherers only"), SummaryTone.Optional),
            _ => new SummaryLine(L("Food"), L("None picked"), SummaryTone.Optional),
        });

        var safety = f.Safety;
        var parts = new List<string> { safety.StopsOn == 0 ? L("no stops on") : safety.StopsOn == 1 ? L("1 stop on") : L($"{safety.StopsOn} stops on") };
        if (safety.MaxRunMinutes <= 0 && safety.MaxGil <= 0) parts.Add(L("no time or gil limit"));
        else
        {
            parts.Add(TimeLimit(safety.MaxRunMinutes));
            parts.Add(safety.MaxGil <= 0 ? L("no gil limit") : L($"at most {Gil(safety.MaxGil)} gil"));
        }
        lines.Add(new SummaryLine(L("Safety"), string.Join(", ", parts), safety.StopsOn > 0 ? SummaryTone.Set : SummaryTone.Optional));
        return lines;
    }

    /// <summary>The safety settings that are on, in plain words ("refuse trade requests during runs").</summary>
    public static IReadOnlyList<string> SafetyWords(SafetySnapshot s)
    {
        var stops = new List<string>();
        if (s.StopWhenMoved) stops.Add(L("the character is moved"));
        if (s.StopForGameMaster) stops.Add(L("a game master is around"));
        if (s.StopWhenPlayerAppears) stops.Add(L("a player appears close by"));
        if (s.StopForHiddenPlayer) stops.Add(L("a hidden player is close by"));
        var on = new List<string>();
        if (stops.Count > 0)
        {
            var stopList = Join(stops, L(" or "));
            var within = s.StopWhenPlayerAppears || s.StopForHiddenPlayer ? L($" (within {s.NearbyYalms} yalms)") : "";
            on.Add(L($"stop when {stopList}{within}"));
        }
        if (s.DeclineTrades) on.Add(s.TradesOnlyDuringRuns ? L("refuse trade requests during runs") : L("refuse trade requests"));
        if (s.MaxRunMinutes > 0) on.Add(TimeLimit(s.MaxRunMinutes));
        if (s.MaxGil > 0) on.Add(L($"a {Gil(s.MaxGil)} gil limit"));
        return on;
    }

    /// <summary>"a 4-hour time limit", "a 90-minute time limit", "no time limit".</summary>
    public static string TimeLimit(int minutes)
        => minutes <= 0 ? L("no time limit") : minutes % 60 == 0 ? L($"a {minutes / 60}-hour time limit") : L($"a {minutes}-minute time limit");

    private static string Gil(int gil) => gil.ToString("N0", Culture);

    /// <summary>"a, b and c" (or "a, b or c").</summary>
    public static string Join(IReadOnlyList<string> parts, string? last = null)
        => parts.Count <= 1 ? string.Join("", parts) : string.Join(", ", parts.Take(parts.Count - 1)) + (last ?? L(" and ")) + parts[^1];

    /// <summary>The plugin step: vnavmesh, then the three that get in a run's way, each with a line whether loaded or not.</summary>
    public static IReadOnlyList<PluginLine> PluginLines(SetupFacts f)
    {
        var o = f.Others;
        var pause = f.PauseOthers;
        return new[]
        {
            f.Vnav switch
            {
                _ when f.OwnNavigation => new PluginLine(Vnavmesh, true, L("not needed"), VnavNotNeeded),
                PluginPresence.Loaded => new PluginLine(Vnavmesh, true, L("installed and enabled"), VnavRole),
                PluginPresence.Disabled => new PluginLine(Vnavmesh, false, L("installed but disabled"), VnavRole),
                _ => new PluginLine(Vnavmesh, false, L("not installed"), VnavRole),
            },
            !o.YesAlready ? new PluginLine(PluginConflicts.YesAlready, true, L("not loaded"), YesAlreadyRole)
                : pause ? new PluginLine(PluginConflicts.YesAlready, true, L("paused while a run is going"), YesAlreadyRole)
                : new PluginLine(PluginConflicts.YesAlready, false, L("not paused"), YesAlreadyRole),
            !o.TextAdvance ? new PluginLine(PluginConflicts.TextAdvance, true, L("not loaded"), TextAdvanceRole)
                : pause ? new PluginLine(PluginConflicts.TextAdvance, true, L("paused while a run is going"), TextAdvanceRole)
                : o.TextAdvanceActs ? new PluginLine(PluginConflicts.TextAdvance, false, L("not paused"), TextAdvanceRole)
                : new PluginLine(PluginConflicts.TextAdvance, true, L("switched off"), TextAdvanceRole),
            !o.Questionable ? new PluginLine(PluginConflicts.Questionable, true, L("not loaded"), QuestionableRole)
                : o.QuestionableRunning switch
                {
                    true => new PluginLine(PluginConflicts.Questionable, false, L("running now"), L("A run won't start until it's stopped.")),
                    false => new PluginLine(PluginConflicts.Questionable, true, L("not running"), QuestionableRole),
                    null => new PluginLine(PluginConflicts.Questionable, true, L("not answering"),
                        L("Provenance can't tell whether it's running, so stop it yourself before a run.")),
                },
        };
    }

    private static string VnavRole => L("Walks and flies to vendors, summoning bells, nodes, fishing spots and monsters. A run needs it while Provenance's own navigation is switched off.");
    private static string VnavNotNeeded => L("Provenance's own navigation moves a run. vnavmesh is only needed if you switch it off under Settings › Navigation.");
    private static string YesAlreadyRole => L("Answers the game's windows by itself. Paused, it stands aside while a run works.");
    private static string TextAdvanceRole => L("Clicks through dialogue by itself. Paused, it stands aside while a run works.");
    private static string QuestionableRole => L("Can't be paused from outside: a run won't start while it runs its quests.");

    /// <summary>"YesAlready", "TextAdvance" or both, when loaded (TextAdvance switched on) and pausing them is off; else null.</summary>
    private static string? NotPaused(SetupFacts f)
    {
        if (f.PauseOthers) return null;
        var yes = f.Others.YesAlready;
        var text = f.Others.TextAdvanceActs;
        return yes && text ? L("YesAlready and TextAdvance") : yes ? "YesAlready" : text ? "TextAdvance" : null;
    }

}
