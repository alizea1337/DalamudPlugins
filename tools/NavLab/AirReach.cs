using System.Numerics;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Air;
using Provenance.Core.Logic.Nav.Maps;

namespace NavLab;

/// <summary>
/// Whether a place's ground can be got to by air from where a player starts in the zone, proven the flight map's way:
/// a flight from the air over a start to free space near the ground, through nothing solid and kept a yalm from it by
/// the proof's own reading of the zone's triangles, and a clear straight way down from that free space onto the ground.
/// </summary>
public sealed class AirReach
{
    private readonly AirMap map;
    private readonly AirProof proof;
    private readonly List<Vector3> starts = new();

    private AirReach(AirMap map, AirProof proof)
    {
        this.map = map;
        this.proof = proof;
    }

    /// <summary>How long building the flight map and sorting the proof's triangles took.</summary>
    public TimeSpan BuildTime { get; private set; }

    /// <summary>The starts that have free air over them.</summary>
    public int Starts => starts.Count;

    /// <summary>
    /// For a zone with a flight map (as the plugin decides: <see cref="FlightRule.HasFlightMap"/>), the whole map built
    /// with the standard settings and the starts lifted into the air over them; null for a zone without one.
    /// </summary>
    public static AirReach? For(Bench bench, ZoneInfo zone, ZoneScene scene, IEnumerable<Vector3> groundStarts)
    {
        var row = bench.Game.GetExcelSheet<TerritoryType>()!.GetRow(zone.Territory);
        if (!FlightRule.HasFlightMap(zone.Use, row.AetherCurrentCompFlgSet.RowId)) return null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var map = AirMapBuilder.Build(scene, new AirSettings(), out _);
        map.Prepare();
        var reach = new AirReach(map, new AirProof(scene));
        foreach (var g in groundStarts)
            if (map.Snap(g + new Vector3(0, 1, 0), AirMode.Fly, out var free) && !reach.starts.Any(s => Vector3.Distance(s, free) < 1)) reach.starts.Add(free);
        reach.BuildTime = clock.Elapsed;
        return reach;
    }

    /// <summary>
    /// A few words on how the ground at <paramref name="ground"/> is reached by air, or null when it is not; with
    /// <paramref name="mayDive"/>, also by diving into water one can dive into (said so in the words).
    /// </summary>
    public string? Reach(Vector3 ground, bool mayDive = false) => Reach(ground, mayDive, out _);

    /// <param name="whyNot">When null is returned: how far the best try got (no free space near, no clear way down,
    /// no route, or a route the proof calls unsafe).</param>
    public string? Reach(Vector3 ground, bool mayDive, out string whyNot)
    {
        var best = starts.Count == 0 ? "no free air over any start" : "no free space within reach of the ground in a start's region";
        var rank = 0;
        void Note(int level, string why)
        {
            if (level <= rank) return;
            (rank, best) = (level, why);
        }
        foreach (var mode in mayDive ? new[] { AirMode.Fly, AirMode.Either } : new[] { AirMode.Fly })
            foreach (var start in starts)
            {
                if (!map.Snap(ground + new Vector3(0, 1, 0), mode, start, out var free)) continue;
                // Down onto the ground: nothing solid and no water one can't dive into between the free space and half a
                // yalm over the ground (a flight enters no water at all).
                var down = proof.Check(new[] { free, ground + new Vector3(0, 0.5f, 0) }, reach: 0.01f);
                if (down.Crossings != 0 || down.WaterCrossings != 0 || (mode == AirMode.Fly && down.DiveEntries != 0))
                {
                    Note(1, $"the free space nearest the ground, {Text.Show(free)} ({mode.ToString().ToLowerInvariant()}), has no clear way down to it");
                    continue;
                }
                var path = map.Find(start, free, mode);
                if (!path.Complete)
                {
                    Note(2, $"no {mode.ToString().ToLowerInvariant()} route to {Text.Show(free)} ({path.Reason})");
                    continue;
                }
                var points = path.Points.Select(p => p.Position).ToList();
                var check = proof.Check(points);
                if (!check.Safe(1, mode))
                {
                    Note(3, $"the {mode.ToString().ToLowerInvariant()} route to {Text.Show(free)} is not safe by the proof ({check.Crossings} crossings, {check.WaterCrossings} into water one can't dive into, {check.UnderGround} under ground, {check.UnderTerrain} under terrain, nearest {check.Clearance:0.00})");
                    continue;
                }
                whyNot = "";
                var dived = mode == AirMode.Either && (check.DiveEntries > 0 || down.DiveEntries > 0);
                return $"{(dived ? "diving" : "by air")} from {Text.Show(start)} in {path.Length:0} yalms ({points.Count} corners), down from {Text.Show(free)}";
            }
        whyNot = best;
        return null;
    }
}
