namespace Provenance.Modules.Orders.Logic;

internal static class OrderSpace
{
    // Room for an NQ and an HQ stack, plus one empty slot above the player's stop.
    public static bool NearLimit(int free, int reserve) => free - reserve is > 0 and <= 3;
}
