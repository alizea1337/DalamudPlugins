namespace Tenpai.Logic;

/// <summary>The tile on offer: the one discard that is new in the rivers, read between two looks at them.</summary>
internal sealed class Rivers
{
    // How long a new discard counts as on offer while the game shows no call list for it.
    private const long Fresh = 3000;
    private int[][]? previous;
    private int offered = -1;
    private long at;

    /// <summary>
    /// The kind on offer, or -1. While the game asks what to do with it (<paramref name="asking"/>: its call list is open) it
    /// stays on offer: the look-ahead may think for longer than a discard counts as new, and a tile forgotten meanwhile
    /// would turn a planned call into a pass.
    /// </summary>
    public int Update(int[][] current, long now, bool asking)
    {
        if (previous != null)
        {
            int changes = 0;
            for (int i = 0; i < current.Length; i++)
            {
                var old = previous[i];
                var next = current[i].AsSpan();
                if (next.SequenceEqual(old)) continue;
                changes++;
                offered = changes == 1 && i != 0 && next.Length == old.Length + 1 && next.StartsWith(old)
                    ? next[^1] : -1;
                at = now;
            }
        }
        previous = current;
        if (now - at > Fresh) return -1;
        if (asking) at = now;
        return offered;
    }
}
