using System;
using System.Collections.Generic;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>The irreversible step a run was about to take when it last saved (none: nothing pending).</summary>
public enum LevePending { None, Accept, HandIn, Continue }

/// <summary>
/// A levequest run's state, saved per character before every irreversible step so a restart or a crash never spends or
/// counts twice: the leve, what the run may spend and has spent (the sum of confirmed acceptance costs, never the balance
/// going down), the sets chosen and confirmed, and the pending decision with what the game showed before it. Field names
/// are saved in the settings file: never rename them.
/// </summary>
[Serializable]
public sealed class LeveRunState
{
    public uint Leve { get; set; }
    public uint Job { get; set; }

    /// <summary>What accepting the leve costs in allowances (from the sheet).</summary>
    public int Cost { get; set; }

    /// <summary>The run's allowance limit when it started.</summary>
    public int Limit { get; set; }

    /// <summary>Allowances this run spent: the sum of the acceptances the journal confirmed.</summary>
    public int Spent { get; set; }

    /// <summary>The leve is in the journal for this run (accepted by it, or adopted).</summary>
    public bool Accepted { get; set; }

    /// <summary>The leve was in the journal already: taken over without a spend, its sets before the run unknown.</summary>
    public bool Adopted { get; set; }

    public int ChosenSets { get; set; }
    public int ConfirmedSets { get; set; }

    public LevePending Pending { get; set; }

    /// <summary>The allowances before the pending acceptance (for the debug log; the spend counts from <see cref="Cost"/>).</summary>
    public int AllowancesBefore { get; set; }

    /// <summary>The set's items in the bags before the pending hand-in, by item.</summary>
    public Dictionary<uint, int> BagsBefore { get; set; } = new();

    public DateTime Started { get; set; }

    /// <summary>The run stopped and waits for the player (the page shows where); a press of Continue reconciles again.</summary>
    public bool Stopped { get; set; }

    /// <summary>Why it stopped, in the player's words at the time (shown on the page).</summary>
    public string StopReason { get; set; } = "";

    /// <summary>A band run's band (its lowest level, <see cref="LeveBands.BandOf"/>); 0 for a single leve.</summary>
    public int Band { get; set; }

    /// <summary>Leves this run finished (a band run goes on to the next one).</summary>
    public int Finished { get; set; }

    /// <summary>The leves this run finished, by id: a band run never picks one of them again.</summary>
    public List<uint> FinishedLeves { get; set; } = new();

    /// <summary>
    /// High-quality copies the run's own production made for normal slots (a craft that came out high quality), by item,
    /// not yet handed in: only these may fill a normal slot with the player's setting off (<see cref="HqAllowance.Made"/>).
    /// </summary>
    public Dictionary<uint, int> MadeHq { get; set; } = new();

    /// <summary>
    /// A production pass ended with <paramref name="gained"/> more high-quality copies of the item than it began with;
    /// the <paramref name="askedHq"/> it ordered high quality (for high-quality slots) aren't extras.
    /// </summary>
    public void RecordMadeHq(uint item, int gained, int askedHq)
    {
        var extra = gained - askedHq;
        if (extra > 0) MadeHq[item] = MadeHq.GetValueOrDefault(item) + extra;
    }

    /// <summary>A hand-in took <paramref name="count"/> of the run's own high-quality copies (never below 0).</summary>
    public void UseMadeHq(uint item, int count)
    {
        if (!MadeHq.TryGetValue(item, out var n)) return;
        if (n - count > 0) MadeHq[item] = n - count;
        else MadeHq.Remove(item);
    }

    /// <summary>Gil this run spent on materials so far, across Continue and every leve of a band run.</summary>
    public long GilSpent { get; set; }

    /// <summary>A production pass went from <paramref name="before"/> to <paramref name="after"/> gil: a drop counts, a gain never does.</summary>
    public void SpendGil(long before, long after) => GilSpent += Math.Max(0, before - after);

    /// <summary>The gil when the open production pass last counted (-1: no pass open). Saved, so a logout mid-pass still counts.</summary>
    public long GilPassFrom { get; set; } = -1;

    public bool GilPassOpen => GilPassFrom >= 0;

    /// <summary>A production pass starts with this much gil.</summary>
    public void BeginGilPass(long gil) => GilPassFrom = gil;

    /// <summary>Counts what the open pass spent so far (after a purchase): later counts start from here.</summary>
    public void GilCheckpoint(long gil)
    {
        if (!GilPassOpen) return;
        SpendGil(GilPassFrom, gil);
        GilPassFrom = Math.Min(GilPassFrom, gil);
    }

    /// <summary>The open pass ended (or the run stopped, or Continue found it open): its spend counts once.</summary>
    public void EndGilPass(long gil)
    {
        GilCheckpoint(gil);
        GilPassFrom = -1;
    }

    /// <summary>Gil the run may still spend under the limit (null: no limit set).</summary>
    public long? GilLeft(int limit) => limit <= 0 ? null : Math.Max(0, limit - GilSpent);

    /// <summary>A band run goes on to its next leve: the leve's own fields start afresh, what the run spent and may spend stay.</summary>
    internal void NextLeve(LeveInfo leve)
    {
        Leve = leve.Id;
        Job = leve.Job;
        Cost = leve.AllowanceCost;
        ChosenSets = leve.Sets;
        ConfirmedSets = 0;
        Accepted = false;
        Adopted = false;
        Stopped = false;
        StopReason = "";
        // Copies made for the last leve weren't made for this one: they are the player's now.
        MadeHq.Clear();
        Clear();
    }

    public void BeginAccept(int allowancesBefore)
    {
        Pending = LevePending.Accept;
        AllowancesBefore = allowancesBefore;
    }

    public void BeginHandIn(IReadOnlyDictionary<uint, int> bagsBefore)
    {
        Pending = LevePending.HandIn;
        BagsBefore = new Dictionary<uint, int>(bagsBefore);
    }

    public void BeginContinue() => Pending = LevePending.Continue;

    /// <summary>The journal showed the leve after the acceptance: its cost is spent, once.</summary>
    public void ConfirmAccept()
    {
        if (Pending != LevePending.Accept) return;
        Spent += Cost;
        Accepted = true;
        Clear();
    }

    /// <summary>The bags showed the set gone: it counts, once.</summary>
    public void ConfirmSet()
    {
        if (Pending != LevePending.HandIn) return;
        ConfirmedSets++;
        Clear();
    }

    public void Clear()
    {
        Pending = LevePending.None;
        BagsBefore = new();
    }
}
