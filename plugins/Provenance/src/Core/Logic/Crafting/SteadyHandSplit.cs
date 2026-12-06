using System;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// How a Cosmic Exploration mission's Stellar Steady Hand charges are shared over the crafts of its final item while they're
/// crafted: each craft plans with the charges left over the crafts left, rounded up, so the first crafts take the odd
/// charges and none is left unused (a craft that used fewer leaves them to the next). Pure.
/// </summary>
public static class SteadyHandSplit
{
    /// <param name="chargesLeft">Charges the mission still lends.</param>
    /// <param name="craftsLeft">Crafts of the final item still to make, this one included.</param>
    public static int ForCraft(int chargesLeft, int craftsLeft)
    {
        var left = Math.Max(0, chargesLeft);
        return craftsLeft <= 1 ? left : (left + craftsLeft - 1) / craftsLeft;
    }
}
