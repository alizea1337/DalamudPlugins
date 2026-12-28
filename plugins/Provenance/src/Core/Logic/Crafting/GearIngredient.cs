using System;
using System.Collections.Generic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Crafting;

internal readonly record struct GearSlot(uint Recipe, int Index, uint Item, ushort Notebook);
internal readonly record struct GearStock(int Normal, int High)
{
    // Inventory totals may exclude a piece locked by the picker. Count its physical slot,
    // then apply the same order and hand-in restrictions as for the other ingredients.
    public int Available(bool hq, int reservedHq, int? handInLimit)
    {
        var usable = hq ? High - reservedHq : Normal;
        return Math.Max(0, Math.Min(usable, handInLimit ?? int.MaxValue));
    }
}

internal readonly record struct GearFrame(GearSlot Slot, GearCopy[] Copies)
{
    public required bool Unselected { get; init; }
    public required bool SelectionFits { get; init; }
    public required bool NqAllowed { get; init; }
    public required bool HighQuality { get; init; }
    public required bool OtherStorageClear { get; init; }
    public required bool Busy { get; init; }
    public required ushort PickerId { get; init; }
    public required bool PickerReady { get; init; }
    /// <summary>A picker is bound but not shown: a leftover of an earlier choice, never one the player is opening.</summary>
    public bool PickerHidden { get; init; }
    public bool PickerOpen => PickerId != 0;
    /// <summary>
    /// No NQ copy, and every copy in the bags is an untouched HQ piece this run crafted (owner, 2026-12-20): one of them may
    /// be picked for the player. HQ pieces the player already had keep the choice with the player.
    /// </summary>
    public bool RunHq { get; init; }
    // The first row is safe only when every possibility is interchangeable. Never infer the game's ordering.
    public bool Plain => OtherStorageClear && (NqAllowed && Array.TrueForAll(Copies, static copy => copy.Piece.Safe) || RunHq);

    /// <summary>The frame RecipeGear builds from one reading of the row and the stock in the bags.</summary>
    /// <param name="runHqUnused">HQ copies of this item the run crafted and hasn't used yet (<see cref="RunCraftedHq"/>).</param>
    /// <param name="runCrafter">The crafting character's content id: a run-crafted piece carries it as its maker (0: unknown).</param>
    /// <param name="playersAmong">One of the NQ copies is the player's own and has to stay: only copies by one maker are alike then.</param>
    public static GearFrame From(GearSlot slot, GearCopy[] copies, GearReading reading, (int Nq, int Hq) available,
        bool requireHq, bool otherStorageClear, int runHqUnused = 0, ulong runCrafter = 0, bool playersAmong = false) => new(slot, copies)
    {
        RunHq = available is { Nq: 0, Hq: > 0 } && copies.Length > 0 && copies.Length <= runHqUnused && runCrafter != 0
                && Array.TrueForAll(copies, copy => copy.Piece.SafeHq && copy.Maker == runCrafter),
        Unselected = reading.RowEmpty,
        SelectionFits = CraftStartCheck.IngredientsFit(1, (reading.Nq, reading.Hq), available,
            CraftStartCheck.PlannedHq(1, available.Hq, requireHq)),
        NqAllowed = available.Hq == 0 && available.Nq > 0 && (!playersAmong || Array.TrueForAll(copies, copy => copy.Maker == copies[0].Maker)),
        HighQuality = reading.Hq == 1,
        OtherStorageClear = otherStorageClear,
        PickerId = reading.Picker,
        PickerReady = reading.Ready,
        PickerHidden = reading.Picker != 0 && !reading.Visible,
        Busy = reading.Busy,
    };
}
internal enum GearAction { Open, Wait, Select, Manual, Ready, Stop }
internal enum GearNotice
{
    None, ClearFirst, NotUsable, Cancelled, SceneBusy, InputTimeout, PickerTimeout,
    NotebookChanged, RowChanged, StockChanged, PickerChanged, SelectionChanged, UnsafePiece, NotebookNotReady,
}

/// <summary>Value-only picker observations. Reading a frame never authorises a selection.</summary>
internal readonly record struct GearReading(bool Busy, GearNotice Problem = GearNotice.None, ushort Picker = 0,
    bool Visible = false, bool Ready = false, bool LabelVisible = false, bool LabelMatches = false, int Nq = 0, int Hq = 0,
    uint Item = 0)
{
    // The label node stays visible after a pick and only changes its text ("Unselected" to "Selected"). The counts are
    // the game's data; a label that still reads "Unselected" vetoes them, so a row counts as filled only when both agree.
    public bool RowEmpty => Nq + Hq == 0 || LabelVisible && LabelMatches;

    public string? ChangeFrom(GearReading? previous)
    {
        if (previous == this) return null;
        if (Problem != GearNotice.None) return $"{Problem}, scene busy {Busy}";
        return $"picker {Picker}, visible {Visible}, ready {Ready}, label visible {LabelVisible}, label matches {LabelMatches}, "
            + $"selected NQ/HQ {Nq}/{Hq}, scene busy {Busy}";
    }
}

/// <param name="NormalQuality">The piece carries no item flag at all.</param>
/// <param name="HighQuality">The piece carries the HQ flag and no other.</param>
internal readonly record struct GearPiece(bool Ordinary, bool NormalQuality, int Condition, int Spiritbond,
    bool Melded, bool Dyed, bool Glamoured, bool InGearset, bool HighQuality = false)
{
    private bool Untouched => Ordinary && Condition == 30000 && Spiritbond == 0 && !Melded && !Dyed && !Glamoured && !InGearset;
    public bool Safe => Untouched && NormalQuality;
    /// <summary>An untouched HQ piece: safe to pick only when the run crafted it (<see cref="GearFrame.RunHq"/>).</summary>
    public bool SafeHq => Untouched && HighQuality;
}

// Keep an exact, short-lived snapshot of the possible choices, never an inventory pointer.
internal readonly record struct GearCopy(int Bag, int Slot, GearPiece Piece, byte Flags, ulong Maker, uint Glamour,
    (byte, byte) Dyes, (ushort, ushort, ushort, ushort, ushort) Materia, (byte, byte, byte, byte, byte) Grades);

/// <summary>One equipment ingredient, from the first look at its row to the synthesis click.</summary>
internal sealed class GearIngredient
{
    private static readonly TimeSpan PickerWait = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ResponseWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CancellationGrace = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PlayerWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan InputWait = TimeSpan.FromSeconds(30);
    private enum Phase { Start, Opening, Submitted, Manual, Confirmed, Rechecking }
    private Phase phase;
    private GearSlot slot;
    private GearCopy[]? copies;
    private ushort pickerId;
    private bool confirmedHq;
    private (uint Item, bool Hq)? submitted;
    private bool closedForPreparation;
    private bool reopenedWhileSettling;
    private bool otherStorageUncertain;
    private DateTime until;
    private DateTime responseDue;
    private DateTime? notebookLost;
    private DateTime? cancelledAt;
    private bool plainHandoff;
    public ushort StalePicker { get; private set; }
    /// <summary>A hidden picker that was already bound before our request: it never takes a callback of ours.</summary>
    public ushort LeftoverPicker { get; private set; }
    /// <summary>The picker the player chose in: once hidden it stays bound but is closed (2026-12-18 report).</summary>
    private ushort playerPicker;
    /// <summary>Whether a bound picker is one this choice no longer answers or waits for.</summary>
    public bool Ignores(ushort picker) => picker != 0 && (picker == StalePicker || picker == LeftoverPicker || picker == playerPicker
                                                          || closed.Contains(picker));
    /// <summary>Every picker this choice has seen answered or left over: a recheck forgets StalePicker, not these.</summary>
    private readonly HashSet<ushort> closed = [];
    private bool originalStillReady;
    private ushort manualPicker;
    private bool SawManualPicker => manualPicker != 0;
    // A late Select must never count as a manual choice after cancellation.
    private bool selectSent;
    private bool? previousHq;
    public void SelectionSent(uint item, bool highQuality = false) => submitted = (item, highQuality);
    public bool AutomaticSelection(GearReading row)
        => submitted is { } sent && !SawManualPicker && !row.RowEmpty && row.Item == sent.Item
            && (row.Nq, row.Hq) == (sent.Hq ? (0, 1) : (1, 0));
    public bool Manual => phase == Phase.Manual;
    public GearNotice Notice { get; private set; }
    public GearAction Stop(GearNotice reason)
    {
        Notice = reason;
        return GearAction.Stop;
    }

    public void ExtendInputDeadline(DateTime now)
    {
        // Confirmation and bounded ingredient clicks grant time. Polling a busy scene does not.
        if (phase == Phase.Confirmed && now + InputWait > until) until = now + InputWait;
    }

    // The notebook can briefly lose its recipe while settling. Once selection begins,
    // a change of recipe must stop the craft immediately.
    public bool TryReopen()
    {
        if (copies != null && phase != Phase.Rechecking || reopenedWhileSettling) return false;
        notebookLost = null;
        reopenedWhileSettling = true;
        return true;
    }

    /// <summary>Keep the reopen limit and any completed choice across preparation of this craft.</summary>
    public bool PrepareAgain(bool closedLog)
    {
        notebookLost = null;
        if (copies == null) return true;
        if (phase is not (Phase.Confirmed or Phase.Rechecking)) return false;
        closedForPreparation |= closedLog;
        // Opening the recipe itself can call PrepareAgain several times for the same recheck.
        if (phase == Phase.Confirmed) reopenedWhileSettling = false;
        phase = Phase.Rechecking;
        return true;
    }

    private void Recheck(GearFrame frame, DateTime now)
    {
        // A reopened log may have a different id. With several possible pieces the row
        // cannot prove which one was restored. Ask again, even if the quality matches.
        var reopened = closedForPreparation || slot.Notebook != frame.Slot.Notebook;
        closedForPreparation = false;
        slot = slot with { Notebook = frame.Slot.Notebook };
        phase = Phase.Confirmed;
        until = now + InputWait;
        var ambiguous = reopened && SawManualPicker && (frame.Copies.Length != 1 || otherStorageUncertain);
        if (!frame.Unselected && !frame.PickerOpen && !ambiguous) return;
        // Even a plain remaining copy may differ from the one chosen by hand.
        submitted = null;
        phase = ambiguous ? Phase.Manual : Phase.Start;
        manualPicker = 0;
        plainHandoff = false;
        StalePicker = 0;
        cancelledAt = null;
        until = now + (ambiguous ? PlayerWait : PickerWait);
    }

    public static string Prompt(string name, (int Nq, int Hq) available, bool requireHq)
    {
        if (available.Hq > 0 && (available.Nq == 0 || CraftStartCheck.PlannedHq(1, available.Hq, requireHq) == 1))
            return L($"Choose an HQ {name} in the crafting log within one minute to continue.");
        if (available.Nq > 0 && available.Hq == 0)
            return L($"Choose an NQ {name} in the crafting log within one minute to continue.");
        return L($"Choose the {name} to use in the crafting log within one minute to continue.");
    }

    private void StartDeadline(DateTime now)
    {
        if (until == default) until = now + PickerWait;
    }

    public GearAction NotebookNotReady(DateTime now)
    {
        notebookLost ??= now;
        return now - notebookLost.Value < TimeSpan.FromSeconds(3)
            ? GearAction.Wait : Stop(GearNotice.NotebookNotReady);
    }

    // A binding can survive either picker. Only ignore it for interchangeable plain
    // pieces, never when reopening an empty row could lead to another callback.
    private bool IsStale(GearFrame frame, DateTime now)
    {
        if (!frame.PickerOpen || frame.PickerReady || !frame.Plain || frame.HighQuality && !frame.RunHq) return false;
        // A hidden picker from an earlier craft keeps its binding (2026-12-18 report). At Start no request of ours is
        // pending (a recheck only returns here after our Select was answered), so a hidden binding belongs to no one.
        // A shown picker, even one still loading, may be the player's and still counts as open.
        if (phase == Phase.Start && frame.PickerHidden) LeftoverPicker = frame.PickerId;
        if (phase == Phase.Rechecking && frame.Unselected) return false;
        if (phase == Phase.Submitted && now >= responseDue && !frame.Busy && !frame.Unselected
            && frame.SelectionFits && frame.PickerId == pickerId)
            StalePicker = pickerId;
        // A shown picker, even one still loading, may be the player's changing the piece: never stale.
        if (!frame.PickerHidden) return false;
        return plainHandoff || frame.PickerId == StalePicker || frame.PickerId == LeftoverPicker || closed.Contains(frame.PickerId)
            || StalePicker != 0 && frame.PickerId == manualPicker && !frame.Unselected;
    }

    public GearAction Next(GearFrame frame, DateTime now)
    {
        foreach (var known in (ReadOnlySpan<ushort>)[StalePicker, LeftoverPicker, playerPicker])
            if (known != 0) closed.Add(known);
        notebookLost = null;
        Notice = GearNotice.None;
        if (copies == null)
        {
            slot = frame.Slot;
            copies = [.. frame.Copies];
            StartDeadline(now);
        }
        // A duplicate may disappear while the log is closed. That cannot prove
        // the player chose the piece that remains in the bags.
        otherStorageUncertain |= !frame.OtherStorageClear;
        // Stock uncertainty cannot turn our own submission into a player's choice.
        if (frame.PickerOpen && !frame.Plain && (phase == Phase.Submitted || selectSent && frame.PickerId == StalePicker))
            return Stop(GearNotice.UnsafePiece);
        var bound = frame.PickerId;
        // The player's picker hides after the pick but keeps its binding. We never send it a callback, so a hidden one
        // counts as closed whatever the piece; a shown one is open again.
        if (frame.PickerHidden && frame.PickerId == playerPicker) frame = frame with { PickerId = 0 };
        if (IsStale(frame, now)) frame = frame with { PickerId = 0 };
        if (phase == Phase.Rechecking)
        {
            Recheck(frame, now);
            // A recheck that starts over meets a hidden leftover the way a first look does.
            if (phase == Phase.Start && IsStale(frame, now)) frame = frame with { PickerId = 0 };
        }
        if (slot != frame.Slot) return Stop(GearNotice.RowChanged);
        if (frame.Copies.Length == 0 || !frame.Copies.AsSpan().SequenceEqual(copies)) return Stop(GearNotice.StockChanged);
        if (now >= until)
            return Stop(frame.Busy ? GearNotice.SceneBusy : phase == Phase.Confirmed ? GearNotice.InputTimeout : GearNotice.PickerTimeout);
        // Once the window appears, a delayed callback may only go to that same instance.
        if (pickerId != 0 && pickerId != frame.PickerId && (frame.PickerOpen || phase == Phase.Opening)
            && !(Manual && plainHandoff && frame.Plain))
            return Stop(frame.PickerOpen ? GearNotice.PickerChanged : GearNotice.Cancelled);
        pickerId = frame.PickerId;
        var selected = !frame.PickerOpen && !frame.Unselected && frame.SelectionFits;
        if (phase == Phase.Confirmed)
        {
            if (!selected || frame.HighQuality != confirmedHq || !frame.Plain && !SawManualPicker)
                return Stop(GearNotice.SelectionChanged);
            return frame.Busy ? GearAction.Wait : GearAction.Ready;
        }

        // A pre-existing picker (other than a hidden plain one, see IsStale), or a change to the row
        // before our picker arrived, means we can no longer identify our own request.
        var noResponse = phase is Phase.Opening or Phase.Submitted && !selected && !frame.Busy && now >= responseDue;
        if (noResponse || phase == Phase.Start && (frame.PickerOpen || !frame.Plain) ||
            phase == Phase.Opening && (!frame.Unselected || !frame.Plain))
        {
            plainHandoff = noResponse && frame.Unselected && frame.Plain;
            if (plainHandoff)
            {
                StalePicker = bound;
                originalStillReady = selectSent && frame.PickerOpen && frame.PickerReady;
            }
            phase = Phase.Manual;
            until = now + PlayerWait;
        }
        if (Manual)
        {
            if (ManualChoice(frame, selected, now) is { } action) return action;
        }
        else if (!frame.Plain) return Stop(GearNotice.UnsafePiece);
        // Record the choice as soon as the picker closes, even if a scene delays the next click.
        if (selected)
        {
            phase = Phase.Confirmed;
            confirmedHq = frame.HighQuality;
            ExtendInputDeadline(now);
            return frame.Busy ? GearAction.Wait : GearAction.Ready;
        }
        if (frame.Busy) return GearAction.Wait;
        if (phase == Phase.Start && frame.Unselected)
        {
            phase = Phase.Opening;
            responseDue = now + ResponseWait;
            return GearAction.Open;
        }
        if (phase == Phase.Opening)
        {
            if (!frame.PickerOpen || !frame.PickerReady || !frame.Unselected) return GearAction.Wait;
            phase = Phase.Submitted;
            responseDue = now + ResponseWait;
            selectSent = true;
            return GearAction.Select;
        }
        return GearAction.Wait;
    }

    private GearAction? ManualChoice(GearFrame frame, bool selected, DateTime now)
    {
        if (!frame.Unselected || frame.PickerOpen) cancelledAt = null;
        // The binding can outlive the visible picker. A fresh ready picker owns the
        // choice and its cancellation. Otherwise only an unchanged plain NQ row qualifies.
        originalStillReady &= frame.PickerId == StalePicker && frame.PickerReady && frame.Plain;
        if (originalStillReady) return GearAction.Manual;
        // An empty row after our picker disappeared belongs to the player. Keep selectSent for cancellation safety.
        if (plainHandoff && frame.Unselected) submitted = null;
        if (frame.PickerOpen && frame.PickerReady || !frame.Plain) plainHandoff = false;
        if (!frame.Plain) StalePicker = 0;
        if (plainHandoff && selected && (!frame.HighQuality || frame.RunHq)) return null;
        if (frame.PickerOpen && frame.PickerReady && !SawManualPicker)
        {
            manualPicker = playerPicker = frame.PickerId;
            previousHq = frame.Unselected ? null : frame.HighQuality;
            cancelledAt = null;
        }
        if (!frame.PickerOpen && SawManualPicker)
        {
            // An unchanged preselection is indistinguishable from cancelling.
            if (selected && previousHq != frame.HighQuality) return null;
            // The row can fill a frame after the picker closes. An empty row keeps the observed
            // picker for the grace period: a fill within it is this choice, none is a cancellation.
            if (frame.Unselected && previousHq == null && !selectSent) cancelledAt ??= now;
            else
            {
                manualPicker = 0;
                if (frame.Unselected && previousHq == null) cancelledAt ??= now;
            }
        }
        if (cancelledAt is { } closed && now - closed >= CancellationGrace) return Stop(GearNotice.Cancelled);
        if (selected) Notice = GearNotice.ClearFirst;
        else if (!frame.PickerOpen && !frame.Unselected) Notice = GearNotice.NotUsable;
        return GearAction.Manual;
    }
}
