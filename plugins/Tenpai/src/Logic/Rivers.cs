namespace Tenpai.Logic;

internal sealed class Rivers
{
    private int[][]? previous;
    private int offered = -1;
    private long at;

    public int Update(int[][] current, long now)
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
        return now - at <= 3000 ? offered : -1;
    }
}
