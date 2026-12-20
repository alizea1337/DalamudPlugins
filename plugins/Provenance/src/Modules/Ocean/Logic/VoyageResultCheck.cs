namespace Provenance.Modules.Ocean.Logic;

/// <summary>One read of a voyage's personal result: from the ship's director or from the result window's agent.</summary>
public readonly record struct VoyageResultRead(uint Points, uint Experience, int PurpleScrips, int OrangeScrips);

public enum VoyageResultSource { None, Director, Window }

/// <summary>
/// Whether a voyage result read from game memory can be shown. The director's status turns Finished a moment before the
/// game fills its result, so the first frames can hold anything (0.52.1 printed 805,909,363 points). A value that can't
/// be a voyage reward is never shown: the run waits for a trusted read and otherwise says the rewards were unavailable.
/// </summary>
public static class VoyageResultCheck
{
    /// <summary>The results table keeps each player's score in 16 bits.</summary>
    public const uint MaxPoints = ushort.MaxValue;
    /// <summary>Far above what one voyage pays at any level.</summary>
    public const uint MaxExperience = 20_000_000;
    /// <summary>Scrips are capped at 4,000 held, so no voyage pays more.</summary>
    public const int MaxScrips = 4_000;

    public static bool Trusted(VoyageResultRead read) => read.Points <= MaxPoints && read.Experience <= MaxExperience
        && read.PurpleScrips is >= 0 and <= MaxScrips && read.OrangeScrips is >= 0 and <= MaxScrips;

    /// <summary>Filled in and trusted: a voyage always pays points or experience.</summary>
    public static bool Usable(VoyageResultRead read) => Trusted(read) && (read.Points > 0 || read.Experience > 0);

    /// <summary>
    /// The result window (what the player sees) when it is up, filled in and trusted, else the director's when it is trusted,
    /// scores points and agrees with the player's own row of the results table (<paramref name="table"/>: its rows, the
    /// player's row, that row's points), else neither. A voyage paying neither points nor experience is reported unavailable
    /// rather than risk a window that is up before its values are.
    /// </summary>
    public static VoyageResultSource Choose(VoyageResultRead director, VoyageResultRead? window,
        (int Rows, int Own, uint Points) table = default)
        => window is { } shown && Usable(shown) ? VoyageResultSource.Window
            : Trusted(director) && director.Points > 0 && table.Rows > 0 && table.Own < table.Rows && director.Points == table.Points
                ? VoyageResultSource.Director : VoyageResultSource.None;

    /// <summary>The score shown during the voyage: 0 when the read can't be a score.</summary>
    public static uint LivePoints(uint raw) => raw <= MaxPoints ? raw : 0;
}

/// <summary>
/// A chosen result is used only once the same source has given the same values for <see cref="Hold"/>, so a result read
/// while the game is still writing it isn't taken. (Leftover memory can hold still: the range and table checks in
/// <see cref="VoyageResultCheck.Choose"/> guard against that.)
/// </summary>
public sealed class VoyageResultSettle
{
    public const double Hold = 1.0;
    private (VoyageResultSource Source, VoyageResultRead Read)? seen;
    private double since;

    /// <summary>Feed every read; true once this one has held unchanged for <see cref="Hold"/> seconds.</summary>
    public bool Observe(VoyageResultSource source, VoyageResultRead read, double nowSeconds)
    {
        if (source == VoyageResultSource.None) { seen = null; return false; }
        if (seen != (source, read)) { seen = (source, read); since = nowSeconds; }
        return nowSeconds - since >= Hold;
    }

    public void Reset() => seen = null;
}
