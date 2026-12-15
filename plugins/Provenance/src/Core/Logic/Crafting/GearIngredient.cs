using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Crafting;

internal readonly record struct GearSlot(uint Recipe, int Index, uint Item, ushort Notebook);
internal readonly record struct GearFrame(GearSlot Slot, bool Unselected, bool SelectionFits, bool NqAllowed, ushort PickerId, bool Busy,
    GearCopy[] Copies, bool HighQuality = false, bool PickerReady = true)
{
    public bool PickerOpen => PickerId != 0;
    // The first row is safe only when every possibility is interchangeable. Never infer the game's ordering.
    public bool Plain => NqAllowed && Array.TrueForAll(Copies, static copy => copy.Piece.Safe);
}
internal enum GearAction { Open, Wait, Select, Manual, Ready, Stop }

internal readonly record struct GearPiece(bool Ordinary, bool NormalQuality, int Condition, int Spiritbond,
    bool Melded, bool Dyed, bool Glamoured, bool InGearset)
{
    public bool Safe => Ordinary && NormalQuality && Condition == 30000 && Spiritbond == 0
                        && !Melded && !Dyed && !Glamoured && !InGearset;
}

// Keep an exact, short-lived snapshot of the possible choices, never an inventory pointer.
internal readonly record struct GearCopy(int Bag, int Slot, GearPiece Piece, byte Flags, ulong Maker, uint Glamour,
    (byte, byte) Dyes, (ushort, ushort, ushort, ushort, ushort) Materia, (byte, byte, byte, byte, byte) Grades);

/// <summary>One equipment ingredient, from the first look at its row to the synthesis click.</summary>
internal sealed class GearIngredient
{
    private static readonly TimeSpan PickerWait = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PlayerWait = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan InputWait = TimeSpan.FromSeconds(30);
    private enum Phase { Start, Opening, Submitted, Manual, Confirmed, Rechecking }
    private Phase phase;
    private GearSlot slot;
    private GearCopy[]? copies;
    private ushort pickerId;
    private bool confirmedHq;
    private bool closedForPreparation;
    private DateTime until;
    private bool sawManualPicker;
    private bool? previousHq;
    public bool Manual => phase == Phase.Manual;

    /// <summary>Only a completed choice survives food, medicine or a new rotation for this craft.</summary>
    public bool PrepareAgain(bool closedLog)
    {
        if (phase is not (Phase.Confirmed or Phase.Rechecking)) return false;
        closedForPreparation |= closedLog;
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
        if (!frame.Unselected && !frame.PickerOpen && !(reopened && sawManualPicker && frame.Copies.Length != 1)) return;
        phase = Phase.Start;
        sawManualPicker = false;
        until = now + PickerWait;
    }

    public static string Prompt(string name, (int Nq, int Hq) available, bool requireHq)
    {
        if (available.Hq > 0 && (available.Nq == 0 || CraftStartCheck.PlannedHq(1, available.Hq, requireHq) == 1))
            return L($"Choose an HQ {name} in the crafting log within one minute to continue.");
        if (available.Nq > 0 && available.Hq == 0)
            return L($"Choose an NQ {name} in the crafting log within one minute to continue.");
        return L($"Choose the {name} to use in the crafting log within one minute to continue.");
    }

    public GearAction Next(GearFrame frame, DateTime now)
    {
        if (copies == null)
        {
            slot = frame.Slot;
            copies = [.. frame.Copies];
            until = now + PickerWait;
        }
        if (phase == Phase.Rechecking) Recheck(frame, now);
        if (slot != frame.Slot || now >= until || frame.Copies.Length == 0 || !frame.Copies.AsSpan().SequenceEqual(copies))
            return GearAction.Stop;
        // Once the window appears, a delayed callback may only go to that same instance.
        if (pickerId != 0 && pickerId != frame.PickerId && (frame.PickerOpen || phase == Phase.Opening))
            return GearAction.Stop;
        pickerId = frame.PickerId;
        var selected = !frame.PickerOpen && !frame.Unselected && frame.SelectionFits;
        if (phase == Phase.Confirmed)
        {
            if (!selected || frame.HighQuality != confirmedHq || !frame.Plain && !sawManualPicker) return GearAction.Stop;
            return frame.Busy ? GearAction.Wait : GearAction.Ready;
        }

        // A pre-existing picker, or a change to the row before our picker arrived,
        // means we can no longer identify our own request.
        if (phase == Phase.Start && (frame.PickerOpen || !frame.Plain) ||
            phase == Phase.Opening && (!frame.Unselected || !frame.Plain))
        {
            phase = Phase.Manual;
            until = now + PlayerWait;
        }
        if (Manual)
        {
            if (frame.PickerOpen && frame.PickerReady && !sawManualPicker)
            {
                sawManualPicker = true;
                previousHq = frame.Unselected ? null : frame.HighQuality;
            }
            // Closing the picker on the same preselection is indistinguishable from cancelling.
            if (!frame.PickerOpen && (!selected || previousHq == frame.HighQuality)) sawManualPicker = false;
            if (!selected || !sawManualPicker) return GearAction.Manual;
        }
        else if (!frame.Plain) return GearAction.Stop;
        // Record the choice as soon as the picker closes, even if a scene delays the next click.
        if (selected)
        {
            phase = Phase.Confirmed;
            confirmedHq = frame.HighQuality;
            var finishBy = now + InputWait;
            if (finishBy > until) until = finishBy;
            return frame.Busy ? GearAction.Wait : GearAction.Ready;
        }
        if (frame.Busy) return GearAction.Wait;
        if (phase == Phase.Start && frame.Unselected)
        {
            phase = Phase.Opening;
            return GearAction.Open;
        }
        if (phase == Phase.Opening)
        {
            if (!frame.PickerOpen || !frame.PickerReady || !frame.Unselected) return GearAction.Wait;
            phase = Phase.Submitted;
            return GearAction.Select;
        }
        return GearAction.Wait;
    }
}
