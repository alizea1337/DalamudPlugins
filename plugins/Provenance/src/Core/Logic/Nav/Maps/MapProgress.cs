using System;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>Where the map of the zone the character is in stands.</summary>
public enum MapPhase : byte
{
    /// <summary>Provenance's own navigation is switched off: nothing is built.</summary>
    Off,
    /// <summary>The zone is still loading (or the character isn't in one).</summary>
    Waiting,
    /// <summary>The zone's collision files are being read.</summary>
    Reading,
    /// <summary>Tiles are being built or taken from the saved map.</summary>
    Building,
    /// <summary>The whole zone is mapped.</summary>
    Ready,
    /// <summary>This zone isn't mapped (nothing to walk on, or a kind of place navigation doesn't cover).</summary>
    NotMapped,
    /// <summary>Reading or building went wrong; the log says why.</summary>
    Failed,
}

/// <summary>Where the zone's flight map stands.</summary>
public enum FlightState : byte
{
    /// <summary>Nobody flies here: no flight map is made.</summary>
    NotHere,
    /// <summary>Made after the tiles round the character.</summary>
    Waiting,
    Building,
    Ready,
    Failed,
}

/// <summary>
/// How far the zone's map has got: the ground tiles done of all of them, and the flight map. The flight map counts
/// as a quarter of the tiles on top (one build of a second or three against tiles of a few milliseconds each on
/// several threads); 100% is only said once the map is ready.
/// </summary>
public readonly record struct MapProgress(uint Territory, MapPhase Phase, int TilesDone, int TilesTotal, FlightState Flight)
{
    /// <summary>Nothing is built: the maps aren't switched on (before the first frame, or in the lab tool).</summary>
    public static MapProgress Off => new(0, MapPhase.Off, 0, 0, FlightState.NotHere);

    /// <summary>
    /// The phase as the player is told it: with all its ground there and its flight map flown on, a zone is ready for them, though the flight
    /// map's small columns are still being made. What is saved, and what needs the whole map, goes by <see cref="Phase"/>.
    /// </summary>
    public MapPhase Shown => Phase == MapPhase.Building && TilesTotal > 0 && TilesDone >= TilesTotal && Flight == FlightState.Ready
        ? MapPhase.Ready
        : Phase;

    /// <summary>0 to 100.</summary>
    public int Percent
    {
        get
        {
            if (Shown == MapPhase.Ready) return 100;
            if (Phase != MapPhase.Building || TilesTotal <= 0) return 0;
            var flight = Flight is FlightState.NotHere or FlightState.Failed ? 0 : Math.Max(1, TilesTotal / 4);
            long done = Math.Clamp(TilesDone, 0, TilesTotal) + (Flight == FlightState.Ready ? flight : 0);
            long total = TilesTotal + flight;
            return (int)Math.Min(99, done * 100 / total);
        }
    }

    /// <summary>The stage shown at the top of the screen, only while this zone's map is being made.</summary>
    public string? LoadingLabel => Territory == 0 ? null : Shown switch
    {
        MapPhase.Reading => L("Loading assets…"),
        MapPhase.Building when Flight == FlightState.Building => L("Building flight map…"),
        MapPhase.Building when TilesTotal > 0 && TilesDone >= TilesTotal => L("Finishing map…"),
        MapPhase.Building => L("Building meshes…"),
        _ => null,
    };

    /// <summary>The server bar only offers its shortcut when this zone's map is ready.</summary>
    public string? ServerBarText => Territory != 0 && Shown == MapPhase.Ready ? BarText : null;

    /// <summary>The compact status on the Run page, including progress while building.</summary>
    public string BarText => Shown switch
    {
        MapPhase.Ready => L("Map: Ready"),
        MapPhase.Waiting or MapPhase.Reading or MapPhase.Building => L($"Map: {Percent}%"),
        _ => L("Map: —"),
    };

    /// <summary>The state in a word or three for the Navigation page's chip and the start of <see cref="Words"/>.</summary>
    public string State => Shown switch
    {
        MapPhase.Off => L("Off"),
        MapPhase.Waiting => L("Waiting for the zone to load"),
        MapPhase.Reading => L("Reading the zone"),
        MapPhase.Building => L("Building"),
        MapPhase.Ready => L("Ready"),
        MapPhase.NotMapped => L("Not mapped"),
        _ => L("Couldn't be mapped"),
    };

    /// <summary>This zone's state in full: the server bar's tooltip, the bug report.</summary>
    public string Words => Shown switch
    {
        MapPhase.Building => $"{State}, {Percent}%" + (Flight == FlightState.NotHere ? L("; no flight here") : ""),
        MapPhase.Ready => Flight switch
        {
            FlightState.NotHere => L($"{State}; no flight here"),
            FlightState.Failed => L($"{State} on the ground; the flight map failed"),
            _ => State,
        },
        _ => State,
    };
}
