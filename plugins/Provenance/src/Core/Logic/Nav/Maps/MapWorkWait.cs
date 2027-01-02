namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// Whether the work on a zone's map has lasted long enough to be told. Within a zone the map is read again whenever a door or the like
/// has switched, often in under a tenth of a second: the loading card would flash up unread, and the server bar's entry blink.
/// One for each place that shows it, asked every frame.
/// </summary>
public sealed class MapWorkWait
{
    /// <summary>Work shorter than this (seconds) isn't shown.</summary>
    public const double Patience = 0.5;

    private uint territory;
    private double? since;

    /// <summary>The zone's map has been worked on without a break for <see cref="Patience"/>. <paramref name="now"/>: seconds on any steady clock.</summary>
    public bool Lasted(MapProgress progress, double now)
    {
        if (!Working(progress))
        {
            since = null;
            return false;
        }
        if (since is not { } began || territory != progress.Territory)
        {
            territory = progress.Territory;
            since = now;
            return false;
        }
        return now - began >= Patience;
    }

    /// <summary>The entry that says <paramref name="readyTerritory"/>'s map is ready stays through short work on the same zone.</summary>
    public bool KeepsReady(uint readyTerritory, MapProgress progress, double now)
        => !Lasted(progress, now) && Working(progress) && progress.Territory == readyTerritory;

    private static bool Working(MapProgress progress) => progress.Shown is MapPhase.Reading or MapPhase.Building;
}
