using System;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// The travel-time table shipped in the plugin (<see cref="TravelTimeTable"/>), read the first time a teleport choice needs it and kept:
/// its list of zones once, each zone's times when that zone is first asked for, all on the thread pool (never on the frame). A table that
/// can't be read, or a zone it doesn't have, gives no times (a damaged one logged): the straight line stands in.
/// </summary>
internal static class ShippedTravelTimes
{
    private static readonly Lazy<Task<TravelTimeTable?>> table = new(() => Task.Run(Read));

    /// <summary>The table's times from the aetherytes of <paramref name="zone"/> to <paramref name="goal"/> (null: none for the zone).</summary>
    public static Task<Func<TeleportOption, TravelTime?>?> To(uint zone, Vector3 goal, bool mayFly)
        => Task.Run(async () =>
        {
            if (await table.Value.ConfigureAwait(false) is not { } shipped) return null;
            try
            {
                return shipped.Zone(zone) is { } times ? TravelTimeTable.TimesTo(times, goal, mayFly) : null;
            }
            catch (InvalidDataException e)
            {
                Services.Log.Warning(e, "The travel-time table's zone {Zone} couldn't be read; teleports there are chosen by the straight line", zone);
                return null;
            }
        });

    private static TravelTimeTable? Read()
    {
        try
        {
            using var stream = typeof(ShippedTravelTimes).Assembly.GetManifestResourceStream("Provenance.Resources." + TravelTimeTable.FileName)
                               ?? throw new InvalidDataException(TravelTimeTable.FileName + " isn't in the plugin");
            return TravelTimeTable.Read(stream);
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "The travel-time table couldn't be read; teleports are chosen by the zone's saved map or the straight line");
            return null;
        }
    }
}
