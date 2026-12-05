using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Gathering;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>What a miner's or botanist's own mission does next.</summary>
public enum StellarVerdict : byte
{
    KeepGathering,
    Report,
    Abandon,
}

/// <summary>A gatherer's or fisher's own mission as the stop rules see it, live from the game.</summary>
public sealed record StellarState
{
    public GatherGoal Goal { get; init; }
    public int MasteryStage { get; init; }
    public bool TimedReduction { get; init; }
    /// <summary>The tier the mission has reached so far (the game's own).</summary>
    public Tier Rank { get; init; }
    /// <summary>Seconds the mission still has; null when that isn't known (no time limit read).</summary>
    public double? SecondsLeft { get; init; }
    /// <summary>Gathering points opened so far, and how many the mission allows (0: no limit).</summary>
    public int Visits { get; init; }
    public int MaxVisits { get; init; }
    /// <summary>No gathering point is left to open (the route went round without one opening).</summary>
    public bool NoPointsLeft { get; init; }
    /// <summary>A fisher's mission: every fish it asks for is caught (by the run's own tally).</summary>
    public bool FishIn { get; init; }
    /// <summary>A fisher's mission: the bait it hands out ran out.</summary>
    public bool BaitOut { get; init; }
    /// <summary>A fisher's mission: no fish at the hole counts for it any more, yet it wants more.</summary>
    public bool NothingLeft { get; init; }
    /// <summary>
    /// A fisher's mission: its fish have been in by the tally long enough for the game's medal to show (the medal comes a
    /// moment after the catch).
    /// </summary>
    public bool MedalWaitOver { get; init; }
}

/// <summary>One slot of the gathering window, as the slot choice sees it.</summary>
public readonly record struct MissionSlot(int Index, uint ItemId, int BoonChance, bool Collectable);

/// <summary>
/// The rules of a miner's or botanist's own stellar mission (pure): when to stop and report or give it up, which slot
/// to gather for the kind of mission, when Collector's Stellar Standard is worth a charge, and what has to be clear
/// before a mission can be reported or abandoned.
/// </summary>
public static class StellarGathering
{
    /// <summary>Gathering stops with this much of the mission's time left, so the report still goes in.</summary>
    public const double ReportMarginSeconds = 15;

    /// <summary>Gathering points a limited-points mission allows (ICE's measurement; the game doesn't say).</summary>
    public const int LimitedPointsVisits = 8;

    /// <summary>The visits a mission allows: limited points <see cref="LimitedPointsVisits"/>, every other kind no limit (0).</summary>
    public static int MaxVisits(GatherGoal goal) => goal == GatherGoal.LimitedPoints ? LimitedPointsVisits : 0;

    /// <summary>
    /// A fisher stops with this much of the mission's time left: a fish on the line is landed and the rod stowed before
    /// the report can go in.
    /// </summary>
    public const double FisherReportMarginSeconds = 30;

    /// <summary>The time a mission of this kind stops with, so the report still goes in.</summary>
    public static double ReportMargin(GatherGoal goal) => goal.IsFishing() ? FisherReportMarginSeconds : ReportMarginSeconds;

    /// <summary>
    /// The stop rules agreed for gatherers' and fishers' own missions: report as soon as it's gold; a time attack (a
    /// gatherer's or a fisher's) the moment the game shows a medal, which it does once the items or fish are in; with the
    /// time nearly up, the gathering points spent, the mission's bait gone, nothing at the hole counting any more, or every
    /// fish a non-time kind asks for caught (once the game shows a medal for it, or after the wait for one), report
    /// whatever it reached, or abandon it below bronze. Otherwise keep going. The run's tally of a time attack's fish only
    /// serves to notice a miscount (every fish in by the tally, still no medal).
    /// </summary>
    public static (StellarVerdict Verdict, string Reason) Decide(StellarState s)
    {
        var mastery = s.Goal is GatherGoal.ToolMastery or GatherGoal.FishToolMastery;
        if (!mastery && s.Rank == Tier.Gold) return (StellarVerdict.Report, L("gold reached"));
        if (s.TimedReduction && s.Rank >= Tier.Bronze) return (StellarVerdict.Report, L("the reduced items are in"));
        var fishing = s.Goal.IsFishing();
        if (s.Goal.ScoresTime() && s.Rank >= Tier.Bronze) return (StellarVerdict.Report, fishing ? L("the fish are in") : L("the items are in"));
        string? end = null;
        if (s.SecondsLeft is { } left && left <= ReportMargin(s.Goal)) end = L($"only {Math.Max(0, left):0} seconds left");
        else if (s.MaxVisits > 0 && s.Visits >= s.MaxVisits) end = L($"all {s.MaxVisits} gathering points used");
        else if (s.NoPointsLeft) end = L("no gathering point is left to open");
        else if (fishing && s.BaitOut) end = L("the mission's bait ran out");
        else if (fishing && s.NothingLeft) end = L("no fish left at the hole counts for it");
        else if (fishing && s.FishIn && !s.Goal.ScoresTime() && (s.Rank >= Tier.Bronze || s.MedalWaitOver)) end = L("every fish it asks for is caught");
        if (end == null) return (StellarVerdict.KeepGathering, "");
        if (mastery) return s.MasteryStage > 0 ? (StellarVerdict.Report, L($"{end}, reporting the mastery score"))
            : (StellarVerdict.Abandon, L($"{end}, the first mastery target was not reached"));
        return s.Rank >= Tier.Bronze
            ? (StellarVerdict.Report, L($"{end}, reporting {s.Rank.Word()}"))
            : (StellarVerdict.Abandon, L($"{end}, below bronze"));
    }

    /// <summary>
    /// The items worth gathering, best first: those the objective still needs (most missing first), then, except for a
    /// time attack (only the items count there), every other item it scores or names.
    /// </summary>
    /// <param name="have">How many of an item are at hand (bags and Cosmopouch).</param>
    public static List<uint> Wanted(CosmicMission mission, Func<uint, int> have)
    {
        var list = new List<uint>();
        var targets = mission.Objective?.Targets ?? mission.Targets;
        foreach (var t in targets.Where(t => have(t.ItemId) < t.Count).OrderByDescending(t => t.Count - have(t.ItemId)))
            if (!list.Contains(t.ItemId)) list.Add(t.ItemId);
        if (mission.Goal == GatherGoal.TimeAttack) return list;
        foreach (var id in mission.ScoredItems.Concat(targets.Select(t => t.ItemId)))
            if (!list.Contains(id)) list.Add(id);
        return list;
    }

    /// <summary>
    /// The slot to gather for the mission's kind, or -1 to leave the point: collectables take the collectable slot of a
    /// wanted item; item counts and time attack the wanted items in order; chains any item (wanted ones first); boons the
    /// slot with the best boon chance. With nothing named (<paramref name="wanted"/> empty) any plain slot does, except
    /// for a time attack, whose items are all in by then.
    /// </summary>
    public static int PickSlot(GatherGoal goal, IReadOnlyList<MissionSlot> slots, IReadOnlyList<uint> wanted)
    {
        int Rank(MissionSlot s)
        {
            var i = -1;
            for (var k = 0; k < wanted.Count; k++)
                if (wanted[k] == s.ItemId) { i = k; break; }
            return i;
        }
        MissionSlot? First(Func<MissionSlot, bool> which)
        {
            MissionSlot? best = null;
            foreach (var s in slots)
            {
                if (!which(s)) continue;
                var r = Rank(s);
                if (wanted.Count > 0 && r < 0) continue;
                if (best is not { } b || r < Rank(b)) best = s;
            }
            return best;
        }
        switch (goal)
        {
            case GatherGoal.Collectables:
                return First(s => s.Collectable)?.Index ?? -1;
            case GatherGoal.CollectablesAndItems:
                return (First(s => s.Collectable) ?? First(s => !s.Collectable))?.Index ?? -1;
            case GatherGoal.TimeAttack:
                return wanted.Count == 0 ? -1 : First(s => !s.Collectable)?.Index ?? -1;
            case GatherGoal.LimitedPoints:
            case GatherGoal.Items:
                return First(s => !s.Collectable)?.Index ?? -1;
            case GatherGoal.Chains:
            case GatherGoal.Boons:
            case GatherGoal.ChainsAndBoons:
            {
                var plain = slots.Where(s => !s.Collectable).ToList();
                if (plain.Count == 0) return -1;
                if (goal == GatherGoal.Chains)
                    return (plain.Where(s => Rank(s) >= 0).OrderBy(Rank).Cast<MissionSlot?>().FirstOrDefault() ?? plain[0]).Index;
                // Boons score: the best chance, a wanted item on a tie.
                return plain.OrderByDescending(s => s.BoonChance).ThenBy(s => Rank(s) < 0 ? int.MaxValue : Rank(s)).First().Index;
            }
            default:
                return -1;
        }
    }

    /// <summary>
    /// Collector's Stellar Standard (the next Brazen reaches the most collectability) is worth one of its charges: it isn't
    /// on already, the collectable is short of the top tier and one Meticulous or Scour won't get it there, and there's
    /// an attempt left after the Brazen to collect it.
    /// </summary>
    public static bool UseStellarStandard(int charges, bool highStandardOn, int collectability, int target, int integrity, int meticulousGain, int scourGain)
        => charges > 0 && !highStandardOn && target > 0 && collectability < target && integrity > 1
           && collectability + Math.Max(meticulousGain, scourGain) < target;

    /// <summary>
    /// Why the mission can't be reported right now, or null when it can. Every mission waits for the gathering windows
    /// and the game's scenes; a gatherer's or fisher's own mission also for the character to be free (no gathering, fishing, casting or event) and
    /// for bronze. A crafting mission isn't held up by those (the crafting stance and the moment after a craft would
    /// keep it waiting, and crafting missions were never checked for them).
    /// </summary>
    /// <param name="windowOpen">A gathering window ("Gathering", "GatheringMasterpiece") is open.</param>
    /// <param name="busy">Gathering, fishing, casting, mid-action or in an event.</param>
    /// <param name="sceneBusy">The game is between event-script steps.</param>
    /// <param name="gatherer">A miner's, botanist's or fisher's own mission.</param>
    public static string? ReportBlocker(bool windowOpen, bool busy, bool sceneBusy, Tier rank, bool gatherer)
        => AbandonBlocker(windowOpen, busy, sceneBusy, gatherer) ?? (gatherer && rank < Tier.Bronze ? L("it's below bronze") : null);

    /// <summary>Why the mission can't be abandoned right now, or null when it can (the same checks as reporting, without the medal).</summary>
    public static string? AbandonBlocker(bool windowOpen, bool busy, bool sceneBusy, bool gatherer)
        => windowOpen ? L("a gathering window is open")
            : gatherer && busy ? L("the character is busy (gathering, fishing, casting or talking)")
            : sceneBusy ? L("the game is in the middle of something")
            : null;

    /// <summary>The game's timer and the local clock may differ by this much before the game's is doubted.</summary>
    public const double TimerTolerance = 30;

    /// <summary>
    /// The seconds a mission has left, and where that came from: the game's timer when it agrees with the local clock
    /// (within <see cref="TimerTolerance"/>, when the local clock is exact: the loop took the mission itself), else the
    /// local clock. <paramref name="localExact"/> false: the clock counts from when the run took the mission up, which
    /// can only overstate the time left, so the game's timer is preferred whenever there is one.
    /// </summary>
    public static (double? Seconds, string Source) PickSecondsLeft(double? game, double? local, bool localExact)
    {
        if (game is { } g)
        {
            if (localExact && local is { } l && Math.Abs(g - l) > TimerTolerance) return (Math.Max(0, l), "local clock (the game's timer disagreed)");
            return (g, "game");
        }
        if (local is { } c) return (Math.Max(0, c), localExact ? "local clock" : "local clock from when the run took it up");
        return (null, "unknown");
    }

    /// <summary>
    /// The gathering item level of a mission's items by its class, for the boon chance before a run has seen one: their
    /// points don't name them (D 10, C 50, B 560, A 690, EX 700, EX+ 730, as the GatheringItem rows of the Sinus Ardorum
    /// items show).
    /// </summary>
    public static int GatheringItemLevel(MissionRank rank) => rank switch
    {
        MissionRank.D => 10,
        MissionRank.C => 50,
        MissionRank.B => 560,
        MissionRank.A => 690,
        MissionRank.EX => 700,
        _ => 730,
    };

    /// <summary>
    /// Seconds a mission has left from the game's end time and the server's clock, or null when that can't be the
    /// mission's (none, or further off than its time limit).
    /// </summary>
    public static double? SecondsLeft(long endTimestamp, long serverNow, int timeLimitSeconds)
    {
        if (endTimestamp <= 0 || serverNow <= 0) return null;
        var left = endTimestamp - serverNow;
        if (left < -5 || timeLimitSeconds > 0 && left > timeLimitSeconds + 30) return null;
        return Math.Max(0, left);
    }
}

/// <summary>
/// The gathering points of a mission area and which of them are done this round: the next one is the first of the
/// shortest way through those left (<see cref="NodeTour"/>); once all are done a new round starts.
/// </summary>
public sealed class MissionRoute
{
    private readonly IReadOnlyList<Vector3> points;
    private readonly HashSet<int> done = new();

    public MissionRoute(IReadOnlyList<Vector3> points) => this.points = points;

    public int Count => points.Count;
    /// <summary>Rounds started after the first.</summary>
    public int Rounds { get; private set; }
    public bool IsDone(int i) => done.Contains(i);
    public void Done(int i) => done.Add(i);

    /// <summary>The next point to go to from <paramref name="from"/>, or -1 when every one is done this round.</summary>
    public int Next(Vector3 from)
    {
        var order = NodeTour.Order(from, points, done);
        return order.Length > 0 ? order[0] : -1;
    }

    /// <summary>The points left in the order they'd be visited (for the debug log).</summary>
    public int[] Order(Vector3 from) => NodeTour.Order(from, points, done);

    public void NewRound()
    {
        done.Clear();
        Rounds++;
    }
}
