using System;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic.Data;

/// <summary>
/// The gathering points of every stellar mission area and the fishers' spots, from the shipped cosmicroutes.json (built
/// offline by <c>tools/CosmicRoutes</c>; the game keeps them in zone layout files the plugin doesn't read in game).
/// Looked up by an objective's map marker row (<see cref="CosmicMission.MapMarker"/>).
/// </summary>
internal static class CosmicRoutes
{
    private const string Resource = "Provenance.Resources.cosmicroutes.json";
    private static readonly Lazy<CosmicRouteTable> All = new(Load);

    public static CosmicRouteTable Table => All.Value;

    /// <summary>The gathering points of a mission's area, or null when the table has none (search the area then).</summary>
    public static CosmicRoute? For(CosmicMission mission) => mission.MapMarker == 0 ? null : Table.Route(mission.MapMarker);

    private static CosmicRouteTable Load()
    {
        try
        {
            using var stream = typeof(CosmicRoutes).Assembly.GetManifestResourceStream(Resource);
            if (stream == null)
            {
                Services.Log.Warning("cosmicroutes.json is missing from the plugin; gathering missions search their area for gathering points");
                return CosmicRouteTable.Empty;
            }
            return CosmicRouteTable.Parse(stream);
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "Couldn't read cosmicroutes.json");
            return CosmicRouteTable.Empty;
        }
    }
}
