using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>What a plan's time went on.</summary>
internal enum PlanPart : byte
{
    /// <summary>Waiting for map tiles or the flight map to be built.</summary>
    Tiles,
    /// <summary>Searching walks.</summary>
    Ground,
    /// <summary>Searching flights.</summary>
    Flight,
    /// <summary>Checking where a flight comes down and the walk from there, with every search that takes.</summary>
    Landing,
}

/// <summary>
/// Where the time of one plan went, for the debug log: each moment is counted once. A wait for the map counts as tiles wherever it
/// happened, and a search made for a landing as the landing check. The searches run on several threads one after the other; one given up
/// on for time may still be counting beside the next. One per plan.
/// </summary>
/// <param name="clock">The seconds since the plan began (tests give their own).</param>
internal sealed class PlanTimes(Func<double>? clock = null)
{
    private sealed class Span(PlanTimes times, PlanPart part, Span? outer) : IDisposable
    {
        public readonly PlanPart Part = part;
        public double Waited;
        private readonly double from = times.clock();
        private bool over;

        public void Dispose()
        {
            if (over) return;
            over = true;
            times.current.Value = outer;
            lock (times.parts) times.Add(Part, times.clock() - from - Waited);
        }
    }

    private readonly Func<double> clock = clock ?? Since(Stopwatch.StartNew());
    // Follows the plan's own calls onto whichever thread they go on.
    private readonly AsyncLocal<Span?> current = new();
    private readonly Dictionary<PlanPart, double> parts = [];
    private double landingTiles;
    private double? total;

    private static Func<double> Since(Stopwatch watch) => () => watch.Elapsed.TotalSeconds;

    /// <summary>A search or the landing check begins; it ends when the answer is disposed. Null within the landing check, which counts what it asks as its own.</summary>
    public IDisposable? Begin(PlanPart part)
        => current.Value is { Part: PlanPart.Landing } ? null : current.Value = new Span(this, part, current.Value);

    /// <summary>The plan waited this long for the map (seconds).</summary>
    public void Waited(double seconds)
    {
        lock (parts)
        {
            Add(PlanPart.Tiles, seconds);
            if (current.Value is not { } within) return;
            within.Waited += seconds;
            if (within.Part == PlanPart.Landing) landingTiles += seconds;
        }
    }

    /// <summary>The plan is made: its whole time ends here.</summary>
    public void End() => total ??= clock();

    private void Add(PlanPart part, double seconds) => parts[part] = parts.GetValueOrDefault(part) + Math.Max(0, seconds);

    /// <summary>
    /// The debug log's line, in seconds: the whole plan and its parts. The rest is choosing and shaping the way. The tiles waited for
    /// within the landing check are said beside it, being the part a landing chosen elsewhere would save.
    /// </summary>
    public string Line
    {
        get
        {
            lock (parts)
            {
                var all = total ?? clock();
                double tiles = parts.GetValueOrDefault(PlanPart.Tiles), ground = parts.GetValueOrDefault(PlanPart.Ground),
                    flight = parts.GetValueOrDefault(PlanPart.Flight), landing = parts.GetValueOrDefault(PlanPart.Landing);
                return string.Create(CultureInfo.InvariantCulture,
                    $"plan time {all:0.00} s: tiles {tiles:0.00} ({landingTiles:0.00} of it for the landing check), ground {ground:0.00}, flight {flight:0.00}, landing check {landing:0.00}, the rest {Math.Max(0, all - tiles - ground - flight - landing):0.00}");
            }
        }
    }
}
