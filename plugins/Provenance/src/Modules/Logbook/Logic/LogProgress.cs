using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;

namespace Provenance.Modules.Logbook.Logic;

internal enum LogKind { Crafting, Gathering, Fishing, Hunting }

/// <summary>Id identifies the game's log row; several recipes or gathering entries can yield the same item.</summary>
internal sealed record LogEntry(uint Id, uint ItemId, uint JobId, int Level, string Name, uint OtherJobId = 0, string? Expedition = null);

internal sealed record LogProgress(int Total, int Completed, int Unread, IReadOnlyList<LogEntry> Missing)
{
    public int MissingElsewhere { get; } = Missing.Count(e => e.Expedition != null);
    public bool CanStart => Missing.Count > MissingElsewhere;
    /// <summary>The entries the game gave no record for (<see cref="Unread"/> of them): neither done nor missing.</summary>
    public IReadOnlyList<LogEntry> UnreadEntries { get; init; } = [];
}

/// <summary>Which log entries a scan covers.</summary>
internal static class LogFilter
{
    /// <summary>The entries without those caught only on an Ocean Fishing voyage, when the player leaves those out.</summary>
    public static IReadOnlyList<LogEntry> Ashore(IReadOnlyList<LogEntry> entries, bool leaveOutVoyages)
        => leaveOutVoyages ? entries.Where(e => e.Expedition == null).ToArray() : entries;
}

/// <summary>Publishes a whole scan together, and preserves the distinction between unread and missing credit.</summary>
internal sealed class LogScan(IReadOnlyList<LogEntry> entries)
{
    private readonly List<LogEntry> missing = [], unread = [];
    private int index, completed;

    public LogProgress? Advance(int budget, Func<LogEntry, bool?> recorded)
    {
        while (budget-- > 0 && index < entries.Count)
        {
            var entry = entries[index++];
            switch (recorded(entry))
            {
                case true: completed++; break;
                case false: missing.Add(entry); break;
                default: unread.Add(entry); break;
            }
        }
        return index == entries.Count ? new(entries.Count, completed, unread.Count, missing) { UnreadEntries = unread } : null;
    }
}

/// <param name="ClosesAt">When the window open now closes; null without one (or before it opens).</param>
/// <param name="RetryAt">Every place that could do has to rest: when the first can be tried again.</param>
internal readonly record struct LogOpportunity(double TravelCost = 0, DateTimeOffset? OpensAt = null,
    string? Blocked = null, DateTimeOffset? DepartsAt = null, DateTimeOffset? ArrivesAt = null, DateTimeOffset? ClosesAt = null,
    DateTimeOffset? RetryAt = null, (uint Territory, uint Group)? Site = null, DiscoveryStop? Land = null, RodOptions? Rod = null);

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
    /// <summary>A player-picked target ends at its destination or final count. Nothing else is queued.</summary>
    bool SingleTarget => false;
    /// <summary>Track levels in groups of ten (<see cref="LogSection"/>) for progress and sales. A gathering route can span several groups.</summary>
    bool InSections => false;
    /// <summary>A completed Hunting Log entry stays credited while fighting off further attackers.</summary>
    bool TrackKillCredit => false;
    /// <summary>The worker's own line when nothing is left to start (its entries may leave out what it can't do); null: the usual.</summary>
    string? DoneText => null;
    bool PausedAfterHunt => false;
    void ResumeHuntCheck() { }
    bool NeedsReview => false;
    bool WindowClosed => false;
    /// <summary>The worker's <see cref="Failure"/> is about its node or fishing spot right now: the entry is worth another try later.</summary>
    bool TryLater => false;
    /// <summary>What the worker is doing, line by line, for the bug report.</summary>
    IEnumerable<string> Describe() => [];
    void RequestStop();
    void Cancel();
}

/// <summary>A whole-book hunt can compare a small tour between fights.</summary>
internal interface ITourLogWorker : ILogWorker
{
    Vector3? Position { get; }
    VisitTour? Compare(IReadOnlyList<LogEntry> entries, Vector3 start, DateTime now);
}

/// <summary>The lead owns the rod trip. Its companions can only add matching bites.</summary>
internal interface IFishingLogWorker : ILogWorker
{
    /// <summary>Free bag slots after the reserve and one slot for the lead.</summary>
    int CompanionSlots { get; }
    void BeginVisit(LogEntry lead, int startingGil, RodMatch rod, IReadOnlyList<LogEntry> companions);
    bool Landed(LogEntry companion);
}

/// <summary>Land gathering can use a short opening across level brackets and visit a closed node early when idle.</summary>
internal interface IGatheringLogWorker : ILogWorker
{
    /// <summary>How long the entry rests after a failure worth another try; null for the usual rest (<see cref="GatheringSite.AfterFailure"/>).</summary>
    TimeSpan? RetryDelay { get; }
    /// <summary>A sibling point may also offer a second discovery. Only the live node can confirm its slot.</summary>
    void BeginVisit(LogEntry entry, int startingGil, uint preferredPoint);
    /// <summary>After a confirmed discovery, take another eligible entry at this same open window, if possible.</summary>
    LogEntry? ContinueAtNode(IEnumerable<LogEntry> candidates);
    /// <summary>Only set while idle at an empty timed spawn, with no interaction under way.</summary>
    (uint Territory, uint Group)? WaitingAt { get; }
    /// <summary>The time until the opening this visit is for closes, also while it hasn't come yet.</summary>
    TimeSpan OpeningLeft { get; }
    /// <summary>The entry waits for a second look at a point that is open now, not for an opening.</summary>
    bool Rechecking(LogEntry entry);
    void DeferVisit();
}

/// <summary>
/// A worker that plans several entries together (the crafting log): one run gathers for all of them, entries that can't go
/// are left out, and the run can hand the character back while a timed node is closed.
/// </summary>
internal interface ILogBatchWorker : ILogWorker
{
    bool ILogWorker.InSections => true;
    /// <summary>Finish the current action and leave the crafting log before Logbook takes over again.</summary>
    void RequestHandoff();
    /// <summary>Take one fresh inventory snapshot for this round of probes, or give the reason to pause.</summary>
    string? RefreshStock();
    /// <summary>What the entry would take, planned alone with what's in the bags now.</summary>
    LogBatchFacts Probe(LogEntry entry);
    /// <summary>Recheck the chosen group with stock and intermediate yields shared across the recipes.</summary>
    LogBatchFacts ProbeTogether(IReadOnlyList<LogEntry> entries);
    /// <param name="handBack">End the run (without a problem) when only closed timed nodes are left for long.</param>
    /// <param name="space">A single direct craft chosen to free a slot. Check it again before each synthesis attempt.</param>
    void Begin(IReadOnlyList<LogEntry> entries, int startingGil, bool handBack, SpaceCraft? space = null);
    /// <summary>Entries of the last batch left out (entry id → why).</summary>
    IReadOnlyDictionary<uint, string> LeftOut { get; }
    /// <summary>
    /// The entries the last batch's failure belongs to (a vendor that turned the run away: the entries that need what it
    /// sells); empty when it belongs to the whole run.
    /// </summary>
    IReadOnlyCollection<uint> FailedFor => [];
    /// <summary>The materials the last batch couldn't get, when its failure is theirs (see <see cref="FailedFor"/>).</summary>
    IReadOnlyCollection<uint> FailedItems => [];
    /// <summary>Those of <see cref="FailedItems"/> worth another try later: their node was found used up, or was given up for a few minutes.</summary>
    IReadOnlyCollection<uint> TryAgain => [];
    /// <summary>Entries of the last batch whose craft the game confirmed. Its log can take a moment longer to show them.</summary>
    IReadOnlyCollection<uint> Made => [];
    /// <summary>How many of an item the bags hold now.</summary>
    int Held(uint item) => 0;
    /// <summary>Skipped entries short of a material used by an earlier craft.</summary>
    IReadOnlyCollection<uint> ShortAfterCraft { get; }
    /// <summary>Set when the last batch handed back to wait for a timed node.</summary>
    WindowHandBack? WindowHandBack { get; }
    /// <summary>The id of the entry being crafted now, or 0.</summary>
    uint Crafting { get; }
    /// <summary>
    /// Changes while a batch gets on without recording anything yet, as it does while it earns scrips. Asked only when the batch's time is up.
    /// </summary>
    int Progress => 0;
    LogBatchLimits Limits();
    /// <summary>The zones an entry's materials come from, to keep a batch's trips together; null when unknown.</summary>
    Func<LogEntry, IReadOnlyCollection<uint>>? Zones => null;
}
