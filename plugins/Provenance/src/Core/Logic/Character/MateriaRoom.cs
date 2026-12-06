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
    /// Between two crafts, before the crafter leaves the crafting log for an extraction: only when it would extract at all
    /// (so a wait for bag space never takes it out of the log). A Cosmic Exploration mission runs on its own clock and
    /// window, so its crafts are never interrupted for materia.
    /// </summary>
    /// <param name="enabled">"Extract materia" is on and the extraction quest is done.</param>
    public (MateriaStep Step, string? Note) BeforeCraft(bool enabled, bool cosmicMission, int pieces, int freeSlots, int minFreeSlots,
        bool sameRecipe = false)
        => enabled && !cosmicMission && pieces >= (sameRecipe ? SameRecipeMinimum : 1) ? Next(pieces, freeSlots, minFreeSlots) : (MateriaStep.Nothing, null);

    /// <summary>
    /// Between two crafts of one recipe the crafting log is closed and opened again only for this many pieces at 100%: a
    /// piece or two wait for the next recipe (or the end of the crafting), which leaves the log anyway.
    /// </summary>
    public const int SameRecipeMinimum = 3;

    /// <param name="pieces">Equipped pieces at 100% spiritbond.</param>
    /// <param name="freeSlots">Free slots in the bags now.</param>
    /// <param name="minFreeSlots">The run stops at this many free slots (Settings).</param>
    /// <returns>What to do, and the run-log line about pieces left waiting (said once until the bags had room again).</returns>
    public (MateriaStep Step, string? Note) Next(int pieces, int freeSlots, int minFreeSlots)
    {
        if (pieces <= 0)
        {
            noted = false;
            return (MateriaStep.Nothing, null);
        }
        if (freeSlots - 1 > minFreeSlots)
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
