using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Diagnostics;

/// <summary>How one value moved between two readings.</summary>
public enum ProbeChangeKind { Added, Changed, Gone }

/// <summary>One value that moved: its key, how, and the line for the log.</summary>
public readonly record struct ProbeChange(string Key, ProbeChangeKind Kind, string Text);

/// <summary>
/// What a debug probe writes to the log between two readings of the same values (key → value): only what changed,
/// appeared or went, so a probe that reads every few frames logs a line only when the game's state moves.
/// </summary>
public static class ProbeSnapshot
{
    /// <summary>
    /// The changes from <paramref name="before"/> (null: the first reading, which lists everything) to
    /// <paramref name="after"/>: changed and new values in the order of <paramref name="after"/>, then the keys that went.
    /// </summary>
    public static List<ProbeChange> Diff(IReadOnlyDictionary<string, string>? before, IReadOnlyDictionary<string, string> after)
    {
        var changes = new List<ProbeChange>();
        foreach (var (key, value) in after)
        {
            if (before == null || !before.TryGetValue(key, out var old)) changes.Add(new(key, ProbeChangeKind.Added, $"{key} = {value}"));
            else if (old != value) changes.Add(new(key, ProbeChangeKind.Changed, $"{key} {old} -> {value}"));
        }
        if (before == null) return changes;
        foreach (var (key, old) in before)
            if (!after.ContainsKey(key)) changes.Add(new(key, ProbeChangeKind.Gone, $"{key} gone (was {old})"));
        return changes;
    }

    /// <summary>The log lines of <see cref="Diff"/>.</summary>
    public static List<string> Changes(IReadOnlyDictionary<string, string>? before, IReadOnlyDictionary<string, string> after)
        => Diff(before, after).Select(c => c.Text).ToList();
}

/// <summary>
/// A probe's log over many readings, kept readable: a key whose parent went in the same reading (a window's values when
/// the window closes) gives no line of its own, and a value that changes <c>muteAfter</c> times within <c>window</c> is
/// muted with one line, then logged again with one line once it has been still for <c>window</c>.
/// </summary>
public sealed class ProbeLog(int muteAfter, TimeSpan window, Func<string, string?> parentOf)
{
    private readonly Dictionary<string, Queue<TimeSpan>> recent = new();
    private readonly Dictionary<string, TimeSpan> mutedSince = new();
    private Dictionary<string, string>? last;

    /// <summary>The lines for this reading, taken at <paramref name="now"/> (everything on the first one).</summary>
    public List<string> Next(IReadOnlyDictionary<string, string> reading, TimeSpan now)
    {
        var changes = ProbeSnapshot.Diff(last, reading);
        var gone = changes.Where(c => c.Kind == ProbeChangeKind.Gone).Select(c => c.Key).ToHashSet();
        var lines = new List<string>(changes.Count);
        foreach (var change in changes)
        {
            if (change.Kind == ProbeChangeKind.Gone && parentOf(change.Key) is { } parent && gone.Contains(parent)) continue;
            if (change.Kind == ProbeChangeKind.Gone) { recent.Remove(change.Key); mutedSince.Remove(change.Key); }
            if (change.Kind == ProbeChangeKind.Changed)
            {
                if (mutedSince.ContainsKey(change.Key)) { mutedSince[change.Key] = now; continue; }
                var times = recent.TryGetValue(change.Key, out var q) ? q : recent[change.Key] = new Queue<TimeSpan>();
                times.Enqueue(now);
                while (times.Count > 0 && now - times.Peek() > window) times.Dequeue();
                if (times.Count >= muteAfter)
                {
                    mutedSince[change.Key] = now;
                    times.Clear();
                    lines.Add($"{change.Key} changes all the time: not logged until it is still for {window.TotalSeconds:0} s");
                    continue;
                }
            }
            lines.Add(change.Text);
        }
        foreach (var (key, since) in mutedSince.ToList())
        {
            if (now - since <= window || !reading.TryGetValue(key, out var value)) continue;
            mutedSince.Remove(key);
            lines.Add($"{key} is still again: {value}");
        }
        last = new Dictionary<string, string>(reading);
        return lines;
    }
}
