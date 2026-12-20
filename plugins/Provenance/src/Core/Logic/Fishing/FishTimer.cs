using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Fishing;

/// <summary>Whether a fish at the spot can bite on this cast, and if not, why.</summary>
public enum FishFit
{
    Fits,
    /// <summary>The data knows it on another bait (or a mooch). Many fish take more than one bait, so it may still bite.</summary>
    OtherBait,
    /// <summary>It needs Fisher's Intuition, which isn't up.</summary>
    NeedsIntuition,
    /// <summary>Its time or weather window is closed.</summary>
    WindowClosed,
    /// <summary>On the boat: it only bites at another time of day.</summary>
    WrongVoyageTime,
}

/// <summary>What the cast is made with and where.</summary>
/// <param name="Bait">The bait on the line, or on a mooch the fish on the line; 0 when unknown.</param>
/// <param name="Mooching">The cast went out with a fish (Mooch or a swimbait).</param>
/// <param name="Intuition">Fisher's Intuition is up.</param>
/// <param name="WeatherTable">The zone's weather table, for fish with a time or weather window.</param>
/// <param name="Voyage">On an ocean fishing voyage: the stop's time of day; null elsewhere.</param>
/// <param name="Weather">On the boat: the weather now (its windows follow no forecast); null elsewhere.</param>
public sealed record FishTimerConditions(uint Bait, bool Mooching, bool Intuition, DateTimeOffset Now,
    IReadOnlyList<(uint Weather, int Rate)> WeatherTable, VoyageTime? Voyage = null, uint? Weather = null);

/// <summary>One fish of the spot on the timer.</summary>
/// <param name="OpensIn">A closed window: real time until it opens (null when not within the forecast, on the boat, or open).</param>
/// <param name="Left">An open window: real time it stays open (null for fish that always bite).</param>
public sealed record FishTimerRow(FishInfo Fish, FishFit Fit, TimeSpan? OpensIn, TimeSpan? Left)
{
    /// <summary>What the data knows it to bite on: the fish mooched for it, else its bait (0 for spearfish).</summary>
    public uint ListedBait => Fish.Mooched ? Fish.Mooch[^1] : Fish.Bait;

    /// <summary>It can bite on this cast as far as the data knows (another bait only makes it less likely).</summary>
    public bool CanBite => Fit is FishFit.Fits or FishFit.OtherBait;

    /// <summary>The clock is inside its bite window.</summary>
    public bool Holds(double seconds) => Fish.BiteSeconds is var (min, max) && seconds >= min && seconds <= max;

    /// <summary>Spearfishing: a fish of its size and speed swims in one of the lanes (the window's values).</summary>
    public bool SwimsIn(IEnumerable<(int Size, int Speed)> lanes) => lanes.Any(l => SpearFish.Matches(Fish, l.Size, l.Speed));
}

/// <summary>The rows of one spot with the seconds scale their bars share.</summary>
/// <param name="Scale">Seconds at the bar's right end.</param>
/// <param name="Ticks">Whole seconds to mark on the scale.</param>
public sealed record FishTimerBoard(IReadOnlyList<FishTimerRow> Rows, float Scale, IReadOnlyList<int> Ticks)
{
    public static readonly FishTimerBoard Empty = new(Array.Empty<FishTimerRow>(), FishTimer.DefaultScale, FishTimer.TicksFor(FishTimer.DefaultScale));

    /// <summary>Where on the bar a number of seconds falls, from 0 (left) to 1 (right), held inside the bar.</summary>
    public float At(double seconds) => Scale <= 0 ? 0 : (float)Math.Clamp(seconds / Scale, 0, 1);
}

/// <summary>
/// The fish timer's rows: every fish living at the spot, with whether it can bite on this cast. The ones that fit come
/// first, then those the data knows on another bait (a soft dim: the data lists one bait per fish), then those that can't
/// bite now (closed window, no Fisher's Intuition, another time of day on the boat); within each, by when they start
/// biting, fish without known bite times last. The scale is the spot's latest bite end in steps of five seconds, kept
/// between <see cref="MinScale"/> and <see cref="MaxScale"/> so one slow fish doesn't squash the rest (its bar runs off the
/// end); it depends only on the spot, so it never changes while the marker moves. Pure.
/// </summary>
public static class FishTimer
{
    public const float MinScale = 20, MaxScale = 45, DefaultScale = 30;
    public const int TickStep = 5;

    public static FishTimerBoard Build(IEnumerable<FishInfo> spotFish, FishTimerConditions conditions)
    {
        var fish = spotFish.ToList();
        var rows = fish.Select(f => Row(f, conditions))
            .OrderBy(r => Group(r.Fit))
            .ThenBy(r => r.Fish.BiteSeconds is null)
            .ThenBy(r => r.Fish.BiteSeconds?.Min ?? 0)
            .ThenBy(r => r.Fish.BiteSeconds?.Max ?? 0)
            .ThenBy(r => r.Fish.ItemId)
            .ToList();
        var scale = ScaleFor(fish);
        return new FishTimerBoard(rows, scale, TicksFor(scale));
    }

    internal static IReadOnlyList<int> TicksFor(float scale)
    {
        var ticks = new List<int>();
        for (var t = TickStep; t < scale; t += TickStep) ticks.Add(t);
        return ticks;
    }

    private static float ScaleFor(IReadOnlyList<FishInfo> fish)
    {
        var ends = fish.Where(f => f.BiteSeconds != null).Select(f => f.BiteSeconds!.Value.Max).ToList();
        if (ends.Count == 0) return DefaultScale;
        var rounded = MathF.Ceiling(ends.Max() / TickStep) * TickStep;
        return Math.Clamp(rounded, MinScale, MaxScale);
    }

    private static int Group(FishFit fit) => fit switch
    {
        FishFit.Fits => 0,
        FishFit.OtherBait => 1,
        _ => 2,
    };

    private static FishTimerRow Row(FishInfo fish, FishTimerConditions c)
    {
        if (c.Voyage is { } time)
        {
            if (fish.Voyage is { Times: not VoyageTime.Unknown } v && (v.Times & time) == 0)
                return new FishTimerRow(fish, FishFit.WrongVoyageTime, null, null);
            if (fish.Weather.Count > 0 && c.Weather is { } now && !fish.Weather.Contains(now))
                return new FishTimerRow(fish, FishFit.WindowClosed, null, null);
            return new FishTimerRow(fish, Needs(fish, c) ?? BaitFit(fish, c), null, null);
        }
        TimeSpan? left = null;
        if (fish.Restricted)
        {
            if (!FishWindow.IsOpen(fish, c.WeatherTable, c.Now))
                return new FishTimerRow(fish, FishFit.WindowClosed, FishWindow.UntilOpen(fish, c.WeatherTable, c.Now, FishWindow.Forecast), null);
            left = FishWindow.Left(fish, c.WeatherTable, c.Now, FishWindow.Forecast);
        }
        return new FishTimerRow(fish, Needs(fish, c) ?? BaitFit(fish, c), null, left);
    }

    private static FishFit? Needs(FishInfo fish, FishTimerConditions c)
        => fish.NeedsIntuition && !c.Intuition ? FishFit.NeedsIntuition : null;

    private static FishFit BaitFit(FishInfo fish, FishTimerConditions c)
    {
        if (fish.Spear) return FishFit.Fits;
        if (c.Mooching)
            return fish.Mooched && (c.Bait == 0 || fish.Mooch[^1] == c.Bait) ? FishFit.Fits : FishFit.OtherBait;
        if (c.Bait == 0) return FishFit.Fits;
        if (fish.Mooched) return FishFit.OtherBait;
        return c.Bait == fish.Bait || c.Bait == FishingIds.VersatileLure ? FishFit.Fits : FishFit.OtherBait;
    }
}
