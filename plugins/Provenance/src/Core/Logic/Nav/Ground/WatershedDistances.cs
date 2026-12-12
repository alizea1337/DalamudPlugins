using DotRecast.Recast;
using static DotRecast.Recast.RcRecast;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>One worker's watershed distance buffers. The compact field is consumed before that worker builds its next tile.</summary>
internal sealed class WatershedDistances
{
    private int[] raw = [];
    private int[] blurred = [];

    public void Build(RcCompactHeightfield field)
    {
        if (raw.Length < field.spanCount)
        {
            raw = new int[field.spanCount];
            blurred = new int[field.spanCount];
        }
        field.maxDistance = RcRegions.CalculateDistanceField(field, raw);
        for (var z = 0; z < field.height; z++)
            for (var x = 0; x < field.width; x++)
            {
                var cell = field.cells[x + z * field.width];
                for (var i = cell.index; i < cell.index + cell.count; i++)
                    blurred[i] = Blur(field, x, z, i);
            }
        field.dist = blurred;
    }

    // Adapted from DotRecast's RcRegions.BoxBlur. Its watershed always uses a distance threshold of two.
    private int Blur(RcCompactHeightfield field, int x, int z, int span)
    {
        var centre = raw[span];
        if (centre <= 2) return centre;
        var sum = centre;
        for (var dir = 0; dir < 4; dir++)
        {
            var edge = GetCon(field.spans[span], dir);
            if (edge == RC_NOT_CONNECTED)
            {
                sum += 2 * centre;
                continue;
            }
            var nx = x + GetDirOffsetX(dir);
            var nz = z + GetDirOffsetY(dir);
            var neighbour = field.cells[nx + nz * field.width].index + edge;
            var turn = (dir + 1) & 3;
            var diagonal = GetCon(field.spans[neighbour], turn);
            sum += raw[neighbour];
            sum += diagonal == RC_NOT_CONNECTED ? centre
                : raw[field.cells[nx + GetDirOffsetX(turn) + (nz + GetDirOffsetY(turn)) * field.width].index + diagonal];
        }
        return (sum + 5) / 9;
    }
}
