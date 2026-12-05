using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Logbook.Logic;

internal enum LogKind { Crafting, Gathering, Fishing }

/// <summary>Id identifies the game's log row; several recipes or gathering entries can yield the same item.</summary>
internal sealed record LogEntry(uint Id, uint ItemId, uint JobId, int Level, string Name, uint OtherJobId = 0, string? Expedition = null);

internal sealed record LogProgress(int Total, int Completed, int Unread, IReadOnlyList<LogEntry> Missing)
{
    public int MissingElsewhere { get; } = Missing.Count(e => e.Expedition != null);
    public bool CanStart => Missing.Count > MissingElsewhere;
}

/// <summary>Publishes a whole scan together, and preserves the distinction between unread and missing credit.</summary>
internal sealed class LogScan(IReadOnlyList<LogEntry> entries)
{
    private readonly List<LogEntry> missing = new();
    private int index, completed, unread;

    public LogProgress? Advance(int budget, Func<LogEntry, bool?> recorded)
    {
        while (budget-- > 0 && index < entries.Count)
        {
            var entry = entries[index++];
            switch (recorded(entry))
            {
                case true: completed++; break;
                case false: missing.Add(entry); break;
                default: unread++; break;
            }
        }
        return index == entries.Count ? new(entries.Count, completed, unread, missing) : null;
    }
}

internal readonly record struct LogOpportunity(double TravelCost = 0, DateTimeOffset? OpensAt = null,
    string? Blocked = null, DateTimeOffset? DepartsAt = null, DateTimeOffset? ArrivesAt = null);

/// <summary>A worker can finish its physical action before the game publishes completion of the log entry.</summary>
internal interface ILogWorker
{
    bool? Recorded(LogEntry entry);
    LogOpportunity Inspect(LogEntry entry, DateTimeOffset now);
    void Begin(LogEntry entry, int startingGil);
    void Tick();
    string Status { get; }
    bool Finished { get; }
    string? Failure { get; }
    bool PausedAfterHunt => false;
    void ResumeHuntCheck() { }
    bool NeedsReview => false;
    bool WindowClosed => false;
    void RequestStop();
    void Cancel();
}
