using System;
using System.Collections.Generic;
using System.Linq;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

/// <param name="Choice">The mission to take, or null when the board has nothing worth taking.</param>
/// <param name="Selected">The choice is a ticked mission (else it's the best other one, taken meanwhile).</param>
/// <param name="BelowGold">Ticked missions on the board that don't reach gold with this gear, each with why.</param>
public sealed record SelectionPick(MissionChoice? Choice, bool Selected, IReadOnlyList<SkippedMission> BelowGold);

/// <param name="Eat">Gold needs the player's food and medicine: they're eaten for this mission.</param>
public sealed record TickedJudgement(Judgement Judgement, bool Eat);

/// <summary>
/// How far a mission has got, in its own terms: gold for most missions, both mastery score targets for a Tool Mastery
/// mission. <see cref="DoneInFull"/> is what the "Selected missions" goal aims at.
/// </summary>
public enum MissionStanding
{
    NotDone,
    Done,
    DoneInFull,
}

/// <summary>
/// The "Selected missions" goal's ticks, kept in the settings. Only the player's changes are stored, so every mission not
/// yet done in full counts as ticked without being listed, and one done in full drops out by itself: <see cref="Unticked"/>
/// holds missions short of it the player left out, <see cref="Ticked"/> missions already done in full ticked to do again.
/// "Done in full" is gold, or for a Tool Mastery mission both of its score targets (<see cref="StandingOf"/>).
/// </summary>
public sealed class MissionSelection
{
    /// <summary>Missions not yet done in full the player unticked.</summary>
    public HashSet<uint> Unticked { get; set; } = new();

    /// <summary>Missions already done in full the player ticked again; doing it in full again unticks them.</summary>
    public HashSet<uint> Ticked { get; set; } = new();

    /// <param name="golded">The mission is done in full (the game has it down as gold; Tool Mastery: <see cref="StandingOf"/>).</param>
    public bool IsSelected(uint mission, bool golded) => golded ? Ticked.Contains(mission) : !Unticked.Contains(mission);

    public CosmicMasteryHistory MasteryHistory { get; set; } = new();

    public bool MasteryImported { get; set; }

    /// <summary>Claim shared Master scores and choices once. Normal mission choices and reward estimates stay shared.</summary>
    public bool ImportMastery(ulong owner, IReadOnlyCollection<CosmicMission> missions, IReadOnlyDictionary<uint, MissionRecord> records)
    {
        if (MasteryImported || owner == 0 || !missions.Any(m => m.Mastery)) return false;
        foreach (var m in missions.Where(m => m.Mastery))
        {
            var record = records.GetValueOrDefault(m.Id);
            bool? tick = Ticked.Remove(m.Id) ? true : null;
            if (Unticked.Remove(m.Id)) tick = false;
            TickedBeforeKnown.Remove(m.Id);
            if (record != null || tick != null)
                MasteryHistory.Import(owner, m.Id, record?.BestMasteryStage ?? 0, record?.MasteryScoreUnread ?? false, tick);
        }
        MasteryImported = true;
        return true;
    }

    public bool IsSelected(ulong owner, CosmicMission mission, bool full)
    {
        if (mission.Mastery)
        {
            var progress = MasteryHistory.For(owner, mission.Id);
            if (progress.Ticked is { } ticked) return ticked;
            // Reporting in full clears this character's explicit tick, including one inherited from the old settings.
            if (progress.CompletedHere) return !full;
        }
        return IsSelected(mission.Id, full);
    }

    public void Set(ulong owner, CosmicMission mission, bool? full, bool on)
    {
        if (mission.Mastery) MasteryHistory.SetTick(owner, mission.Id, on);
        else Set(mission.Id, full, on);
    }

    /// <summary>The unlocked Master missions the class plan can rank and must reconsider when its ticks change.</summary>
    public IEnumerable<uint> AvailableMasters(IEnumerable<CosmicMission> missions, int? toolStage, Func<CosmicMission, bool> doneInFull, ulong owner = 0)
        => toolStage == CosmicTools.FinalStage
            ? missions.Where(m => m.Mastery && Listable(m) && IsSelected(owner, m, doneInFull(m))).Select(m => m.Id)
            : Enumerable.Empty<uint>();

    /// <summary>
    /// Missions ticked while it wasn't known whether they were done in full (off the planet), until <see cref="Settle"/>
    /// learns it: already done in full then, the tick means "do it again"; not yet, it's a normal tick.
    /// </summary>
    public HashSet<uint> TickedBeforeKnown { get; set; } = new();

    /// <summary>
    /// Settles the ticks set before it was known whether their missions were done in full, as soon as the game says: one
    /// already done in full keeps its tick as a redo (the next gold clears it); one that isn't becomes a normal tick, so a
    /// later gold unticks it as the page promises.
    /// </summary>
    /// <param name="golded">Whether a mission is done in full, null while still unknown.</param>
    public void Settle(Func<uint, bool?> golded)
    {
        foreach (var mission in TickedBeforeKnown.ToList())
        {
            if (golded(mission) is not { } known) continue;
            TickedBeforeKnown.Remove(mission);
            if (!known) Ticked.Remove(mission);
        }
    }

    /// <param name="golded">
    /// Whether it's done in full; null while that isn't known (the game hasn't said yet): the tick then holds either way
    /// until <see cref="Settle"/> learns which it was.
    /// </param>
    public void Set(uint mission, bool? golded, bool on)
    {
        if (golded == null && on) TickedBeforeKnown.Add(mission);
        else TickedBeforeKnown.Remove(mission);
        if (golded != false)
        {
            if (on) Ticked.Add(mission);
            else Ticked.Remove(mission);
        }
        if (golded != true)
        {
            if (on) Unticked.Remove(mission);
            else Unticked.Add(mission);
        }
    }

    /// <summary>A run reported the mission done in full: it's unticked from now on.</summary>
    public void GoldReached(uint mission)
    {
        Ticked.Remove(mission);
        Unticked.Remove(mission);
        TickedBeforeKnown.Remove(mission);
    }

    /// <summary>
    /// A mission the selector lists: one the loop can do with something to reach, a gold or (Tool Mastery) both score
    /// targets; no red alert missions, which the alert takes.
    /// </summary>
    public static bool Listable(CosmicMission m)
        => !m.Is(MissionKind.Critical) && CosmicBoard.WorkProblem(m) == null
           && (m.Mastery ? m.MasteryStagesKnown : !m.Is(MissionKind.Master) && m.Gold > 0);

    /// <summary>How far a mission has got.</summary>
    /// <param name="completed">The game has it down as done.</param>
    /// <param name="golded">The game has it down as done on gold (for Tool Mastery only "done": it has no gold).</param>
    /// <param name="bestMasteryStage">Tool Mastery: the highest stage this character reported (<see cref="MasteryProgress.BestStage"/>).</param>
    /// <param name="stageUnread">A mastery report had no readable score. Gatherers keep their existing completion rule. Crafters still need a recorded second target.</param>
    public static MissionStanding StandingOf(CosmicMission m, bool completed, bool golded, int bestMasteryStage, bool stageUnread = false)
        => m.Mastery
            ? bestMasteryStage >= CosmicMission.TopMasteryStage || stageUnread && !m.IsCraft ? MissionStanding.DoneInFull
                : bestMasteryStage > 0 || completed || golded || stageUnread ? MissionStanding.Done : MissionStanding.NotDone
            : golded ? MissionStanding.DoneInFull : completed ? MissionStanding.Done : MissionStanding.NotDone;

    /// <summary>
    /// A reported run did the mission in full: gold, or both mastery score targets. A mastery score of 0 wasn't read (a
    /// mission can't be reported below the first target). A crafter needs a recorded second target, while an unread
    /// gathering report keeps its existing completion rule.
    /// </summary>
    public static bool ReachedInFull(CosmicMission m, Tier tier, int missionScore)
        => m.Mastery ? missionScore <= 0 && !m.IsCraft || m.MasteryStage((uint)Math.Max(0, missionScore)) >= CosmicMission.TopMasteryStage : tier == Tier.Gold;

    /// <summary>The selector's badge for how far the mission has got, or null when it hasn't been done.</summary>
    public static string? Badge(CosmicMission m, MissionStanding standing, int bestMasteryStage, bool stageUnread = false) => standing switch
    {
        MissionStanding.DoneInFull => !m.Mastery ? L("Gold")
            : bestMasteryStage < CosmicMission.TopMasteryStage && stageUnread ? L("Done, score not read") : L("Both targets reached"),
        MissionStanding.Done => !m.Mastery ? L("Done, not on gold")
            : bestMasteryStage > 0 ? L("First target reached") : L("Done, score not noted"),
        _ => null,
    };

    /// <summary>
    /// The kinds a board reading looks for: the run's extras, and under "Selected missions" every kind a tick can let in
    /// (chained, weather, time, and Tool Mastery while a ticked master mission is still to do).
    /// </summary>
    public static MissionKind BoardKinds(MissionKind enabled, bool selectedGoal, bool tickedMasteryLeft)
        => !selectedGoal ? enabled
            : enabled | MissionKind.Chained | MissionKind.Weather | MissionKind.Time | (tickedMasteryLeft ? MissionKind.Master : MissionKind.None);

    /// <summary>Ticked missions first, in their order, then the rest: their rotations are asked for (and worked out) first.</summary>
    public static List<CosmicMission> TickedFirst(IEnumerable<CosmicMission> missions, Func<CosmicMission, bool> selected)
    {
        var all = missions.ToList();
        return all.Where(selected).Concat(all.Where(m => !selected(m))).ToList();
    }

    /// <summary>How long a board waits for the rotations of ticked missions before taking another one meanwhile.</summary>
    public static readonly TimeSpan TickedSolveLimit = TimeSpan.FromMinutes(3);

    /// <summary>Ticked missions on the board whose rotation is still being worked out.</summary>
    public static List<CosmicMission> StillWorkingOn(MissionRanking ranking, Func<CosmicMission, bool> selected)
        => ranking.Skipped.Where(s => s.Reason == CosmicPicker.StillWorking && selected(s.Mission)).Select(s => s.Mission).ToList();

    /// <summary>The board waits: a ticked mission's rotation is still being worked out, and not yet for <see cref="TickedSolveLimit"/>.</summary>
    public static bool WaitsFor(MissionRanking ranking, Func<CosmicMission, bool> selected, TimeSpan waited)
        => waited < TickedSolveLimit && StillWorkingOn(ranking, selected).Count > 0;

    /// <summary>
    /// A ticked crafting mission judged for gold: the player asked for gold, so when it falls short without food and
    /// medicine, it's judged again with the ones picked on the Character page that are in the bags, and eaten for that
    /// mission when they get it there. Still short, the reason says what they reach (or that they would help). Null while
    /// a rotation is still being worked out.
    /// </summary>
    /// <param name="withFood">The judgement with the player's food and medicine; null when none are in the bags (or they're eaten anyway).</param>
    public static TickedJudgement? JudgeTicked(Judgement? plain, Func<Judgement?>? withFood)
    {
        if (plain == null) return null;
        if (plain.Tier == Tier.Gold || plain.TargetsMastery) return new TickedJudgement(plain, false);
        if (withFood == null)
            return new TickedJudgement(plain with { Reason = L($"{plain.Reason}; food and medicine (Character page) or better gear would raise it") }, false);
        if (withFood() is not { } fed) return null;
        if (fed.Tier == Tier.Gold || fed.TargetsMastery) return new TickedJudgement(fed with { Reason = L($"{fed.Reason}, with your food and medicine") }, true);
        return new TickedJudgement(plain with { Reason = L($"{plain.Reason}; with your food and medicine: {fed.Reason}") }, false);
    }

    /// <summary>
    /// The pick from a ranked board: the best ticked mission that reaches gold (a Tool Mastery mission has no gold: being on
    /// the board is enough), else the best mission of all, taken meanwhile so the board changes. Ticked missions short of
    /// gold come back with their reason.
    /// </summary>
    /// <param name="isMastery">With "Master missions" ticked: which missions are Tool Mastery, preferred for the meanwhile pick.</param>
    public static SelectionPick Pick(MissionRanking ranking, Func<CosmicMission, bool> selected, Func<CosmicMission, bool>? isMastery = null)
    {
        var below = new List<SkippedMission>();
        MissionChoice? best = null;
        foreach (var c in ranking.Choices.Where(c => selected(c.Mission)))
        {
            if (c.Judgement.Tier == Tier.Gold || c.Mission.Mastery) { best ??= c; continue; }
            below.Add(new SkippedMission(c.Mission, ShortOfGold(c.Judgement.Reason)));
        }
        foreach (var s in ranking.Skipped.Where(s => selected(s.Mission) && s.Reason != CosmicPicker.StillWorking))
            below.Add(new SkippedMission(s.Mission, s.Mission.Mastery ? CannotDo(s.Reason) : ShortOfGold(s.Reason)));
        if (best != null) return new SelectionPick(best, true, below);
        // Meanwhile: never one just left out short of gold.
        var others = ranking.Choices.Where(c => !below.Any(b => b.Mission.Id == c.Mission.Id)).ToList();
        var meanwhile = (isMastery != null ? others.FirstOrDefault(c => isMastery(c.Mission) && c.Value > 0) : null) ?? others.FirstOrDefault();
        return new SelectionPick(meanwhile, false, below);
    }

    /// <summary>
    /// The ticked missions still to do in full among a class's missions: listable, ticked, not given up on this run
    /// (<paramref name="shortOfGold"/>), let in by the run's settings and in a rank the class has open.
    /// </summary>
    /// <param name="golded">Whether a mission is done in full.</param>
    public static List<CosmicMission> Remaining(IEnumerable<CosmicMission> missions, MissionSelection selection, Func<uint, bool> golded,
        IReadOnlySet<uint> shortOfGold, Func<CosmicMission, string?> kindProblem, Func<MissionRank, bool> rankOpen, ulong owner = 0)
        => missions.Where(m => Listable(m) && selection.IsSelected(owner, m, golded(m.Id)) && !shortOfGold.Contains(m.Id)
            && kindProblem(m) == null && rankOpen(m.Rank)).ToList();

    /// <summary>
    /// Ticked missions not yet done in full that the run still won't take, a tick or not (<paramref name="kindProblem"/>
    /// with the extras overridden: red alerts, "Leave out EX and EX+ missions", a two-class mission's second class not
    /// chosen, a Tool Mastery mission whose tool isn't at its final stage).
    /// </summary>
    public static List<CosmicMission> TickedButBlocked(IEnumerable<CosmicMission> missions, MissionSelection selection, Func<uint, bool> golded,
        Func<CosmicMission, string?> kindProblem, ulong owner = 0)
        => missions.Where(m => Listable(m) && selection.IsSelected(owner, m, golded(m.Id)) && kindProblem(m) != null).ToList();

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

    private static string CannotDo(string reason) => L($"Ticked, but the loop can't do it: {reason}");
}
