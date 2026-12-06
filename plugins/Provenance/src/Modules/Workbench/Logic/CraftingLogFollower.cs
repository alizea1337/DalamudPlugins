namespace Provenance.Modules.Workbench.Logic;

/// <summary>
/// Which recipe the Crafter page takes from the game's crafting log: the one the player picks. While a run crafts, its
/// crafter selects recipes itself (parts, an order's recipes), and a run that ends on a failure can leave the log on one
/// of them; so nothing is taken while a run is under way, and what the log shows when it ends is only noted, not taken.
/// A later pick of another recipe is taken again. Pure.
/// </summary>
public sealed class CraftingLogFollower
{
    private uint seen;
    private bool wasBusy;

    /// <param name="open">The recipe selected in the open crafting log, 0 when it's closed or nothing is selected.</param>
    /// <param name="busy">An activity is under way.</param>
    /// <returns>The recipe to take now, or null.</returns>
    public uint? Look(uint open, bool busy)
    {
        if (busy)
        {
            wasBusy = true;
            if (open != 0) seen = open;
            return null;
        }
        if (wasBusy)
        {
            // What the run left the log on: noted as seen, so only a change from it counts as the player's pick.
            wasBusy = false;
            if (open != 0) seen = open;
            return null;
        }
        if (open == 0 || open == seen) return null;
        seen = open;
        return open;
    }
}
