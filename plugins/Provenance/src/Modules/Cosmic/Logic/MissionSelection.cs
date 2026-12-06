using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

/// <param name="Choice">The mission to take, or null when the board has nothing worth taking.</param>
/// <param name="Selected">The choice is a ticked mission (else it's the best other one, taken meanwhile).</param>
/// <param name="BelowGold">Ticked missions on the board that don't reach gold with this gear, each with why.</param>
public sealed record SelectionPick(MissionChoice? Choice, bool Selected, IReadOnlyList<SkippedMission> BelowGold);

/// <summary>
/// The "Selected missions" goal's ticks, kept in the settings. Only the player's changes are stored, so every mission not
/// yet done on gold counts as ticked without being listed, and one done on gold drops out by itself: <see cref="Unticked"/>
/// holds missions short of gold the player left out, <see cref="Ticked"/> missions already on gold ticked to do again.
/// </summary>
public sealed class MissionSelection
{
    /// <summary>Missions not yet on gold the player unticked.</summary>
    public HashSet<uint> Unticked { get; set; } = new();

    /// <summary>Missions already on gold the player ticked again; a new gold unticks them.</summary>
    public HashSet<uint> Ticked { get; set; } = new();

    /// <param name="golded">The game has the mission down as done on gold.</param>
    public bool IsSelected(uint mission, bool golded) => golded ? Ticked.Contains(mission) : !Unticked.Contains(mission);

    public void Set(uint mission, bool golded, bool on)
    {
        if (golded)
        {
            if (on) Ticked.Add(mission);
            else Ticked.Remove(mission);
        }
        else if (on) Unticked.Remove(mission);
        else Unticked.Add(mission);
    }

    /// <summary>A run reported the mission on gold: it's unticked from now on (the game counts it as golded).</summary>
    public void GoldReached(uint mission)
    {
        Ticked.Remove(mission);
        Unticked.Remove(mission);
    }

    /// <summary>
    /// A mission the selector lists: one with a gold to reach that the loop can do (no red alert missions, which the alert
    /// takes, and no Tool Mastery, which has a score instead of a gold).
    /// </summary>
    public static bool Listable(CosmicMission m)
        => !m.Is(MissionKind.Critical) && !m.Is(MissionKind.Master) && m.Gold > 0 && CosmicBoard.WorkProblem(m) == null;

    /// <summary>
    /// The pick from a ranked board: the best ticked mission that reaches gold, else the best mission of all, taken
    /// meanwhile so the board changes. Ticked missions short of gold come back with their reason.
    /// </summary>
    /// <param name="isMastery">With "Master missions" ticked: which missions are Tool Mastery, preferred for the meanwhile pick.</param>
    public static SelectionPick Pick(MissionRanking ranking, Func<CosmicMission, bool> selected, Func<CosmicMission, bool>? isMastery = null)
    {
        var below = new List<SkippedMission>();
        MissionChoice? best = null;
        foreach (var c in ranking.Choices.Where(c => selected(c.Mission)))
        {
            if (c.Judgement.Tier == Tier.Gold) { best ??= c; continue; }
            below.Add(new SkippedMission(c.Mission, ShortOfGold(c.Judgement.Reason)));
        }
        foreach (var s in ranking.Skipped.Where(s => selected(s.Mission) && s.Reason != CosmicPicker.StillWorking))
            below.Add(new SkippedMission(s.Mission, ShortOfGold(s.Reason)));
        if (best != null) return new SelectionPick(best, true, below);
        // Meanwhile: never one just left out short of gold.
        var others = ranking.Choices.Where(c => !below.Any(b => b.Mission.Id == c.Mission.Id)).ToList();
        var meanwhile = (isMastery != null ? others.FirstOrDefault(c => isMastery(c.Mission) && c.Value > 0) : null) ?? others.FirstOrDefault();
        return new SelectionPick(meanwhile, false, below);
    }

    /// <summary>
    /// The ticked missions still to do on gold among a class's missions: listable, ticked, not given up on this run
    /// (<paramref name="shortOfGold"/>), let in by the run's settings and in a rank the class has open.
    /// </summary>
    public static List<CosmicMission> Remaining(IEnumerable<CosmicMission> missions, MissionSelection selection, Func<uint, bool> golded,
        IReadOnlySet<uint> shortOfGold, Func<CosmicMission, string?> kindProblem, Func<MissionRank, bool> rankOpen)
        => missions.Where(m => Listable(m) && selection.IsSelected(m.Id, golded(m.Id)) && !shortOfGold.Contains(m.Id)
            && kindProblem(m) == null && rankOpen(m.Rank)).ToList();

    /// <summary>
    /// Ticked missions not yet on gold that the run still won't take, a tick or not (<paramref name="kindProblem"/> with the
    /// extras overridden: red alerts, "Leave out EX and EX+ missions", a two-class mission's second class not chosen).
    /// </summary>
    public static List<CosmicMission> TickedButBlocked(IEnumerable<CosmicMission> missions, MissionSelection selection, Func<uint, bool> golded,
        Func<CosmicMission, string?> kindProblem)
        => missions.Where(m => Listable(m) && !golded(m.Id) && selection.IsSelected(m.Id, false) && kindProblem(m) != null).ToList();

    /// <summary>
    /// The classes to work, in turn: only those with ticked missions left; a class whose last boards had none of them
    /// goes behind the others (<paramref name="misses"/>), then the one with the most left first.
    /// </summary>
    public static List<uint> OrderClasses(IEnumerable<uint> classes, Func<uint, int> remaining, Func<uint, int> misses)
        => classes.Select((c, i) => (Class: c, Index: i, Left: remaining(c))).Where(x => x.Left > 0)
            .OrderBy(x => misses(x.Class)).ThenByDescending(x => x.Left).ThenBy(x => x.Index).Select(x => x.Class).ToList();

    /// <summary>Boards in a row, over all classes, without a ticked mission on them before the run stops and says what's left.</summary>
    public const int BoardsBeforeGivingUp = 12;

    public static bool GivesUp(int boardsWithoutTicked) => boardsWithoutTicked >= BoardsBeforeGivingUp;

    /// <summary>"A: Mission 1, A: Mission 2 and 3 more": up to five names.</summary>
    public static string Names(IEnumerable<CosmicMission> missions)
    {
        var all = missions.ToList();
        var named = string.Join(", ", all.Take(5).Select(m => m.Label));
        return all.Count > 5 ? L($"{named} and {all.Count - 5} more") : named;
    }

    private static string ShortOfGold(string reason) => L($"Ticked, but it doesn't reach gold with this gear: {reason}");
}
