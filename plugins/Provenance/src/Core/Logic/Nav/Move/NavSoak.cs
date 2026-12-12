using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>One finished run of <c>/prov nav soak</c>: how it went, how long it took, what went wrong on the way, where it ended.</summary>
/// <param name="Offset">How far from the goal the character ended (yalms); null when not read.</param>
/// <param name="Note">The failure's own text, for the log (it may hold positions, so it isn't grouped).</param>
public sealed record SoakRun(int Number, bool Success, double Seconds, IReadOnlyList<string> Causes, float? Offset, int? Seed, string? Note);

/// <summary>The arguments of <c>/prov nav soak</c>: <c>&lt;n&gt; &lt;x y z&gt; &lt;x y z&gt;</c> or <c>&lt;n&gt; here &lt;x y z&gt;</c>, with <c>--keep-going</c> anywhere.</summary>
/// <param name="From">The start point; null: where the character stands when the command is typed.</param>
public sealed record SoakArgs(int Runs, Vector3? From, Vector3 To, bool KeepGoing)
{
    public const int MaxRuns = 50;

    public static readonly string Usage = "/prov nav soak <n> <x y z> <x y z> [--keep-going] or /prov nav soak <n> here <x y z>: repeats a trip between the two points "
        + "(odd runs go to the second point, even runs back to the first; the character first walks to the first point if it isn't near it) "
        + $"and logs each run and a summary. At most {MaxRuns} runs; stops at the first failure unless --keep-going; stops on any move of yours, combat or /prov stop.";

    public static (SoakArgs? Args, string? Error) Parse(IReadOnlyList<string> words)
    {
        var keep = words.Contains("--keep-going");
        var rest = words.Where(w => w != "--keep-going").ToList();
        if (rest.Any(w => w.StartsWith("--", StringComparison.Ordinal))) return (null, Usage);
        if (rest.Count == 0 || !int.TryParse(rest[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1) return (null, Usage);
        n = Math.Min(n, MaxRuns);
        Vector3? from = null;
        int at;
        if (rest.Count > 1 && rest[1] == "here") at = 2;
        else
        {
            if (Point(rest, 1) is not { } first) return (null, Usage);
            from = first;
            at = 4;
        }
        if (rest.Count != at + 3 || Point(rest, at) is not { } to) return (null, Usage);
        return (new SoakArgs(n, from, to, keep), null);
    }

    private static Vector3? Point(List<string> words, int at)
    {
        if (words.Count < at + 3) return null;
        var v = new float[3];
        for (var i = 0; i < 3; i++)
            if (!float.TryParse(words[at + i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !float.IsFinite(v[i])) return null;
        return new Vector3(v[0], v[1], v[2]);
    }

    /// <summary>Run 1 goes to <paramref name="to"/>, run 2 back to <paramref name="from"/>, and so on: every run starts where the last ended.</summary>
    public static Vector3 Goal(int run, Vector3 from, Vector3 to) => run % 2 == 1 ? to : from;
}

/// <summary>What went wrong on a run, named from how its trip ended (the same words in every summary, so they can be counted).</summary>
public static class SoakCauses
{
    public static IReadOnlyList<string> Of(NavEnd end)
    {
        if (end.Failure is not { } f) return end.Asides > 0 ? new[] { "stepped aside (recovered)" } : Array.Empty<string>();
        var causes = new List<string>();
        if (f.NoHeadway) causes.Add("no headway");
        if (f.SteppedAside) causes.Add("stepped aside first");
        if (f.LandingRefused) causes.Add("landing refused");
        if (f.TakeOffRefused) causes.Add("take-off refused");
        if (f.MapAnswer) causes.Add("no way on the map");
        else if (f.Retryable) causes.Add("map not ready");
        if (causes.Count == 0) causes.Add("other");
        return causes;
    }
}

/// <summary>The end of a soak: success rate, times of the successful runs, and the causes by count.</summary>
public sealed record SoakSummary(int Total, int Succeeded, double? Median, double? P90, IReadOnlyList<(string Cause, int Count)> Causes)
{
    public string Line
    {
        get
        {
            if (Total == 0) return "Soak: no runs finished.";
            var text = $"Soak: {Succeeded} of {Total} ok ({100.0 * Succeeded / Total:0}%)";
            if (Median is { } m && P90 is { } p) text += $", median {Seconds(m)}, p90 {Seconds(p)}";
            if (Causes.Count > 0) text += "; causes: " + string.Join(", ", Causes.Select(c => $"{c.Cause} x{c.Count}"));
            return text + ".";
        }
    }

    public static SoakSummary Of(IReadOnlyList<SoakRun> runs)
    {
        var times = runs.Where(r => r.Success).Select(r => r.Seconds).Order().ToList();
        double? median = null, p90 = null;
        if (times.Count > 0)
        {
            var mid = times.Count / 2;
            median = times.Count % 2 == 1 ? times[mid] : (times[mid - 1] + times[mid]) / 2;
            p90 = times[(int)Math.Ceiling(0.9 * times.Count) - 1];
        }
        var causes = runs.SelectMany(r => r.Causes).GroupBy(c => c)
            .Select(g => (Cause: g.Key, Count: g.Count()))
            .OrderByDescending(c => c.Count).ThenBy(c => c.Cause, StringComparer.Ordinal).ToList();
        return new SoakSummary(runs.Count, times.Count, median, p90, causes);
    }

    /// <summary>One run for the log: <c>run 3/10: ok in 14.2 s, 0.5 yalms off, seed 30</c>.</summary>
    public static string RunLine(SoakRun r, int of)
    {
        var text = $"run {r.Number}/{of}: " + (r.Success ? $"ok in {Seconds(r.Seconds)}" : $"FAILED after {Seconds(r.Seconds)}");
        if (r.Causes.Count > 0) text += $" ({string.Join(", ", r.Causes)})";
        if (r.Offset is { } off) text += string.Create(CultureInfo.InvariantCulture, $", {off:0.0} yalms off");
        if (r.Seed is { } seed) text += $", seed {seed}";
        if (r.Note is { Length: > 0 } note) text += ": " + note;
        return text;
    }

    private static string Seconds(double s) => string.Create(CultureInfo.InvariantCulture, $"{s:0.0} s");
}
