using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Cosmic.Logic;

public enum ToolConfirmation { Tick, Wait, Confirm }
public enum UpgradeBox { Hidden, Unavailable, Unticked, Ticked }

/// <summary>What becomes of the Yes/No open while an upgrade waits for its confirmation (Leave: it is the player's to answer).</summary>
public enum UpgradeQuestion { Answer, Decline, Leave }

/// <summary>What leaving Researchingway's counter does next.</summary>
public enum CounterLeave { Done, Wait, SkipTalk, PickLast, CloseClassList, GiveUp }

/// <summary>What is open at Researchingway's counter when an upgrade ends (gone through or not).</summary>
/// <param name="Menu">A SelectString menu is open.</param>
/// <param name="MenuLeavable">That menu is his and ends in his "Nothing." (<see cref="CosmicTools.LeavableMenu"/>).</param>
/// <param name="ClassList">His list of classes (SelectIconString) is open.</param>
/// <param name="Question">A Yes/No question is open.</param>
/// <param name="Occupied">The game holds the character in an event.</param>
/// <param name="Talked">This upgrade talked to him (a walk that failed never did).</param>
/// <param name="TimedOut">The wait for leaving him has run out.</param>
public readonly record struct CounterView(bool Talk, bool Menu, bool MenuLeavable, bool ClassList, bool Question, bool SceneBusy,
    bool Occupied, bool Talked, bool TimedOut);

/// <summary>
/// The research each cosmic tool stage needs (WKSCosmoToolDataAmount, one table for every class): per stage and
/// research type, the total needed to get that stage, and the most a class can hold while it has it (research above
/// that is lost). Totals, not steps: nothing is used up by an upgrade.
/// </summary>
public sealed class ToolTable
{
    private readonly int[][] required;
    private readonly int[][] max;

    /// <param name="required">Per stage (0 = the first prototype … 19 = the final tool), per type (0 = type I).</param>
    /// <param name="max">The same shape: how much a class can hold of each type while it has the stage.</param>
    public ToolTable(int[][] required, int[][] max)
    {
        this.required = required;
        this.max = max;
    }

    public int Stages => required.Length;

    /// <summary>Research of a type needed in total to get <paramref name="stage"/> (0 past the end).</summary>
    public int Required(int stage, int type) => stage >= 0 && stage < required.Length && type < required[stage].Length ? required[stage][type] : 0;

    /// <summary>The most research of a type a class can hold while it has <paramref name="stage"/>.</summary>
    public int Max(int stage, int type) => stage >= 0 && stage < max.Length && type < max[stage].Length ? max[stage][type] : 0;
}

/// <summary>Where a class's cosmic tool stands.</summary>
/// <param name="Held">The stage it has, counted from 0 (the first prototype) to 19 (the final tool).</param>
/// <param name="Unlocked">The highest stage it may get for now (later planets open more).</param>
/// <param name="Current">Research held per type (index 0 = type I).</param>
public sealed record ToolProgress(uint ClassJob, int Held, int Unlocked, int[] Current)
{
    public int Have(int type) => type < Current.Length ? Current[type] : 0;
}

/// <summary>A ticked class as the run sees it: how much it matters, how far along it is, and whether it can go on.</summary>
/// <param name="Weight">Higher first; classes of the same weight rise together.</param>
/// <param name="Progress">The tool's stage (tool goal) or the class score (score goal): the lowest of a weight goes first.</param>
/// <param name="Blocked">Why the class can't go on right now, or null.</param>
public sealed record WeightedClass(uint ClassJob, int Weight, long Progress, bool Done, string? Blocked);

/// <summary>The cosmic tool grind's choices: pure, so it's tested without the game.</summary>
public static class CosmicTools
{
    /// <summary>
    /// One of Researchingway's own questions is answered when it names the class being upgraded and declined when it doesn't.
    /// Any other question isn't the upgrade's: it is left for the player, whatever it names.
    /// </summary>
    public static UpgradeQuestion Question(bool his, bool namesClass)
        => !his ? UpgradeQuestion.Leave : namesClass ? UpgradeQuestion.Answer : UpgradeQuestion.Decline;

    /// <summary>For a recognised upgrade question, a visible checkbox must be ticked and the game must enable Yes.</summary>
    public static ToolConfirmation Confirmation(UpgradeBox box, bool yesReady) => box switch
    {
        UpgradeBox.Unticked => ToolConfirmation.Tick,
        UpgradeBox.Hidden or UpgradeBox.Ticked when yesReady => ToolConfirmation.Confirm,
        _ => ToolConfirmation.Wait,
    };

    /// <summary>
    /// Leaving his counter once an upgrade ends: after the exchange the game shows his main menu again, and while it is
    /// open the character stays held in his event (no gearset change, no talking to anyone else). His talk is clicked
    /// through, his list of classes closed, his menu left through its last entry ("Nothing."); nothing is clicked while
    /// the scene plays. A menu that can't be left that way and a question are left alone. Once the wait has run out, a
    /// window still open stops the upgrade (the loop never takes over with one open); being held without a window goes on.
    /// </summary>
    public static CounterLeave Leaving(CounterView v)
    {
        if (v.TimedOut) return v.Talk || v.Menu || v.ClassList || v.Question ? CounterLeave.GiveUp : CounterLeave.Done;
        if (v.Talk) return CounterLeave.SkipTalk;
        if (v.SceneBusy) return CounterLeave.Wait;
        if (v.ClassList) return CounterLeave.CloseClassList;
        if (v.Menu) return v.MenuLeavable ? CounterLeave.PickLast : CounterLeave.Wait;
        if (v.Question) return CounterLeave.Wait;
        return v.Talked && v.Occupied ? CounterLeave.Wait : CounterLeave.Done;
    }

    /// <summary>
    /// The open menu is his and can be left through its last entry: it is his (the same entries as when the upgrade first
    /// opened it, spaces round them not counting; or he is the target once the upgrade has talked to him), and its last
    /// entry is the last one seen in his menu ("Nothing."), never picked by its position alone.
    /// </summary>
    public static bool LeavableMenu(IReadOnlyList<string> seen, IReadOnlyList<string> now, bool targetIsHim, bool talked)
    {
        if (seen.Count == 0 || now.Count < 2 || now[^1].Trim() != seen[^1].Trim()) return false;
        return (talked && targetIsHim) || seen.Select(e => e.Trim()).SequenceEqual(now.Select(e => e.Trim()));
    }

    public const int Types = 7;
    /// <summary>Index of the final tool (the 20th stage).</summary>
    public const int FinalStage = 19;
    /// <summary>Cosmic class score at which a class earns its "of the Stars" title.</summary>
    public const int ScoreTitle = 500_000;
    /// <summary>
    /// Research needed only for a stage after the next counts this much against research for the next one: a tie-breaker,
    /// since the tool goes nowhere until the next stage's research is all there.
    /// </summary>
    private const double LaterWeight = 0.1;
    /// <summary>Another planet must pay this much more useful research before the run moves there.</summary>
    private const double MoveFactor = 1.25;

    /// <summary>Roman numeral of a research type (1 → "I").</summary>
    public static string Numeral(int type) => type switch
    {
        1 => "I", 2 => "II", 3 => "III", 4 => "IV", 5 => "V", 6 => "VI", 7 => "VII", _ => type.ToString(),
    };

    /// <summary>The tool has all the research its next stage needs, and that stage is open.</summary>
    public static bool Ready(ToolProgress p, ToolTable t)
    {
        if (p.Held >= p.Unlocked || p.Held + 1 >= t.Stages) return false;
        for (var i = 0; i < Types; i++)
            if (p.Have(i) < t.Required(p.Held + 1, i)) return false;
        return true;
    }

    /// <summary>Research of a type still missing for the next stage.</summary>
    public static int Missing(ToolProgress p, ToolTable t, int type)
        => p.Held + 1 >= t.Stages ? 0 : Math.Max(0, t.Required(p.Held + 1, type) - p.Have(type));

    /// <summary>
    /// How much of a mission's research still counts for the class towards <paramref name="target"/>: per type, what
    /// fits under the current cap (more is lost), research for the next stage in full and research only needed for a
    /// later stage at a tenth, so what the next stage still lacks comes first. 0 once the tool is at the target.
    /// </summary>
    /// <param name="multiplier">The tier's multiplier (gold 5, silver 4, bronze 1).</param>
    public static double Useful(ToolProgress p, ToolTable t, int target, IEnumerable<ResearchGain> gains, double multiplier)
    {
        if (p.Held >= target) return 0;
        var next = p.Held + 1;
        double value = 0;
        foreach (var g in gains)
        {
            if (g.ClassJob != p.ClassJob || g.Type is < 1 or > Types || g.Amount <= 0) continue;
            var i = g.Type - 1;
            var have = p.Have(i);
            var got = g.Amount * multiplier;
            var kept = Math.Min(got, Math.Max(0, t.Max(p.Held, i) - have));
            var forNext = Math.Min(kept, Math.Max(0, t.Required(next, i) - have));
            var later = Math.Max(0, t.Required(target, i) - Math.Max(have, t.Required(next, i)));
            value += forNext + LaterWeight * Math.Min(kept - forNext, later);
        }
        return value;
    }

    /// <summary>
    /// The class to work on next: the highest weight among those not done and not blocked, the one furthest behind
    /// among equals (then job order). Null when none can go on.
    /// </summary>
    public static WeightedClass? Next(IEnumerable<WeightedClass> classes)
        => classes.Where(c => !c.Done && c.Blocked == null)
            .OrderByDescending(c => c.Weight).ThenBy(c => c.Progress).ThenBy(c => c.ClassJob)
            .FirstOrDefault();

    /// <summary>
    /// The planet to work a class on: the one whose missions pay it the most useful research. The current planet
    /// stays while it pays something and no other pays clearly more, so the run doesn't fly back and forth.
    /// </summary>
    /// <param name="value">Useful research of the class's best mission per planet (open planets only).</param>
    public static Planet? BestPlanet(Planet? current, IReadOnlyDictionary<Planet, double> value)
    {
        var best = value.Where(v => v.Value > 0).OrderByDescending(v => v.Value).ThenBy(v => v.Key).Select(v => (Planet?)v.Key).FirstOrDefault();
        if (best == null) return null;
        if (current is { } here && value.TryGetValue(here, out var stay) && stay > 0 && value[best.Value] < stay * MoveFactor) return here;
        return best;
    }
}
