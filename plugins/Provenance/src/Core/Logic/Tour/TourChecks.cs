using System.Collections.Generic;
using System.Globalization;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Logic.Tour;

/// <summary>Whether a plugin Provenance needs is there.</summary>
public enum PluginPresence { NotInstalled, Disabled, Loaded }

/// <summary>What the tour looks at for one player, read live by the window: plugins, character, places, food, safety.</summary>
public readonly record struct SetupFacts
{
    public PluginPresence Vnav { get; init; }
    public OtherPluginState Others { get; init; }
    /// <summary>The Security page's "Pause YesAlready and TextAdvance while a run is going".</summary>
    public bool PauseOthers { get; init; }
    public bool CharacterChecked { get; init; }
    public int CraftersWithGearset { get; init; }
    public int GatherersWithGearset { get; init; }
    /// <summary>The combat job's name; null while none is picked.</summary>
    public string? CombatJob { get; init; }
    /// <summary>Places ticked "Craft here".</summary>
    public int CraftPlaces { get; init; }
    /// <summary>"Craft where it's safe" was kept on purpose in the tour.</summary>
    public bool KeptSafeCrafting { get; init; }
    public bool CraftFood { get; init; }
    public bool GatherFood { get; init; }
    /// <summary>How many of the four tripwire stops are on (moved, game master, player appears, hidden player).</summary>
    public int StopsOn { get; init; }
    public int MaxRunMinutes { get; init; }
    public int MaxGil { get; init; }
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
        if (f.Vnav != PluginPresence.Loaded) list.Add("the vnavmesh plugin");
        if (NotPaused(f) is { } who) list.Add("pausing " + who);
        if (!f.CharacterChecked) list.Add("a character check");
        else if (Gearsetless(f) is { } jobs) list.Add("gearsets for your " + jobs);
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
            PluginPresence.NotInstalled => new SummaryLine("Plugins", "vnavmesh isn't installed, so a run can't move", SummaryTone.Missing),
            PluginPresence.Disabled => new SummaryLine("Plugins", "vnavmesh is installed but disabled", SummaryTone.Missing),
            _ when notPaused != null => new SummaryLine("Plugins", $"vnavmesh is ready, but {notPaused} {(notPaused.Contains(" and ") ? "aren't" : "isn't")} paused", SummaryTone.Missing),
            _ => new SummaryLine("Plugins", "vnavmesh is ready", SummaryTone.Set),
        });

        if (!f.CharacterChecked) lines.Add(new SummaryLine("Character", "Not checked yet", SummaryTone.Missing));
        else if (Gearsetless(f) is { } jobs) lines.Add(new SummaryLine("Character", "No gearset for your " + jobs, SummaryTone.Missing));
        else lines.Add(new SummaryLine("Character",
            $"{Count(f.CraftersWithGearset, "crafter")} and {Count(f.GatherersWithGearset, "gatherer")} with a gearset", SummaryTone.Set));

        lines.Add(f.CombatJob is { } job
            ? new SummaryLine("Combat job", job, SummaryTone.Set)
            : new SummaryLine("Combat job", "None yet: monster drops and battle dailies wait for one", SummaryTone.Missing));

        lines.Add(f.CraftPlaces switch
        {
            1 => new SummaryLine("Crafting", "At your crafting place", SummaryTone.Set),
            > 1 => new SummaryLine("Crafting", $"At the nearest of {f.CraftPlaces} places", SummaryTone.Set),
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

        var parts = new List<string> { f.StopsOn == 0 ? "no stops on" : f.StopsOn == 1 ? "1 stop on" : $"{f.StopsOn} stops on" };
        if (f.MaxRunMinutes <= 0 && f.MaxGil <= 0) parts.Add("no time or gil limit");
        else
        {
            parts.Add(f.MaxRunMinutes <= 0 ? "no time limit"
                : f.MaxRunMinutes % 60 == 0 ? $"a {f.MaxRunMinutes / 60}-hour limit" : $"a {f.MaxRunMinutes}-minute limit");
            parts.Add(f.MaxGil <= 0 ? "no gil limit" : $"at most {f.MaxGil.ToString("N0", CultureInfo.InvariantCulture)} gil");
        }
        lines.Add(new SummaryLine("Safety", string.Join(", ", parts), f.StopsOn > 0 ? SummaryTone.Set : SummaryTone.Optional));
        return lines;
    }

    /// <summary>The plugin step: vnavmesh, then the three that get in a run's way, each with a line whether loaded or not.</summary>
    public static IReadOnlyList<PluginLine> PluginLines(SetupFacts f)
    {
        var o = f.Others;
        var pause = f.PauseOthers;
        return new[]
        {
            f.Vnav switch
            {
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
                                    + "A run needs it until Provenance has its own way of getting around.";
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

    /// <summary>"crafters", "gatherers" or both, when none of them has a gearset; else null.</summary>
    private static string? Gearsetless(SetupFacts f)
    {
        var crafters = f.CraftersWithGearset == 0;
        var gatherers = f.GatherersWithGearset == 0;
        return crafters && gatherers ? "crafters and gatherers" : crafters ? "crafters" : gatherers ? "gatherers" : null;
    }

    private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
}
