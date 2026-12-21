using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Ocean.Logic;

/// <summary>One route's voyages in the period and their average score (null when none was read).</summary>
public sealed record VoyageRouteStat(uint Route, int Voyages, double? AveragePoints);

/// <summary>
/// The voyages of a period. Every figure is taken over the voyages that read it and is null when none did: a voyage
/// whose result couldn't be read counts as a voyage but stays out of the average and the best.
/// </summary>
/// <param name="SpectralRate">The share of watched stops that had a spectral current, 0 to 1.</param>
/// <param name="ByProvenance">Voyages Provenance fished at one stop at least.</param>
public sealed record VoyageSummary(int Voyages, double? AveragePoints, uint? BestPoints, double? CatchesPerVoyage, double? SpectralRate,
    int ByProvenance, IReadOnlyList<VoyageRouteStat> Routes);

/// <summary>A recent voyage and its score against the period's average (null when either is unknown).</summary>
public sealed record VoyageComparison(VoyageRecord Voyage, double? Difference);

/// <summary>The Statistics card's sums. Pure.</summary>
public static class VoyageStats
{
    public const int RecentCount = 10;
    private const long Day = 86_400;

    /// <summary>The voyages that finished within the last <paramref name="days"/> days (0: all of them).</summary>
    public static IReadOnlyList<VoyageRecord> Within(IEnumerable<VoyageRecord> voyages, long now, int days)
        => voyages.Where(v => days <= 0 || v.At >= now - days * Day).OrderBy(v => v.At).ToArray();

    public static VoyageSummary Summarise(IEnumerable<VoyageRecord> voyages, long now, int days)
    {
        var shown = Within(voyages, now, days);
        var points = shown.Where(v => v.Points != null).Select(v => v.Points!.Value).ToArray();
        var caught = shown.Where(v => v.Caught != null).Select(v => (double)v.Caught!.Value).ToArray();
        var stops = shown.Where(v => v.Currents != null).SelectMany(v => v.Currents!).ToArray();
        var routes = shown.GroupBy(v => v.Route)
            .Select(g => new VoyageRouteStat(g.Key, g.Count(), Average(g.Where(v => v.Points != null).Select(v => (double)v.Points!.Value))))
            .OrderByDescending(r => r.Voyages).ThenByDescending(r => r.AveragePoints ?? -1).ThenBy(r => r.Route).ToArray();
        return new VoyageSummary(shown.Count, Average(points.Select(p => (double)p)), points.Length > 0 ? points.Max() : null,
            Average(caught), stops.Length > 0 ? (double)stops.Count(c => c > 0) / stops.Length : null,
            shown.Count(v => v.Played is VoyagePlayer.Provenance or VoyagePlayer.Both), routes);
    }

    /// <summary>The newest <see cref="RecentCount"/> voyages, newest first, each against <paramref name="average"/>.</summary>
    public static IReadOnlyList<VoyageComparison> Recent(IEnumerable<VoyageRecord> voyages, double? average)
        => voyages.OrderByDescending(v => v.At).Take(RecentCount)
            .Select(v => new VoyageComparison(v, v.Points is { } p && average is { } a ? p - a : null)).ToArray();

    private static double? Average(IEnumerable<double> values)
    {
        var list = values.ToArray();
        return list.Length > 0 ? list.Average() : null;
    }
}
