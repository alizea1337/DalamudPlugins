using System.Collections.Generic;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>What a run does next after reconciling with the game.</summary>
internal enum LeveStep { Accept, HandIn, Finished, Pause, Wait }

/// <summary>Why a run waits for the player.</summary>
internal enum LevePause
{
    None,
    /// <summary>The accept was pressed but the journal doesn't show the leve: never pressed again on its own.</summary>
    UnresolvedAccept,
    /// <summary>A hand-in took something other than exactly the set.</summary>
    UnexpectedHandIn,
    /// <summary>The leve left the journal before any set was handed in.</summary>
    LeftJournal,
    /// <summary>Every chosen set is in, yet the leve is still in the journal.</summary>
    SetsDone,
    /// <summary>"Submit additional items?" was answered, yet the leve left the journal.</summary>
    UnresolvedContinue,
}

internal readonly record struct Reconciled(LeveStep Step, LevePause Why = LevePause.None);

/// <summary>
/// A run's state against the game, at a start, a resume or a restart: the journal and the bags settle the pending
/// decision first (a confirmed acceptance is spent once, a set gone is counted once), anything they can't settle pauses
/// for the player and is never repeated, then the next step follows. A leve of the run already in the journal before
/// any acceptance is adopted without a spend.
/// </summary>
internal static class LeveReconcile
{
    /// <param name="bags">The set's items in the bags now, by item.</param>
    /// <param name="set">One set's items and counts, by item.</param>
    public static Reconciled Run(LeveRunState run, bool inJournal, IReadOnlyDictionary<uint, int> bags, IReadOnlyDictionary<uint, int> set)
        => Run(run, journalReady: true, inJournal, bags, set);

    /// <param name="journalReady">The journal's leve list has loaded; until then nothing is settled (<see cref="LeveStep.Wait"/>).</param>
    /// <param name="bags">The set's items in the bags now, by item; null while a bag isn't loaded (wait, never "gone").</param>
    /// <param name="batchInJournal">The journal lists the batch leve whose acceptance is pending (<see cref="LeveRunState.BatchLeve"/>).</param>
    public static Reconciled Run(LeveRunState run, bool journalReady, bool inJournal, IReadOnlyDictionary<uint, int>? bags, IReadOnlyDictionary<uint, int> set,
        bool batchInJournal = false)
    {
        if (!journalReady || bags == null) return new(LeveStep.Wait);
        switch (run.Pending)
        {
            case LevePending.Accept when run.BatchLeve != 0:
                // A batch leve is never pressed again either way; one the journal doesn't show counts as spent
                // (GiveUpBatchAccept) and doesn't hold up the run's own leve.
                if (batchInJournal) run.ConfirmBatchAccept();
                else run.GiveUpBatchAccept();
                break;
            case LevePending.Accept:
                if (!inJournal) return new(LeveStep.Pause, LevePause.UnresolvedAccept);
                run.ConfirmAccept();
                break;
            case LevePending.HandIn:
                switch (SetReceipts.Check(run.BagsBefore, bags, set))
                {
                    case SetReceipt.HandedIn:
                        run.ConfirmSet();
                        // Which quality went isn't known here: the set's counts come off the run's own copies, so the
                        // player's high quality is never let in in their place.
                        foreach (var (item, count) in set) run.UseMadeHq(item, count);
                        break;
                    case SetReceipt.NotYet when inJournal: run.Clear(); break;
                    default: return new(LeveStep.Pause, LevePause.UnexpectedHandIn);
                }
                break;
            case LevePending.Continue:
                if (!inJournal) return new(LeveStep.Pause, LevePause.UnresolvedContinue);
                run.Clear();
                break;
        }
        // Away from the counter, leves planned for the visit and not accepted yet are no longer taken along.
        run.BatchToAccept.Clear();
        if (!run.Accepted)
        {
            if (!inJournal) return new(LeveStep.Accept);
            run.Accepted = true;
            run.Adopted = true;
        }
        if (!inJournal) return run.ConfirmedSets > 0 ? new(LeveStep.Finished) : new(LeveStep.Pause, LevePause.LeftJournal);
        return run.ConfirmedSets >= run.ChosenSets ? new(LeveStep.Pause, LevePause.SetsDone) : new(LeveStep.HandIn);
    }
}
