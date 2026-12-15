namespace Provenance.Modules.Levequests.Logic;

/// <summary>
/// The ten-level bands of the band mode: a leve's level falls into exactly one band, its lower end included and its
/// upper end left out (1–9, 10–19 … 90–99), shown as "50–60" the way the owner named them. From 50 on, a band is one
/// expansion's counter.
/// </summary>
internal static class LeveBands
{
    /// <summary>The band a leve of this level belongs to, by its lowest level (1 for levels below 10).</summary>
    public static int BandOf(int level) => level < 10 ? 1 : level / 10 * 10;

    /// <summary>How a band is shown: "1–10", "50–60".</summary>
    public static string Label(int band) => $"{band}–{(band == 1 ? 10 : band + 10)}";
}
