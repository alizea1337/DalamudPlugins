namespace Provenance.Core.Logic.Gathering;

/// <summary>How the gatherer ranks the nodes it could go to next (lower first). Pure, so it is tested without the game.</summary>
public static class NodeChoice
{
    /// <summary>
    /// Timed nodes first (short windows), then a node in view (the nearer the better), then this zone, then the cheapest
    /// teleport. On a tie the node of the job the character already is wins: changing gearset takes a moment for nothing.
    /// </summary>
    /// <param name="teleportCost">Gil to teleport there (0 in this zone).</param>
    /// <param name="inView">Yalms to the node when it is in view in this zone, else null.</param>
    /// <param name="sameJob">The node is gathered by the job the character is now.</param>
    public static long Score(bool timed, int teleportCost, float? inView, bool sameJob)
    {
        long score = (timed ? 0 : 1_000_000) + teleportCost;
        if (inView is { } yalms) score -= 100_000 - (int)yalms; // timed nodes still come first
        // Doubled so the job only ever breaks a tie: one gil of teleport cost still counts for more.
        return score * 2 + (sameJob ? 0 : 1);
    }
}
