using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Character;

/// <summary>What materia extraction does about the bags right now.</summary>
public enum MateriaStep
{
    /// <summary>No equipped piece is at 100% spiritbond.</summary>
    Nothing,
    /// <summary>Extract the next piece.</summary>
    Extract,
    /// <summary>The bags have no room to spare: the pieces wait (the run goes on with them at 100%).</summary>
    WaitForRoom,
}

/// <summary>
/// Materia extraction never fills the bags down to the run's free-slot limit: the run would stop on its own limit halfway
/// through, with the rest of the gear still at 100%. Which materia comes out is random, so whether it joins a stack in the
/// bags can't be known beforehand: each piece counts as one new slot, and the free slots are read again before the next one
/// (materia that did stack took none, and extraction goes on). Asked before every piece.
/// </summary>
public sealed class MateriaRoom
{
    private bool noted;

    /// <summary>
    /// Keep uninterrupted repeats together. Check the equipped gear when changing recipes or pausing for materials.
    /// Cosmic Exploration missions run on their own clock and are never interrupted for materia.
    /// </summary>
    /// <param name="enabled">"Extract materia" is on and the extraction quest is done.</param>
    /// <param name="last">The last successful craft, including across adjacent HQ and ordinary jobs.</param>
    /// <param name="next">The next craft, or null when crafting ends.</param>
    /// <param name="incomingGear">The log already closed for a gathering window or a change of crafting job.</param>
    public (MateriaStep Step, string? Note) BeforeCraft(bool enabled, (uint Id, bool Cosmic) last, (uint Id, bool Cosmic)? next,
        int pieces, int freeSlots, int minFreeSlots, bool incomingGear = false, int spokenFor = 0)
    {
        if (!enabled || last.Cosmic || next?.Cosmic == true || !incomingGear && last.Id == next?.Id) return (MateriaStep.Nothing, null);
        return Next(pieces, freeSlots, minFreeSlots, spokenFor);
    }

    /// <param name="pieces">Equipped pieces at 100% spiritbond.</param>
    /// <param name="freeSlots">Free slots in the bags now.</param>
    /// <param name="minFreeSlots">The run stops at this many free slots (Settings).</param>
    /// <param name="spokenFor">Slots the run was planned to fill with what is still to come.</param>
    /// <returns>What to do, and the run-log line about pieces left waiting (said once until the bags had room again).</returns>
    public (MateriaStep Step, string? Note) Next(int pieces, int freeSlots, int minFreeSlots, int spokenFor = 0)
    {
        if (pieces <= 0)
        {
            noted = false;
            return (MateriaStep.Nothing, null);
        }
        if (freeSlots - 1 - spokenFor > minFreeSlots)
        {
            noted = false;
            return (MateriaStep.Extract, null);
        }
        if (noted) return (MateriaStep.WaitForRoom, null);
        noted = true;
        return (MateriaStep.WaitForRoom, pieces == 1
            ? L($"Materia from {pieces} piece of gear waits for bag space.")
            : L($"Materia from {pieces} pieces of gear waits for bag space."));
    }
}
