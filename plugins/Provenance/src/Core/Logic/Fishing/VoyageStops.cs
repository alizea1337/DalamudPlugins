namespace Provenance.Core.Logic.Fishing;

/// <summary>
/// An ocean fishing stop's facts from the game's sheets, shared by the fish timer and the Ocean module: its time of day
/// (IKDRoute.Time → IKDTimeDefine.TimeOfDay) and which of its two holes is fished (IKDRoute.Spot → IKDSpot). Pure.
/// </summary>
public static class VoyageStops
{
    /// <summary>IKDTimeDefine.TimeOfDay: 1 night, 2 day, 3 sunset; anything else (or no row) is <see cref="VoyageTime.Unknown"/>.</summary>
    public static VoyageTime TimeOfDay(byte? timeOfDay) => timeOfDay switch
    {
        1 => VoyageTime.Night, 2 => VoyageTime.Day, 3 => VoyageTime.Sunset, _ => VoyageTime.Unknown,
    };

    /// <summary>The hole fished at a stop: IKDSpot.SpotSub during the spectral current, else SpotMain.</summary>
    public static uint Hole(uint main, uint sub, bool spectral) => spectral ? sub : main;
}
