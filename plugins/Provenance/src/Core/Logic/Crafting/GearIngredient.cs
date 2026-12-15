using System;

namespace Provenance.Core.Logic.Crafting;

internal readonly record struct GearSlot(uint Recipe, int Index, uint Item, ushort Notebook);
internal readonly record struct GearFrame(GearSlot Slot, bool Unselected, bool SelectionFits, bool Plain, bool PickerOpen, bool Busy);
internal enum GearAction { Open, Wait, Select, Manual, Ready, Stop }

internal readonly record struct GearPiece(bool Ordinary, bool NormalQuality, int Condition, int Spiritbond,
    bool Melded, bool Dyed, bool Glamoured, bool InGearset)
{
    public bool Safe => Ordinary && NormalQuality && Condition == 30000 && Spiritbond == 0
                        && !Melded && !Dyed && !Glamoured && !InGearset;
}

/// <summary>One equipment ingredient, from the first look at its row to the synthesis click.</summary>
internal sealed class GearIngredient
{
    private enum Phase { Start, Opening, Submitted, Manual, Confirmed }
    private Phase phase;
    private GearSlot? slot;
    private DateTime until;
    private bool sawManualPicker;
    public bool Manual => phase == Phase.Manual;

    public GearAction Next(GearFrame frame, DateTime now)
    {
        if (slot == null)
        {
            slot = frame.Slot;
            until = now.AddSeconds(15);
        }
        if (slot != frame.Slot || now >= until) return GearAction.Stop;
        var selected = !frame.PickerOpen && !frame.Unselected && frame.SelectionFits;
        if (phase == Phase.Confirmed)
        {
            if (!selected || !frame.Plain && !sawManualPicker) return GearAction.Stop;
            return frame.Busy ? GearAction.Wait : GearAction.Ready;
        }

        // Never answer a picker we found open, or switch back to automatic selection
        // after a protected piece appeared among the candidates.
        if (phase == Phase.Start && frame.PickerOpen || (phase is Phase.Start or Phase.Opening && !frame.Plain))
        {
            phase = Phase.Manual;
            until = now.AddSeconds(60);
        }
        if (Manual)
        {
            if (frame.Unselected && !frame.Busy) sawManualPicker = frame.PickerOpen;
            if (!selected || !sawManualPicker) return GearAction.Manual;
        }
        else if (!frame.Plain) return GearAction.Stop;
        if (frame.Busy) return GearAction.Wait;
        if (phase == Phase.Start && frame.Unselected)
        {
            phase = Phase.Opening;
            return GearAction.Open;
        }
        if (phase == Phase.Opening)
        {
            if (!frame.PickerOpen || !frame.Unselected) return GearAction.Wait;
            phase = Phase.Submitted;
            return GearAction.Select;
        }
        if (!selected) return GearAction.Wait;
        phase = Phase.Confirmed;
        return GearAction.Ready;
    }
}
