using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>
/// The mission board's tabs, numbered as the window counts them. The fourth button (node 20 in WKSMission.uld, next to
/// the basic, provisional and critical ones) is Auxesia's Tool Mastery tab: master missions are listed only there.
/// </summary>
public enum BoardTab : uint
{
    Basic = 0,
    Provisional = 1,
    Critical = 2,
    Mastery = 3,
}

/// <param name="Candidates">The class's own missions of kinds the run does and takes, for the picker to judge.</param>
/// <param name="Skipped">Every other offered mission, with why it was left out.</param>
/// <param name="Unknown">Offered rows the catalog doesn't have.</param>
public sealed record BoardSort(IReadOnlyList<CosmicMission> Candidates, IReadOnlyList<SkippedMission> Skipped, IReadOnlyList<uint> Unknown);

/// <summary>Reading the mission board: which tabs a run opens, and which offered missions it judges. Pure, so it's tested.</summary>
public static class CosmicBoard
{
    /// <summary>
    /// The tabs a run reads: the basic one always, the provisional one for chained, weather and time missions, and on
    /// Auxesia the Tool Mastery one for master missions (the critical tab belongs to the red alert).
    /// </summary>
    /// <param name="masteryTabWorks">False once clicking the Tool Mastery tab closed the board or showed something else this run.</param>
    public static IReadOnlyList<BoardTab> TabsToRead(MissionKind enabled, Planet? planet, bool masteryTabWorks = true)
    {
        var tabs = new List<BoardTab> { BoardTab.Basic };
        if ((enabled & (MissionKind.Chained | MissionKind.Weather | MissionKind.Time)) != 0) tabs.Add(BoardTab.Provisional);
        if ((enabled & MissionKind.Master) != 0 && planet == Planet.Auxesia && masteryTabWorks) tabs.Add(BoardTab.Mastery);
        return tabs;
    }

    /// <summary>
    /// Splits what the board offers into the missions to judge and the ones left out, each with its reason (the
    /// provisional tab lists every class's missions, so most of what it shows belongs to another class).
    /// </summary>
    /// <param name="kindProblem">Why the run's settings leave a mission's kind out, or null (<see cref="KindProblem"/>).</param>
    public static BoardSort Sort(IEnumerable<uint> offered, Func<uint, CosmicMission?> mission, uint classJob, Func<CosmicMission, string?> kindProblem)
    {
        var candidates = new List<CosmicMission>();
        var skipped = new List<SkippedMission>();
        var unknown = new List<uint>();
        foreach (var id in offered.Distinct())
        {
            if (mission(id) is not { } m) { unknown.Add(id); continue; }
            var why = m.ClassJob != classJob ? AnotherClass : WorkProblem(m) ?? kindProblem(m);
            if (why != null) skipped.Add(new SkippedMission(m, why));
            else candidates.Add(m);
        }
        return new BoardSort(candidates, skipped, unknown);
    }

    /// <summary>Why the loop can't do a mission at all, or null: it does crafting missions and the gatherers' and fishers' own kinds.</summary>
    public static string? WorkProblem(CosmicMission m)
    {
        if (m.IsCraft) return m.WorkProblem;
        if (m.IsOwnMission) return null;
        return m.WorkProblem ?? m.Goal.SkipReason() ?? L("Not a kind of mission the run does");
    }

    /// <summary>
    /// Why the run's settings leave a mission out, or null when they let it in: red alert missions never (the alert
    /// takes those), EX and up when they're switched off, and special kinds only with their extra (a two-class mission
    /// also needs its second class among the run's classes).
    /// </summary>
    /// <param name="enabled">The kinds the ticked extras allow (two-class included when its extra is on).</param>
    /// <param name="extrasOverridden">A mission ticked under "Selected missions": taken whatever the extras say.</param>
    public static string? KindProblem(CosmicMission m, MissionKind enabled, bool noEx, IReadOnlyCollection<uint> classes, bool extrasOverridden = false)
    {
        if (m.Is(MissionKind.Critical)) return GatherGoal.Critical.SkipReason();
        if (noEx && m.Rank > MissionRank.A) return ExLeftOut;
        var off = extrasOverridden ? MissionKind.None : m.Kinds & ~enabled;
        if (off != MissionKind.None) return L($"Its kind is switched off for this run: {KindNames(off)} (extras on the Cosmic Exploration page)");
        if (m.Is(MissionKind.TwoClass) && !classes.Contains(m.SecondClassJob)) return L("Its second class isn't among the classes chosen for this run");
        return null;
    }

    /// <summary>Why a Tool Mastery mission can't be taken yet, or null: it opens once the class's cosmic tool is at its final stage.</summary>
    /// <param name="toolStage">The class's tool stage, or null when it isn't known.</param>
    public static string? MasteryProblem(CosmicMission m, int? toolStage)
        => !m.Is(MissionKind.Master) || toolStage == CosmicTools.FinalStage ? null
            : toolStage == null ? L("The class's cosmic tool stage isn't known yet, and Tool Mastery needs the final one")
            : L("Tool Mastery opens once the class's cosmic tool is at its final stage");

    /// <summary>The same tool and settings checks apply to taking a board mission and carrying on with it.</summary>
    public static string? RunProblem(CosmicMission m, int? toolStage, MissionKind enabled, bool noEx, IReadOnlyCollection<uint> classes, bool ticked)
        => MasteryProblem(m, toolStage) ?? KindProblem(m, enabled, noEx, classes, ticked);

    /// <summary>
    /// The choice from a ranked board (best first): with "Master missions" ticked, an available Tool Mastery mission goes
    /// before the rest (the player's deliberate choice, whatever it pays), as long as it brings something the goal
    /// values; otherwise the best one.
    /// </summary>
    public static MissionChoice? Preferred(IReadOnlyList<MissionChoice> choices, bool preferMastery)
        => (preferMastery ? choices.FirstOrDefault(c => c.Mission.Mastery && c.Value > 0) : null) ?? choices.FirstOrDefault();

    /// <summary>A mission the game wouldn't start when the run tried (not from the basic tab): left out for the rest of the run.</summary>
    public static string Refused => L("The game wouldn't start it when the run tried; left out for the rest of this run");

    /// <summary>
    /// What a run's debug line says about the missions left out: every one, grouped by reason ("1559,1587 Another class's
    /// mission; 9999 not in the game data read").
    /// </summary>
    public static string Describe(IEnumerable<SkippedMission> skipped, IEnumerable<uint> unknown)
    {
        var parts = skipped.GroupBy(s => s.Reason).Select(g => $"{string.Join(",", g.Select(s => s.Mission.Id))} {g.Key}").ToList();
        var missing = unknown.ToList();
        if (missing.Count > 0) parts.Add($"{string.Join(",", missing)} not in the game data read");
        return string.Join("; ", parts);
    }

    public static string AnotherClass => L("Another class's mission");
    public static string ExLeftOut => L("EX and EX+ missions are left out (Cosmic Exploration page)");

    private static string KindNames(MissionKind kinds)
    {
        var names = new List<string>();
        if ((kinds & MissionKind.Chained) != 0) names.Add(L("chained"));
        if ((kinds & MissionKind.Weather) != 0) names.Add(L("weather"));
        if ((kinds & MissionKind.Time) != 0) names.Add(L("time of day"));
        if ((kinds & MissionKind.Master) != 0) names.Add(L("Tool Mastery"));
        if ((kinds & MissionKind.TwoClass) != 0) names.Add(L("two-class"));
        return string.Join(", ", names);
    }
}
