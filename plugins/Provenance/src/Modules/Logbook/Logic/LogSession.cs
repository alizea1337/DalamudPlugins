using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;
using Rank = (int Section, int Turn, System.DateTimeOffset Window, double Cost, int Level, uint Job, uint Id);

namespace Provenance.Modules.Logbook.Logic;

/// <summary>One visit to sell this run's spare output, between log entries.</summary>
internal interface ILogSaleVisit
{
    /// <param name="keepFor">The recipes still to be made whose materials stay; null keeps those of every unrecorded recipe.</param>
    /// <param name="everything">Go even when only the Armoury Chest holds something to sell.</param>
    bool TryBegin(IReadOnlySet<uint>? keepFor = null, bool everything = false);
    void Tick();
    void Cancel();
    bool Finished { get; }
    string? Failure { get; }
    string Status { get; }
}

/// <summary>
/// Finds reachable missing records, lends the character to one worker, then checks the game's record again. With a
/// <see cref="ILogBatchWorker"/> (the crafting log) it plans several entries together (<see cref="LogBatch"/>), counts
/// each as soon as the game records it, and leaves out only the entries that can't go. Crafting and fishing work in
/// sections of ten levels. Gathering can cross sections on a single route. Hunting never sells drops.
/// </summary>
internal sealed class LogSession(ILogWorker worker, IReadOnlyList<LogEntry> entries, int startingGil,
    bool rankAfterTravel = false, Func<string?>? beforeEntry = null, ILogSaleVisit? sales = null)
{
    private enum Phase { Survey, Choose, Work, Confirm, Wait, Selling, Paused, Ended }

    internal const int SellBelowFreeSlots = 10;
    /// <summary>How many of the best-ranked entries a batch is chosen from.</summary>
    internal const int BatchCandidates = 24;
    private static readonly TimeSpan ActionTime = TimeSpan.FromHours(2);
    /// <summary>An entry whose window closes within this goes before the others: the rest can still be had afterwards.</summary>
    private static readonly TimeSpan ClosingSoon = TimeSpan.FromMinutes(10);
    /// <summary>
    /// How long before a parked group's run would set off the session goes back for it (stops the batch, plans the group).
    /// Kept under the run's hand-back margin (5 minutes beyond the lead), so the group's run never hands back on its way to the node.
    /// </summary>
    internal static readonly TimeSpan DueAllowance = TimeSpan.FromMinutes(3);
    /// <summary>How long the game's log may take to show an entry that was made.</summary>
    private static readonly TimeSpan RecordTime = TimeSpan.FromSeconds(8);

    private readonly PriorityQueue<LogEntry, Rank> ready = new();
    private (VisitTour Tour, LogEntry[] Entries)? comparing;
    private readonly Dictionary<LogEntry, string> failed = [];
    private Phase phase;
    private uint surveyTerritory;
    private int index, unread;
    private bool consumed, workerStopping, stoppingForBags, stopProblem;
    private string? firstBlock, otherExpedition, requestedPause, requestedStop;
    private DateTimeOffset deadline, checkWindowsAt, nextDeparture, checkSalesAt;
    private LogEntry? windowEntry, pausedHunt;
    /// <summary><see cref="windowEntry"/> waits for another try (a used-up node, a spot that was no use), not for a window.</summary>
    private bool windowIsRest;
    private DateTimeOffset? scheduledOpening;
    private bool resurveyAfterHunt;
    private bool confirmedKill;

    private readonly ILogBatchWorker? batcher = worker as ILogBatchWorker;
    /// <summary>The entries the worker is on now (batch mode), and those of them the game has recorded.</summary>
    private readonly List<LogEntry> batch = [];
    private readonly HashSet<LogEntry> recordedInBatch = [];
    private readonly List<LogEntry> recorded = [];
    private readonly List<string> notes = [];
    /// <summary>Candidates taken from the queue for the next batch, and those probed so far (a few per tick).</summary>
    private readonly List<(LogEntry Entry, Rank Rank)> picked = [];
    private readonly List<LogBatchCandidate> probed = [];
    private int batchLimit;
    private string? smallerBatch;
    /// <summary>A failed batch's entries, tried one at a time.</summary>
    private readonly Queue<LogEntry> retryAlone = new();
    /// <summary>Materials an entry tried alone couldn't get, and why: the entries still to be tried alone that need one aren't sent for it again.</summary>
    private readonly Dictionary<uint, string> outOfReach = [];
    private readonly HashSet<uint> retriedForStock = [];
    private readonly LogNodeRest nodeRest = new();
    /// <summary>Entries of a log without batches to try again later (<see cref="ILogWorker.TryLater"/>): when, and how often they were tried.</summary>
    private readonly Dictionary<LogEntry, (DateTimeOffset At, int Times)> later = [];
    // After a detour, let this group check its other spawn spots on the next visit.
    // A discovery somewhere else must not send it away again at the same first empty spot.
    private readonly HashSet<(uint Territory, uint Group)> yieldedSites = [];
    private DateTimeOffset? finishSearchFrom;
    private readonly List<(LogEntry Entry, DateTimeOffset? Opens)> landEntries = [];
    private readonly Dictionary<LogEntry, (DiscoveryStop Stop, DateTimeOffset? LocalOpen)> landStops = [];
    private readonly SortedSet<int> gatheredSections = [];
    private readonly HashSet<int> creditedSections = [];
    private readonly Dictionary<LogEntry, RodOptions> fishingSpots = [];
    private bool refreshedRodPrices;
    private readonly List<(LogEntry Entry, DateTimeOffset? By)> fishingTogether = [];
    private int nextAlternative;
    private DateTimeOffset checkAlternativesAt;
    /// <summary>As long as the gatherer leaves a node and the fisher a spot alone that was no use.</summary>
    internal static readonly TimeSpan TryLaterAfter = TimeSpan.FromMinutes(10);
    internal const int TryLaterTimes = 3;
    /// <summary>Entries whose node was due and that the batch that went back couldn't take: they lead the next one, while the window is open.</summary>
    private readonly HashSet<LogEntry> stillDue = [];
    /// <summary>
    /// The last failure of the entries tried alone, for each kind of entry (<see cref="KindOf"/>), and how many in a row failed with it (see
    /// <see cref="SoloFailuresBeforeStop"/>).
    /// </summary>
    private readonly Dictionary<(uint Job, bool ReadyNow, bool Gathers), (string Reason, int Times)> soloFailures = [];
    /// <summary>The same failure on this many entries of one kind is the run's, not the entries': the others of that kind are not tried.</summary>
    internal const int SoloFailuresBeforeStop = 2;
    /// <summary>Entries waiting for a timed node a batch handed back for: when to go back, when it opens, the items it waits for.</summary>
    private readonly Dictionary<LogEntry, (DateTimeOffset Due, DateTimeOffset Opens, IReadOnlyCollection<uint> Items)> parked = [];
    /// <summary>Parked entries the survey found due: they go to the front of the next batch's candidates, whatever their rank.</summary>
    private readonly List<(LogEntry Entry, Rank Rank)> dueReady = [];
    /// <summary>What each entry of the running batch takes and where it ranked, to put back the ones a hand-back doesn't concern.</summary>
    private readonly Dictionary<LogEntry, (LogBatchFacts Facts, Rank Rank)> batchFacts = [];
    private bool stoppingForWindow;
    /// <summary>When the run time limit ends the run; null without one.</summary>
    private DateTimeOffset? endsAt;
    /// <summary>The highest section begun so far and the highest reported as done (-1: none yet).</summary>
    private int begun = -1, reported = -1;
    /// <summary>A batch or an entry began since the last finished sale after a section; one of those is under way, or was interrupted.</summary>
    private bool leftovers, sectionSale;
    private bool selling;
    private bool sellAfterProbes, skipSpaceOnce;
    private SpaceCraft? spaceCraft;
    /// <summary>Entries this survey left out of every batch because they need a node others are parked for: they join that group later.</summary>
    private readonly List<(LogEntry Entry, Rank Rank)> heldBack = [];
    /// <summary>Nothing else can go: every section's <see cref="heldBack"/> entries are looked at once more, for the rest of what they need.</summary>
    private bool restRound;
    /// <summary>Until when a batch that is over waits for the record of an entry it made.</summary>
    private DateTimeOffset? recordsBy;
    /// <summary>Entries made just before a pause, not in the log yet: a resume gives the log until <see cref="recordsBy"/> to show them.</summary>
    private readonly List<LogEntry> unshown = [];
    /// <summary>How many of each material it needs the bags held when the batch began.</summary>
    private readonly Dictionary<uint, int> heldBefore = [];
    /// <summary>The worker's <see cref="ILogBatchWorker.Progress"/> when the batch last got its time.</summary>
    private int progress;

    public bool Active => phase != Phase.Ended;
    public bool Paused => phase == Phase.Paused;
    public bool Pausing => requestedPause != null || requestedStop != null;
    /// <summary>A stop was asked for and waits for the current action: the session ends then, it doesn't hold.</summary>
    public bool Stopping => requestedStop != null;
    public bool Problem { get; private set; }
    public string Status { get; private set; } = L("Checking missing entries");
    public LogEntry? Current { get; private set; }
    public int Added { get; private set; }
    public DateTimeOffset? NextWindow { get; private set; }
    /// <summary>The entries the worker is on together now (batch mode); empty between batches.</summary>
    public IReadOnlyList<LogEntry> Batch => phase is Phase.Work or Phase.Confirm ? batch : [];
    /// <summary>What the run works on after <see cref="Current"/>: the batch's open entries in its order, then the entries retried one at a time.</summary>
    public IReadOnlyList<LogEntry> Upcoming
    {
        get
        {
            if (phase is Phase.Paused or Phase.Ended) return []; // a resume plans afresh
            var leftOut = batcher?.LeftOut;
            return Batch.Where(e => e != Current && !recordedInBatch.Contains(e) && !failed.ContainsKey(e) && leftOut?.ContainsKey(e.Id) != true)
                .Concat(retryAlone.Where(e => e != Current)).ToList();
        }
    }

    /// <summary>Entries the game recorded since the last call, oldest first.</summary>
    public IReadOnlyList<LogEntry> TakeRecorded() => Take(recorded);

    /// <summary>Run-log lines since the last call (batch mode: planned together, recorded, left out).</summary>
    public IReadOnlyList<string> TakeNotes() => Take(notes);

    private static List<T> Take<T>(List<T> list)
    {
        var taken = list.ToList();
        list.Clear();
        return taken;
    }

    /// <summary>For the bug report: what the session is on, what waits and for what, and what it left out.</summary>
    public IEnumerable<string> Describe()
    {
        const int Shown = 40;
        yield return $"phase {phase}, \"{Status}\", recorded {Added}, section {begun} begun, {reported} reported, {ready.Count} queued, {retryAlone.Count} to try alone, leftovers {leftovers}";
        if (Current is { } on) yield return $"working on {on.Id} {on.Name}, until {deadline.LocalDateTime:HH:mm:ss} at the latest{(workerStopping ? ", stopping" : "")}{(stoppingForWindow ? " for a node that opens" : stoppingForBags ? " for the bags" : "")}";
        if (NextWindow is { } opens) yield return $"next opening {opens.LocalDateTime:HH:mm:ss}{(windowEntry is { } waiting ? $" for {waiting.Id} {waiting.Name}" : "")}, leaves {nextDeparture.LocalDateTime:HH:mm:ss}, checks again {checkWindowsAt.LocalDateTime:HH:mm:ss}";
        if (firstBlock is { } block) yield return $"first entry in the way: {block}";
        if (batch.Count > 0) yield return $"batch: {string.Join(", ", batch.Select(e => recordedInBatch.Contains(e) ? $"{e.Id} recorded" : $"{e.Id}"))}";
        foreach (var (entry, wait) in parked.Take(Shown))
            yield return $"waiting: {entry.Id} {entry.Name} for items {string.Join(", ", wait.Items)}, opens {wait.Opens.LocalDateTime:HH:mm:ss}, back at {wait.Due.LocalDateTime:HH:mm:ss}";
        foreach (var line in nodeRest.Describe().Take(Shown)) yield return line;
        foreach (var (entry, next) in later.Take(Shown)) yield return $"tried {next.Times} times: {entry.Id} {entry.Name}, not again before {next.At.LocalDateTime:HH:mm:ss}";
        if (failed.Count > 0) yield return $"left out until a resume: {failed.Count}";
        foreach (var (entry, why) in failed.Take(Shown)) yield return $"  {entry.Id} {entry.Name}: {why}";
    }

    public static string? InventoryBlocker(int freeSlots, int reserve) => freeSlots <= reserve
        ? L($"Your inventory has {reserve} or fewer free slots.") : null;

    public void Tick(DateTimeOffset now, uint territory, DateTimeOffset? runUntil = null, string? securityStop = null,
        bool sellOutputs = false, int freeSlots = int.MaxValue)
    {
        endsAt = runUntil;
        if (Active && !Paused && requestedStop == null)
        {
            if (now >= runUntil) Stop(L("The expedition reached the run time limit in Security."), true, false, now);
            else CheckInventory(now, securityStop, sellOutputs, freeSlots);
        }
        switch (phase)
        {
            case Phase.Survey:
                if (surveyTerritory != territory) NewSurvey();
                surveyTerritory = territory;
                Survey(now, runUntil);
                break;
            case Phase.Choose:
                if (surveyTerritory != territory) NewSurvey();
                else Choose(now, runUntil);
                break;
            case Phase.Work:
                Work(now, sellOutputs && freeSlots < SellBelowFreeSlots);
                break;
            case Phase.Confirm when batcher != null:
                ConfirmBatch(now);
                break;
            case Phase.Confirm:
                if (worker.Recorded(Current!) == true) { Credit(Current!); AfterEntry(); }
                else if (now >= deadline)
                {
                    later.Remove(Current!);
                    failed[Current!] = L("The game did not confirm this log entry. Check it before retrying.");
                    AfterEntry();
                }
                break;
            case Phase.Wait:
                if (now >= checkWindowsAt || now >= nextDeparture || NextWindow >= runUntil || territory != surveyTerritory) NewSurvey();
                break;
            case Phase.Selling:
                sales!.Tick();
                Status = sales.Status;
                if (sales.Failure is { } why) { sales.Cancel(); Hold(sales.Failure ?? why); }
                else if (sales.Finished)
                {
                    // Only a finished sale after a section counts: a paused or failed one starts again after a resume.
                    if (sectionSale) leftovers = sectionSale = false;
                    NewSurvey();
                }
                break;
        }
    }

    private void CheckInventory(DateTimeOffset now, string? securityStop, bool sellOutputs, int freeSlots)
    {
        sellAfterProbes = false;
        selling = sellOutputs && sales != null;
        if (phase == Phase.Selling)
        {
            if (sellOutputs) return; // Finish the visit even if the first sale puts the bags above the threshold.
            sales!.Cancel();
            if (sales.Failure is { } why) { Hold(why); return; }
            NewSurvey();
        }

        if (sellOutputs && sales != null && freeSlots < SellBelowFreeSlots && !Pausing)
        {
            if (phase == Phase.Work)
            {
                if (securityStop != null && !workerStopping)
                {
                    stoppingForBags = true;
                    RequestWorkerStop(now);
                }
                return;
            }
            if (phase == Phase.Confirm) return;
            // What the section still needs is only known once the survey is through.
            if (batcher != null && phase == Phase.Survey) return;
            // Only a little more room: that can wait until a group's node, about to open, was seen to.
            if (securityStop != null || now >= checkSalesAt && !DueWithin(DueAllowance, now) && !StillDueNext)
            {
                if (securityStop == null && batcher != null && phase == Phase.Choose && retryAlone.Count == 0
                    && (picked.Count != 0 || ready.Count != 0))
                {
                    // Finish the usual bounded probes first. A ready recipe may save this sale.
                    sellAfterProbes = true;
                    return;
                }
                checkSalesAt = now.AddSeconds(1);
                if (TrySell()) return;
            }
        }
        if (securityStop != null) Stop(securityStop, true, false, now);
    }

    private void NewSurvey(bool refreshRodPrices = false)
    {
        EndComparison();
        index = unread = 0;
        firstBlock = otherExpedition = null;
        consumed = false;
        NextWindow = null;
        scheduledOpening = null;
        windowEntry = null;
        landEntries.Clear();
        landStops.Clear();
        fishingSpots.Clear();
        refreshedRodPrices = refreshRodPrices;
        nextAlternative = 0;
        checkAlternativesAt = default;
        ready.Clear();
        picked.Clear();
        probed.Clear();
        dueReady.Clear();
        heldBack.Clear();
        restRound = false;
        phase = Phase.Survey;
        Status = L("Checking missing entries");
    }

    private void Survey(DateTimeOffset now, DateTimeOffset? runUntil)
    {
        if (fishingTogether.Count != 0)
        {
            CheckCatches(now, finished: true);
            if (fishingTogether.Count != 0)
            {
                Status = L($"Checking the log for {fishingTogether[0].Entry.Name}");
                return;
            }
        }
        if (WaitsForUnshown(now)) return;
        // Several thousand records, some with weather forecasts. Yield to the game between small batches.
        var start = Stopwatch.GetTimestamp();
        for (var n = 0; index < entries.Count && n < 48; n++)
        {
            var entry = entries[index++];
            switch (worker.Recorded(entry))
            {
                case false:
                    if (entry.Expedition != null) otherExpedition ??= entry.Expedition;
                    else if (failed.TryGetValue(entry, out var reason))
                    {
                        parked.Remove(entry);
                        RememberBlock(entry, reason);
                    }
                    else if (parked.TryGetValue(entry, out var wait))
                    {
                        if (!IsDue(wait, now)) TrackWindow(entry, InTime(wait) ? wait.Due : wait.Opens, wait.Opens);
                        else TakeDue(entry, worker.Inspect(entry, now), now);
                    }
                    else if (later.TryGetValue(entry, out var next) && now < next.At) TrackWindow(entry, next.At, next.At, rest: true);
                    // A change of zone can start a survey between solo attempts. They already have a queue.
                    else if (!retryAlone.Contains(entry)) Rank(entry, worker.Inspect(entry, now), now, runUntil);
                    break;
                case true:
                    parked.Remove(entry);
                    later.Remove(entry);
                    break;
                case null:
                    unread++;
                    parked.Remove(entry);
                    break;
            }
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 2) break;
        }
        if (index == entries.Count) phase = Phase.Choose;
    }

    private void Rank(LogEntry entry, LogOpportunity opportunity, DateTimeOffset now, DateTimeOffset? runUntil)
    {
        if (opportunity.Blocked is { } why)
        {
            RememberBlock(entry, why);
            return;
        }
        if (worker is IGatheringLogWorker)
            landEntries.Add((entry, opportunity.OpensAt > now ? opportunity.OpensAt : null));
        if (WaitForWindow(entry, opportunity, now, runUntil)) return;
        if (opportunity.Land is { } stop) landStops[entry] = (stop, opportunity.OpensAt);
        if (RodVisit.Ordinary(opportunity) is { } rod) fishingSpots[entry] = rod;
        ready.Enqueue(entry, RankOf(entry, opportunity, now));
    }

    // Take a short opening before the ordinary sections. Only set off early for a closed site with nothing else ready.
    private const int OpenNode = -1, EarlyTrip = int.MaxValue;

    private Rank RankOf(LogEntry entry, LogOpportunity opportunity, DateTimeOffset now)
    {
        if (worker is IGatheringLogWorker)
        {
            if (opportunity.OpensAt is { } opens && opens > now)
                return (EarlyTrip, 0, opportunity.Land?.ScheduledOpen ?? opens, opportunity.TravelCost, entry.Level, entry.JobId, entry.Id);
            if (opportunity.ClosesAt is { } closes && closes <= now + ClosingSoon)
                return (OpenNode, 0, opportunity.Land?.ScheduledClose ?? closes, opportunity.TravelCost, entry.Level, entry.JobId, entry.Id);
            // All reachable discoveries compete on one route. Sections are still reported by actual level.
            if (opportunity.Land != null) return (0, 1, default, opportunity.TravelCost, entry.Level, entry.JobId, entry.Id);
        }
        return (worker.InSections ? LogSection.Of(entry.Level) : 0, CantWait(opportunity, now) ? 0 : 1, default,
            stillDue.Contains(entry) ? -1 : opportunity.TravelCost, entry.Level, entry.JobId, entry.Id);
    }

    /// <summary>
    /// Goes before what can be had at any time, however far it is: a window that closes soon, or one it is time to set off for
    /// (until then <see cref="WaitForWindow"/> keeps it out of the queue).
    /// </summary>
    private static bool CantWait(LogOpportunity opportunity, DateTimeOffset now)
        => opportunity.OpensAt > now || opportunity.ClosesAt <= now + ClosingSoon;

    /// <summary>Where an entry of the last batch goes back into the queue.</summary>
    private Rank RankAgain(LogEntry entry) => batchFacts.TryGetValue(entry, out var f) ? f.Rank : FirstOf(entry);

    private static Rank FirstOf(LogEntry entry) => (LogSection.Of(entry.Level), 1, default, 0, entry.Level, entry.JobId, entry.Id);

    /// <summary>A parked entry whose node is about to open: it leads the next batch, or leaves its group when it can't be made now.</summary>
    private void TakeDue(LogEntry entry, LogOpportunity opportunity, DateTimeOffset now)
    {
        if (opportunity.Blocked is { } why)
        {
            parked.Remove(entry);
            RememberBlock(entry, why);
            return;
        }
        dueReady.Add((entry, RankOf(entry, opportunity, now)));
    }

    private bool WaitForWindow(LogEntry entry, LogOpportunity opportunity, DateTimeOffset now, DateTimeOffset? runUntil)
    {
        if (opportunity.RetryAt is { } again)
        {
            if (again <= now) return false;
            TrackWindow(entry, again, again, rest: true);
            return true;
        }
        if (opportunity.ArrivesAt >= runUntil && !(opportunity.OpensAt >= runUntil))
        {
            var detail = opportunity.OpensAt is { } opening && opening > now
                ? L($"The window opens at {opening.LocalDateTime:g} local time. ") : "";
            RememberBlock(entry, detail + L("You cannot reach it within your run time limit."));
            return true;
        }
        if (opportunity.OpensAt is not { } opens || opens <= now) return false;
        // A fish can require travel, bait or predators before it bites. The run must last until the bite itself.
        var depart = opens >= runUntil ? opens : opportunity.DepartsAt ?? opens;
        if (depart <= now) return false;
        TrackWindow(entry, depart, opens, scheduled: opportunity.Land?.ScheduledOpen);
        return true;
    }

    // Retry timers have only a local clock. Compare server times only if both trips have one.
    private int CompareOpening(DateTimeOffset opens, DateTimeOffset? scheduled)
        => scheduled is { } start && scheduledOpening is { } other
            ? start.CompareTo(other) : opens.CompareTo(NextWindow.GetValueOrDefault());

    /// <summary>For land gathering the first opening wins, even if a later site has a longer trip.
    /// For the other logs preserve the first departure, including time for preparation.</summary>
    private void TrackWindow(LogEntry entry, DateTimeOffset depart, DateTimeOffset opens, bool rest = false, DateTimeOffset? scheduled = null)
    {
        if (rest && worker is IGatheringLogWorker) landEntries.Add((entry, opens));
        var order = CompareOpening(opens, scheduled);
        if (NextWindow == null || (worker is IGatheringLogWorker
            ? order < 0 || order == 0 && depart < nextDeparture
            : depart < nextDeparture || depart == nextDeparture && opens < NextWindow))
        {
            nextDeparture = depart;
            NextWindow = opens;
            scheduledOpening = scheduled;
            windowEntry = entry;
            windowIsRest = rest;
        }
    }

    /// <summary>Its node opens before the run time limit: worth going back for.</summary>
    private bool InTime((DateTimeOffset Due, DateTimeOffset Opens, IReadOnlyCollection<uint> Items) wait) => !(wait.Opens >= endsAt);

    /// <summary>It is time to go back for a parked entry's node.</summary>
    private bool IsDue((DateTimeOffset Due, DateTimeOffset Opens, IReadOnlyCollection<uint> Items) wait, DateTimeOffset now)
        => InTime(wait) && now >= wait.Due;

    /// <summary>A parked entry's node is due, or will be within this time.</summary>
    private bool DueWithin(TimeSpan time, DateTimeOffset now) => parked.Values.Any(p => IsDue(p, now + time));

    /// <summary>An entry whose window is open, but that the batch that went back couldn't take, is about to go.</summary>
    private bool StillDueNext => stillDue.Count > 0
        && ready.UnorderedItems.Select(r => r.Element).Concat(picked.Select(p => p.Entry)).Any(stillDue.Contains);

    private void RememberBlock(LogEntry entry, string reason) => firstBlock ??= $"{entry.Name} — {reason}";

    private void EndComparison()
    {
        comparing?.Tour.Dispose();
        comparing = null;
    }

    // Take one leg only. After the fight the character may be elsewhere and the rank may have changed.
    private bool ComparingStops(DateTimeOffset now, out LogEntry? preferred)
    {
        preferred = null;
        if (worker is not ITourLogWorker tour || worker.SingleTarget || ready.Count < 2) return false;
        if (tour.Position is not { } position) { EndComparison(); return false; }
        if (comparing == null)
        {
            var stops = ready.UnorderedItems.OrderBy(r => r.Priority).Take(NodeTour.ExactLimit).Select(r => r.Element).ToArray();
            if (tour.Compare(stops, position, now.UtcDateTime) is not { } routes) return false;
            comparing = (routes, stops);
        }
        var (plan, candidates) = comparing.Value;
        if (plan.StartsAt(surveyTerritory, position))
        {
            if (!plan.TryFinish(now.UtcDateTime, out var result)) return true;
            // A known dead end must not win solely because it's local. Retry it later, even if every approach looks blocked.
            var first = result.Order.FirstOrDefault(i => !result.Blocked.Contains(i), result.Order[0]);
            preferred = candidates[first];
        }
        EndComparison();
        return false;
    }

    private (LogEntry? Entry, uint SharedPoint) NextDiscovery(Rank first)
    {
        if (landStops.Count < 2 || ready.Count < 2 || worker.SingleTarget || first.Section == EarlyTrip
            || !landStops.ContainsKey(ready.Peek())) return default;
        var choices = ready.UnorderedItems.Where(r => r.Priority.Section == first.Section && r.Priority.Window == first.Window
            && landStops.ContainsKey(r.Element));
        var shared = NodeChoice.SharedItems(choices.Where(r => landStops[r.Element].Stop.Point != 0)
            .Select(r => (landStops[r.Element].Stop.Point, r.Element.ItemId)));
        var best = choices.MinBy(r =>
        {
            var stop = landStops[r.Element].Stop;
            return (stop.Priority, r.Priority.Cost, -shared.GetValueOrDefault(stop.Point, 1), r.Priority);
        }).Element;
        var point = landStops[best].Stop.Point;
        return (best, shared.GetValueOrDefault(point) > 1 ? point : 0);
    }

    // Only the chosen point needs a fresh check. A long survey can outlive a guide update or a retry.
    private bool StillShared(uint point, Rank rank, LogOpportunity lead, DateTimeOffset now)
    {
        if (lead.Land?.Point != point) return false;
        foreach (var (entry, prior) in ready.UnorderedItems)
        {
            if (prior.Section != rank.Section || prior.Window != rank.Window
                || landStops.GetValueOrDefault(entry).Stop.Point != point) continue;
            if (worker.Recorded(entry) != false) return false;
            var trip = worker.Inspect(entry, now);
            if (trip.Blocked != null || trip.Land?.Point != point || trip.RetryAt > now || trip.ArrivesAt >= endsAt) return false;
            var current = RankOf(entry, trip, now);
            if (current.Section != rank.Section || current.Window != rank.Window) return false;
        }
        return true;
    }

    private (RodVisit? Visit, bool Resurvey) NextRodVisit(Rank first, DateTimeOffset now)
    {
        if (fishingSpots.Count < 2 || ready.Count < 2 || first.Turn == 0 || worker.SingleTarget
            || worker is not IFishingLogWorker guide || !fishingSpots.ContainsKey(ready.Peek())) return default;
        var ranked = ready.UnorderedItems.Where(r => r.Priority.Section == first.Section
                && r.Priority.Turn == first.Turn && fishingSpots.ContainsKey(r.Element))
            .OrderBy(r => r.Priority).Select(r => (r.Element, r.Priority.Cost, fishingSpots[r.Element])).ToArray();
        if (ranked.Length < 2) return default;
        var choice = RodVisit.ForGuide(guide, ranked, now, endsAt, refreshedRodPrices);
        return (choice, choice == null);
    }

    // Keep fishing for the lead. A companion is never retried while waiting for its guide bit, even on a pause.
    private void CheckCatches(DateTimeOffset now, bool finished)
    {
        if (worker is not IFishingLogWorker guide) return;
        for (var i = fishingTogether.Count - 1; i >= 0; i--)
        {
            var (entry, by) = fishingTogether[i];
            if (by == null && !guide.Landed(entry))
            {
                if (finished) fishingTogether.RemoveAt(i);
                continue;
            }
            if (by == null)
            {
                ready.Remove(entry, out _, out _);
                fishingTogether[i] = (entry, by = now + RecordTime);
            }
            if (guide.Recorded(entry) == true) Credit(entry);
            else if (now < by) continue;
            else failed[entry] = L("The game did not confirm this log entry. Check it before retrying.");
            fishingTogether.RemoveAt(i);
        }
    }

    private void Choose(DateTimeOffset now, DateTimeOffset? runUntil)
    {
        if (batcher != null) { ChooseBatch(batcher, now, runUntil); return; }
        // An early trip may already be queued behind ordinary work when its node opens during the survey.
        if ((NextWindow != null && (!windowIsRest || worker is IGatheringLogWorker) && now >= nextDeparture)
            || landEntries.Any(t => t.Opens <= now)) { NewSurvey(); return; }
        var early = ready.TryPeek(out _, out var first) && first.Section == EarlyTrip;
        if (early && NextWindow != null && now < nextDeparture)
        {
            var (stop, localOpen) = landStops.GetValueOrDefault(ready.Peek());
            if (CompareOpening(localOpen ?? first.Window, stop.ScheduledOpen) > 0) { NothingToStart(now, runUntil); return; }
        }
        if (!early && SectionDone(now, runUntil)) return;
        if (ComparingStops(now, out var preferred)) return;
        var discovery = NextDiscovery(first);
        var (rod, resurvey) = NextRodVisit(first, now);
        if (resurvey) { NewSurvey(refreshRodPrices: true); return; }
        preferred ??= discovery.Entry ?? rod?.Lead;
        if (preferred != null ? ready.Remove(preferred, out var entry, out var rank) : ready.TryDequeue(out entry, out rank))
        {
            consumed = true;
            var trip = rod?.Trip;
            if (trip == null && worker.Recorded(entry) == false) trip = worker.Inspect(entry, now);
            if (trip is not { Blocked: null } opportunity || WaitForWindow(entry, opportunity, now, runUntil))
            {
                if (discovery.SharedPoint != 0) NewSurvey();
                return;
            }
            if (worker is IGatheringLogWorker && (RankOf(entry, opportunity, now).Section != rank.Section
                || discovery.SharedPoint != 0 && !StillShared(discovery.SharedPoint, rank, opportunity, now)))
            {
                NewSurvey();
                return;
            }
            if (beforeEntry?.Invoke() is { } busy) { Hold(busy); return; }
            Current = entry;
            phase = Phase.Work;
            workerStopping = stoppingForBags = false;
            confirmedKill = false;
            deadline = now.Add(ActionTime);
            // Until the opening, even a return trip may give way to a point that just became available.
            finishSearchFrom = opportunity.Site is { } site && yieldedSites.Remove(site) ? opportunity.OpensAt ?? now : null;
            StartSection(entry, rank);
            leftovers = worker.InSections;
            if (worker is IGatheringLogWorker gathering && discovery.SharedPoint != 0 && opportunity.Land?.Point == discovery.SharedPoint)
                gathering.BeginVisit(entry, startingGil, discovery.SharedPoint);
            else if (worker is IFishingLogWorker guide && rod is { Companions.Length: > 0 } && rod.Lead == entry)
            {
                foreach (var other in rod.Companions) fishingTogether.Add((other, null));
                guide.BeginVisit(entry, startingGil, rod.Match, rod.Companions);
            }
            else worker.Begin(entry, startingGil);
            Status = worker.Status;
            return;
        }
        NothingToStart(now, runUntil);
    }

    private void StartSection(LogEntry entry, Rank rank)
    {
        // A timed detour doesn't finish the ordinary levels we passed over.
        if (rank.Section is not (OpenNode or EarlyTrip)) begun = Math.Max(begun, LogSection.Of(entry.Level));
    }

    private void NothingToStart(DateTimeOffset now, DateTimeOffset? runUntil)
    {
        // Credit, whereabouts and timed windows can have changed since we populated the queue.
        if (consumed) { NewSurvey(); return; }
        if (NextWindow is { } next && windowEntry is { } timed)
        {
            var when = next.LocalDateTime.ToString("g", Provenance.Core.Logic.Text.Loc.Culture);
            if (next >= runUntil)
            {
                Hold(windowIsRest ? L($"The next try for {timed.Name} would come after your run time limit.")
                    : L($"The next window for {timed.Name} opens at {when} local time, beyond your run time limit."));
                return;
            }
            phase = Phase.Wait;
            checkWindowsAt = now.AddSeconds(30);
            Status = windowIsRest ? L($"Couldn't get {timed.Name} for now. Trying again at {when} local time.")
                : L($"Waiting for {timed.Name}. The next window opens at {when} local time.");
            return;
        }
        if (firstBlock != null) { Hold(firstBlock); return; }
        if (unread > 0 || entries.Count == 0) { Hold(L("The game has not supplied all the log records. Resume to check again.")); return; }
        if (otherExpedition != null) { var ocean = L("Ocean Fishing"); End(L($"Only {ocean} entries remain."), false); return; }
        End(worker.DoneText ?? (worker.SingleTarget ? L("This target is complete.") : L("All entries in this log are complete.")), false);
    }

    private void ChooseBatch(ILogBatchWorker batcher, DateTimeOffset now, DateTimeOffset? runUntil)
    {
        // A parked group fell due since the last survey, or while the candidates are being planned: survey again so it leads the next batch.
        if (parked.Any(p => IsDue(p.Value, now) && dueReady.Concat(picked).All(c => c.Entry != p.Key))) { NewSurvey(); return; }
        if (picked.Count == 0 && dueReady.Count == 0 && retryAlone.Count == 0 && SectionDone(now, runUntil)) return;
        if (picked.Count == 0)
        {
            batchLimit = LogBatch.MaxEntries;
            smallerBatch = null;
            if (batcher.RefreshStock() is { } problem) { Hold(problem); return; }
        }
        // The due group goes before entries retried one at a time.
        if (retryAlone.Count > 0 && dueReady.Count == 0 && picked.Count == 0)
        {
            consumed = true;
            var alone = retryAlone.Dequeue();
            if (worker.Recorded(alone) != false) return;
            var facts = batcher.Probe(alone);
            if (nodeRest.Until(facts.Obtain, now) != null) { ready.Enqueue(alone, FirstOf(alone)); return; } // with the others, later
            var known = outOfReach.Keys.FirstOrDefault(facts.Obtain.Contains) is var gone and not 0 ? outOfReach[gone]
                : soloFailures.TryGetValue(KindOf(alone, facts), out var same) && same.Times >= SoloFailuresBeforeStop ? same.Reason : null;
            if (known != null)
            {
                failed[alone] = known;
                notes.Add(L($"{alone.Name} left out: {known.TrimEnd('.')}."));
                return;
            }
            if (beforeEntry?.Invoke() is { } busy) { Hold(busy); return; }
            // Like any batch, it may hand back for a closed timed node while there is other work to turn to (0.36.1
            // report: an entry tried alone stood 27 minutes by a closed node with seven others still to try).
            StartBatch(batcher, [new LogBatchCandidate(alone, facts)], new Dictionary<LogEntry, Rank>(), now,
                handBack: retryAlone.Count > 0 || ready.Count > 0 || heldBack.Count > 0);
            return;
        }

        if (picked.Count == 0)
        {
            // Due entries first, whatever their rank: a group that went to wait is never left behind by a long queue.
            var seen = new HashSet<LogEntry>();
            foreach (var waiting in dueReady)
                if (seen.Add(waiting.Entry) && worker.Recorded(waiting.Entry) == false) picked.Add(waiting);
            dueReady.Clear();
            // Only one section's entries are planned together: the queue is in the order of the sections. A group going back for its
            // node takes entries of the sections begun along, but never begins the next one.
            var forNode = picked.Count > 0;
            int? from = null;
            while (picked.Count < BatchCandidates && ready.TryPeek(out var entry, out var rank)
                && (from ?? rank.Section) == rank.Section && (!forNode || rank.Section <= begun))
            {
                ready.Dequeue();
                from = rank.Section;
                consumed = true;
                if (seen.Add(entry) && worker.Recorded(entry) == false) picked.Add((entry, rank));
            }
        }
        // Planning each candidate takes a moment: a few per tick, like the survey.
        var start = Stopwatch.GetTimestamp();
        while (probed.Count < picked.Count)
        {
            var (entry, _) = picked[probed.Count];
            probed.Add(new LogBatchCandidate(entry, batcher.Probe(entry)));
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 2) break;
        }
        if (probed.Count < picked.Count) return;

        var due = parked.Where(p => IsDue(p.Value, now)).Select(p => p.Key).ToHashSet();
        var dueItems = due.SelectMany(e => parked[e].Items).ToHashSet();
        var parkedItems = parked.Where(p => !due.Contains(p.Key)).SelectMany(p => p.Value.Items).Concat(nodeRest.Now(now)).ToHashSet();
        // Before a wait for a parked group's node: the entries held back for it get the rest they need, as only then can they go along.
        var restFor = ready.Count > 0 && !restRound || DueWithin(DueAllowance, now) ? null
            : parked.Values.Where(InTime).SelectMany(p => p.Items).Except(nodeRest.Now(now)).ToHashSet();
        var limits = batcher.Limits();
        // Room stays for what the group that goes back makes.
        var restLimits = limits with { Reserve = limits.Reserve + Math.Min(parked.Values.Count(InTime), LogBatch.MaxEntries) };
        var room = !skipSpaceOnce && limits.Tight && !DueWithin(DueAllowance, now) && !StillDueNext
            ? probed.Where(c => c.Facts.MakesRoom(limits)).MaxBy(c => c.Facts.SpaceGain) : null;
        skipSpaceOnce = false;
        if (room != null)
        {
            // Probes can span several frames. Confirm from one fresh balance before committing to this one recipe.
            if (batcher.RefreshStock() is { } problem) { Hold(problem); return; }
            if (worker.Recorded(room.Entry) != false || worker.Inspect(room.Entry, now).Blocked != null
                || !batcher.Probe(room.Entry).MakesRoom(batcher.Limits()))
            {
                skipSpaceOnce = true;
                NewSurvey();
                return;
            }
        }
        else if (sellAfterProbes)
        {
            checkSalesAt = now.AddSeconds(1);
            if (TrySell()) return;
        }
        var choice = room != null ? new LogBatchChoice([room.Entry], [])
            : LogBatch.Choose(probed, limits, due, dueItems, parkedItems, batcher.Zones, restFor, restLimits);
        if (choice.RestOnly) limits = restLimits;
        // The batch crafts in its order: by job, then from low to high level (the ranking only chose which entries go).
        var entries = choice.Entries.Take(batchLimit).OrderBy(e => e.JobId).ThenBy(e => e.Level).ThenBy(e => e.Id).ToList();
        if (entries.Count > 1)
        {
            var joint = batcher.ProbeTogether(entries);
            var limit = limits.LimitReason(joint.NewStackItems.Count, joint.Gil);
            if (joint.Blocked != null || limit != null || FetchesMore(joint)
                || !entries.Any(due.Contains) && joint.Obtain.Any(i => parkedItems.Contains(i) && !(choice.RestOnly && restFor!.Contains(i))))
            {
                // A stack can cover either recipe alone. Try a smaller group next tick, without losing
                // the other entries or probing the whole queue again.
                batchLimit = entries.Count - 1;
                smallerBatch ??= limit;
                return;
            }
        }
        foreach (var (entry, why) in choice.Blocked)
        {
            // Remembered until a resume, like an entry that failed: planning it again each survey would only say the same.
            failed[entry] = why;
            RememberBlock(entry, why);
            parked.Remove(entry);
        }
        var chosen = entries.ToHashSet();
        var startWith = entries.Select(e => probed.First(c => c.Entry == e)).ToList();
        var ranks = new Dictionary<LogEntry, Rank>(picked.Count);
        foreach (var (entry, rank) in picked) ranks.TryAdd(entry, rank);
        if (chosen.Count > 0)
            foreach (var (entry, rank) in picked)
                if (!chosen.Contains(entry) && choice.Blocked.All(b => b.Entry != entry)) ready.Enqueue(entry, due.Contains(entry) ? rank with { Cost = -1 } : rank);
        var lookedAtSome = picked.Count > 0;
        if (chosen.Count == 0)
        {
            if (ready.Count == 0 && !restRound && restFor is { Count: > 0 } && heldBack.Count > 0)
            {
                restRound = true;
                foreach (var (entry, rank) in heldBack) ready.Enqueue(entry, rank);
            }
            heldBack.AddRange(picked.Where(p => !failed.ContainsKey(p.Entry)));
            foreach (var (entry, facts) in probed)
                if (facts.Blocked == null && nodeRest.Until(facts.Obtain, now) is { } again) TrackWindow(entry, again, again, rest: true);
        }
        picked.Clear();
        probed.Clear();
        if (chosen.Count == 0)
        {
            if (ready.Count > 0 || SectionDone(now, runUntil)) return; // more candidates past the first few, or a sale before the wait
            // What this survey found waits for a parked group or can't be made: wait for the group, or say why, rather
            // than survey again straight away.
            if (lookedAtSome) consumed = false;
            NothingToStart(now, runUntil);
            return;
        }
        if (beforeEntry?.Invoke() is { } gear) { Hold(gear); return; }
        if ((smallerBatch ?? choice.LimitReason) is { } reason) notes.Add(reason);
        var forWindow = entries.Where(due.Contains).ToList();
        if (forWindow.Count > 0)
        {
            var when = forWindow.Min(e => parked[e].Opens).LocalDateTime.ToString("g", Provenance.Core.Logic.Text.Loc.Culture);
            notes.Add(L($"Heading back for {Names(forWindow)}: the node opens at {when} local time."));
        }
        // Every due entry has had its turn now: the ones the batch couldn't take (bags, gil, batch limit) are ordinary
        // candidates again, so they never stop this batch for a window that is already being worked on.
        foreach (var entry in due) parked.Remove(entry);
        stillDue.UnionWith(due);
        stillDue.ExceptWith(chosen);
        begun = Math.Max(begun, entries.Max(e => LogSection.Of(e.Level)));
        // Handing back only pays when there is other work to turn to meanwhile. A group going back for its node may hand back too: for a
        // second timed node, or a window it missed. On its way to the first it never does, as it sets off within the run's margin.
        // Entries that only got the rest join the group they were held back for. One held back until its used-up node is up again is other work too.
        StartBatch(batcher, startWith, ranks, now, handBack: ready.Count > 0 || retryAlone.Count > 0 || heldBack.Count > 0 || choice.RestOnly,
            makeRoom: room != null);

        // On the way to a node, what goes along was chosen as it needs nothing from elsewhere. What the bags hold may cover each entry but not
        // all of them.
        bool FetchesMore(LogBatchFacts joint)
        {
            if (!entries.Any(due.Contains)) return false;
            var alone = probed.Where(c => entries.Contains(c.Entry)).Select(c => c.Facts).ToList();
            return !joint.Obtain.IsSubsetOf(alone.SelectMany(f => f.Obtain).ToHashSet()) || joint.FromRetainers && !alone.Any(f => f.FromRetainers);
        }
    }

    /// <summary>
    /// What a failure two entries share says something about: the job that crafts them, and whether the run had to go for materials. A trip that
    /// can't be made is no reason to leave out what can be crafted from the bags.
    /// </summary>
    private static (uint Job, bool ReadyNow, bool Gathers) KindOf(LogEntry entry, LogBatchFacts facts) => (entry.JobId, facts.ReadyNow, facts.Nodes.Count > 0);

    /// <summary>Goes to sell in the middle of the work: for bag space, or after a hunt that gave way.</summary>
    private bool TrySell()
    {
        // The section about to begin counts too, unless the one before it has yet to be sold.
        // The probe may already have taken the entire next section out of the queue.
        var next = leftovers ? -1 : picked.Count > 0 ? picked[0].Rank.Section
            : ready.TryPeek(out _, out var rank) ? rank.Section : -1;
        if (sales?.TryBegin(StillNeeded(next)) != true) return false;
        sectionSale = false;
        phase = Phase.Selling;
        return true;
    }

    /// <summary>
    /// After the last entry of a section that can go now: what is left over is sold before the next one starts. True when a visit began, or
    /// waits for a node that is about to open.
    /// </summary>
    private bool SectionDone(DateTimeOffset now, DateTimeOffset? runUntil)
    {
        if (!leftovers || ready.UnorderedItems.Any(r => r.Priority.Section <= begun)) return false;
        if (selling && DueWithin(DueAllowance, now))
        {
            // The visit would take longer than the few minutes left: the group goes first, and the sale takes what it leaves over as well.
            var (group, wait) = parked.Where(p => InTime(p.Value)).MinBy(p => p.Value.Due);
            var when = wait.Opens.LocalDateTime.ToString("g", Provenance.Core.Logic.Text.Loc.Culture);
            Status = L($"Waiting for {group.Name}. The next window opens at {when} local time.");
            return true;
        }
        // A single catch or gathered item isn't worth a trip of its own: what a late one gave waits for the next section, for low
        // bags or for the last window this run can still reach. A sale that was interrupted is made up for all the same.
        if (batcher == null && !sectionSale && begun == reported
            && (ready.Count > 0 || NextWindow is { } next && !(next >= runUntil))) return false;
        if (worker is IGatheringLogWorker)
        {
            foreach (var section in gatheredSections) ReportSection(section);
            gatheredSections.Clear();
        }
        else if (begun > reported) ReportSection(begun);
        reported = begun;
        leftovers = sectionSale = selling && sales!.TryBegin(StillNeeded(), everything: true);
        if (leftovers) phase = Phase.Selling;
        return leftovers;
    }

    private void ReportSection(int section)
    {
        var (from, to) = LogSection.Levels(section);
        notes.Add(L($"Levels {from} to {to} are done for now."));
    }

    /// <summary>
    /// The recipes whose materials a sale leaves in the bags: the rest of the sections begun and, with <paramref name="next"/>, of the one
    /// about to begin, the entries that wait for a timed node and those still to be tried alone. The other logs need none.
    /// </summary>
    private HashSet<uint> StillNeeded(int next = -1)
    {
        if (batcher == null) return [];
        var needed = batch.Where(e => !recordedInBatch.Contains(e) && !failed.ContainsKey(e))
            .Concat(retryAlone).Concat(parked.Keys).Concat(heldBack.Concat(dueReady).Concat(picked).Select(p => p.Entry));
        return needed.Concat(ready.UnorderedItems.Where(r => r.Priority.Section <= Math.Max(begun, next)).Select(r => r.Element)).Select(e => e.Id).ToHashSet();
    }

    /// <summary>
    /// The batch handed back for a closed timed node: the entries that need one of its items wait until shortly before the
    /// node opens; the others go back into the queue.
    /// </summary>
    private void Park(IReadOnlyList<LogEntry> open, WindowHandBack back)
    {
        var opens = back.Opens;
        var due = opens - back.Lead - DueAllowance;
        var entries = open.Where(e => !batchFacts.TryGetValue(e, out var f) || f.Facts.Obtain.Overlaps(back.Items)).ToList();
        if (entries.Count == 0) entries = open.ToList(); // nothing names the items: keep the whole group together
        foreach (var entry in open.Except(entries))
            ready.Enqueue(entry, RankAgain(entry));
        foreach (var entry in entries)
        {
            parked[entry] = (due, opens, back.Items);
            TrackWindow(entry, due, opens);
        }
        var when = opens.LocalDateTime.ToString("g", Provenance.Core.Logic.Text.Loc.Culture);
        notes.Add(L($"Only closed timed nodes left for {Names(entries)}; the next opens at {when} local time. Working on other entries meanwhile."));
    }

    private void StartBatch(ILogBatchWorker batcher, IReadOnlyList<LogBatchCandidate> candidates, IReadOnlyDictionary<LogEntry, Rank> ranks,
        DateTimeOffset now, bool handBack, bool makeRoom = false)
    {
        var entries = candidates.Select(c => c.Entry).ToList();
        batchFacts.Clear();
        foreach (var c in candidates)
            batchFacts[c.Entry] = (c.Facts, ranks.TryGetValue(c.Entry, out var rank) ? rank : FirstOf(c.Entry));
        batch.Clear();
        batch.AddRange(entries);
        recordedInBatch.Clear();
        Current = entries[0];
        phase = Phase.Work;
        workerStopping = stoppingForBags = stoppingForWindow = false;
        leftovers = consumed = true;
        recordsBy = null;
        deadline = now.Add(ActionTime);
        if (entries.Count > 1) notes.Add(L($"Planning {entries.Count} entries together: {Names(entries)}."));
        spaceCraft = makeRoom ? new SpaceCraft(entries[0].Id) : null;
        batcher.Begin(entries, startingGil, handBack, spaceCraft);
        progress = batcher.Progress;
        heldBefore.Clear();
        foreach (var item in candidates.SelectMany(c => c.Facts.Obtain)) heldBefore[item] = batcher.Held(item);
        Status = worker.Status;
    }

    /// <summary>The batch brought some of the item: an entry that needs it was recorded, or the bags hold more than when it began.</summary>
    private bool GotSome(ILogBatchWorker batcher, uint item)
        => recordedInBatch.Any(e => TakesFrom(e, item)) || heldBefore.TryGetValue(item, out var before) && batcher.Held(item) > before;

    /// <summary>This entry of the batch had to get some of the item.</summary>
    private bool TakesFrom(LogEntry entry, uint item) => batchFacts.TryGetValue(entry, out var f) && f.Facts.Obtain.Contains(item);

    private static string Names(IReadOnlyList<LogEntry> entries)
    {
        var list = string.Join(", ", entries.Take(3).Select(e => e.Name));
        return entries.Count > 3 ? L($"{list} and {entries.Count - 3} more") : list;
    }

    /// <summary>Counts every batch entry the game has recorded; each one gives the batch more time (it is making progress).</summary>
    private void CreditBatch(DateTimeOffset now, bool moreTime)
    {
        foreach (var entry in batch)
        {
            if (recordedInBatch.Contains(entry) || worker.Recorded(entry) != true) continue;
            recordedInBatch.Add(entry);
            nodeRest.Recorded();
            Added++;
            recorded.Add(entry);
            notes.Add(L($"Recorded {entry.Name}."));
            if (moreTime) deadline = now.Add(ActionTime);
        }
    }

    private void WorkBatch(ILogBatchWorker batcher, DateTimeOffset now, bool saleDue)
    {
        CreditBatch(now, moreTime: !workerStopping);
        var crafting = batcher.Crafting;
        var leftOut = batcher.LeftOut;
        var open = batch.Where(e => !recordedInBatch.Contains(e) && !leftOut.ContainsKey(e.Id)).ToList();
        Current = batch.FirstOrDefault(e => e.Id == crafting && crafting != 0) ?? open.FirstOrDefault() ?? Current;
        if (!workerStopping && (open.Count == 0 || spaceCraft?.Withdrawn == true) && !worker.Finished) RequestWorkerStop(now);
        // A parked group's node is about to open: finish the current action and go back for it.
        if (!workerStopping && !worker.Finished && DueWithin(TimeSpan.Zero, now))
        {
            stoppingForWindow = true;
            RequestWorkerStop(now);
        }
        worker.Tick();
        // The last bag check is at the synthesis button. Leave the log before choosing another trip.
        if (spaceCraft?.Withdrawn == true && !worker.Finished && !worker.NeedsReview && worker.Failure == null)
            RequestWorkerStop(now);
        Status = requestedStop ?? requestedPause ?? worker.Status;
        if (worker.NeedsReview)
        {
            var why = worker.Failure ?? L("Check the last action in game before resuming.");
            worker.Cancel();
            if (requestedStop != null) End(why, true);
            else Hold(why);
            return;
        }
        if (!worker.Finished && worker.Failure == null)
        {
            if (now < deadline) return;
            // Hours can go by before the first entry is recorded while scrips are earned for it.
            if (!workerStopping && batcher.Progress is var reached && reached != progress) (progress, deadline) = (reached, now.Add(ActionTime));
            else Stop(L("The current action took too long to finish. Check it in game."), true, true, now);
            return;
        }

        CreditBatch(now, moreTime: false);
        if (WaitsForRecord(batcher, now)) return;
        var failure = worker.Failure;
        var yieldedHunt = worker.PausedAfterHunt;
        if (requestedPause != null && requestedStop == null && yieldedHunt)
        {
            pausedHunt = Current ?? batch[0];
            Hold(L("Paused"));
            return;
        }
        leftOut = batcher.LeftOut.ToDictionary();
        var failedFor = batcher.FailedFor.ToHashSet();
        var failedItems = batcher.FailedItems.ToArray();
        var tryAgain = batcher.TryAgain.ToArray();
        var shortAfterCraft = batcher.ShortAfterCraft;
        var handedBack = batcher.WindowHandBack;
        worker.Cancel();
        if (requestedStop is { } stop) { End(stop, stopProblem); return; }
        if (requestedPause != null) { Hold(L("Paused")); return; }
        if (yieldedHunt && saleDue && (stoppingForBags || resurveyAfterHunt) && TrySell())
        {
            Current = null;
            resurveyAfterHunt = false;
            return;
        }
        if (resurveyAfterHunt)
        {
            resurveyAfterHunt = false;
            Current = null;
            NewSurvey();
            return;
        }

        // What a round of entries tried alone couldn't get counts for that round only: a later batch may have got it.
        if (retryAlone.Count == 0) outOfReach.Clear();
        // Never repeat a credited synthesis. Replan a late shared-ingredient shortage once, alone,
        // so the worker can acquire what earlier recipes spent without replaying the whole batch.
        if (failure == null && batch.Count > 1 && shortAfterCraft.Count > 0)
            foreach (var entry in batch.ToArray())
                if (!recordedInBatch.Contains(entry) && leftOut.ContainsKey(entry.Id)
                    && shortAfterCraft.Contains(entry.Id) && retriedForStock.Add(entry.Id))
                {
                    batch.Remove(entry);
                    retryAlone.Enqueue(entry);
                }
        open = batch.Where(e => !recordedInBatch.Contains(e) && !failed.ContainsKey(e)).ToList();
        foreach (var entry in open)
            if (leftOut.TryGetValue(entry.Id, out var why))
            {
                failed[entry] = why;
                notes.Add(L($"{entry.Name} left out: {why.TrimEnd('.')}."));
            }
        open.RemoveAll(e => leftOut.ContainsKey(e.Id));
        if (failure == null) soloFailures.Clear();
        if (handedBack is { } back && failure == null && open.Count > 0)
        {
            // Not given up here, however often it was empty: the entries that need nothing else fail on it by themselves, and say so.
            foreach (var item in back.UsedUp) nodeRest.Begin(item, GotSome(batcher, item), now);
            Park(open, back);
            AfterBatch();
            return;
        }
        // Stopping to sell or for a parked group's window, a failure on the way out is the stop's, not an entry's.
        var lostSpace = spaceCraft?.Withdrawn == true && failure == null;
        if (lostSpace) skipSpaceOnce = true;
        if (stoppingForBags || stoppingForWindow || lostSpace)
        {
            Current = null;
            checkSalesAt = default;
            NewSurvey();
            return;
        }
        if (failure != null && open.Count > 0)
        {
            // A failure that belongs to some of the entries (a vendor that turned the run away: the entries that need what it
            // sells) leaves those out; the rest go back into the queue and are planned again, without what failed.
            var blamed = open.Where(e => failedFor.Contains(e.Id)).ToList();
            if (blamed.Count > 0)
            {
                // A node this batch used up comes back, and one it couldn't open may be fine later: the entries short of nothing else go again.
                var resting = tryAgain.Where(item => nodeRest.Begin(item, GotSome(batcher, item), now)).ToHashSet();
                var again = resting.Count == 0 ? [] : blamed.Where(e => failedItems.All(item => resting.Contains(item) || !TakesFrom(e, item))).ToList();
                foreach (var entry in again) ready.Enqueue(entry, RankAgain(entry));
                if (again.Count > 0) notes.Add(L($"Couldn't get what {Names(again)} needs for now. Trying again later."));
                if (retryAlone.Count > 0)
                    foreach (var item in failedItems)
                        if (!resting.Contains(item)) outOfReach[item] = failure;
                foreach (var entry in blamed.Except(again))
                {
                    failed[entry] = failure;
                    notes.Add(L($"{entry.Name} left out: {failure.TrimEnd('.')}."));
                }
                foreach (var entry in open.Except(blamed))
                    ready.Enqueue(entry, RankAgain(entry));
                AfterBatch();
                return;
            }
            // The same message on the first retry proves nothing about the other recipes.
            // Each uncredited recipe gets one solo attempt, bounded by the batch size.
            if (open.Count > 1)
            {
                outOfReach.Clear();
                soloFailures.Clear();
                foreach (var entry in open) retryAlone.Enqueue(entry);
                notes.Add(L("Trying the failed batch's entries one at a time."));
            }
            else
            {
                failed[open[0]] = failure;
                notes.Add(L($"{open[0].Name} left out: {failure.TrimEnd('.')}."));
                // Two of a kind failed the same way: the cause is the run's (a missing gearset, no gil), so the others like them aren't tried.
                var kind = KindOf(open[0], batchFacts[open[0]].Facts);
                var last = soloFailures.GetValueOrDefault(kind);
                soloFailures[kind] = (failure, failure == last.Reason ? last.Times + 1 : 1);
            }
            AfterBatch();
            return;
        }
        if (open.Count > 0)
        {
            phase = Phase.Confirm;
            deadline = now + RecordTime;
            Status = L($"Checking the log for {open[0].Name}");
            return;
        }
        AfterBatch();
    }

    /// <summary>
    /// The batch is over, whatever ended it, and the log doesn't show an entry it made yet: it isn't sorted with the ones still to make, or it
    /// would be made a second time. True while the game has time left to record it.
    /// </summary>
    private bool WaitsForRecord(ILogBatchWorker batcher, DateTimeOffset now)
    {
        if (requestedStop != null || worker.PausedAfterHunt) return false;
        var made = batch.Where(e => !recordedInBatch.Contains(e) && batcher.Made.Contains(e.Id)).ToList();
        if (made.Count == 0) return false;
        recordsBy ??= now + RecordTime;
        if (requestedPause != null)
        {
            unshown.AddRange(made);
            return false;
        }
        Status = L($"Checking the log for {made[0].Name}");
        if (now < recordsBy) return true;
        foreach (var entry in made) failed[entry] = L("The game did not confirm this log entry. Check it before retrying.");
        return false;
    }

    /// <summary>After a pause: the log still has time to show what was made just before it.</summary>
    private bool WaitsForUnshown(DateTimeOffset now)
    {
        foreach (var entry in unshown.Where(e => worker.Recorded(e) == true).ToList())
        {
            unshown.Remove(entry);
            Credit(entry);
        }
        if (now >= recordsBy) unshown.Clear();
        if (unshown.Count == 0) return false;
        Status = L($"Checking the log for {unshown[0].Name}");
        return true;
    }

    private void ConfirmBatch(DateTimeOffset now)
    {
        CreditBatch(now, moreTime: false);
        var open = batch.Where(e => !recordedInBatch.Contains(e) && !failed.ContainsKey(e)).ToList();
        if (open.Count > 0 && now < deadline) return;
        foreach (var entry in open) failed[entry] = L("The game did not confirm this log entry. Check it before retrying.");
        AfterBatch();
    }

    private void AfterBatch()
    {
        batch.Clear();
        recordedInBatch.Clear();
        AfterEntry();
    }

    private void Credit(LogEntry entry)
    {
        if (worker is IGatheringLogWorker)
        {
            var section = LogSection.Of(entry.Level);
            // Report confirmed levels once. A timed detour does not move the ordinary route's sale boundary.
            if (creditedSections.Add(section)) gatheredSections.Add(section);
        }
        Added++;
        recorded.Add(entry);
        later.Remove(entry);
    }

    private void CheckOtherWindows(IGatheringLogWorker land, LogEntry current, DateTimeOffset now)
    {
        if (landEntries.Count < 2 || now < checkAlternativesAt || now >= finishSearchFrom) return;
        checkAlternativesAt = now.AddSeconds(1);
        if (land.WaitingAt is not { } here || yieldedSites.Contains(here)) return;
        // The survey predates travel. Recheck a slice, including ordinary entries and retries now due.
        // Another item at the same empty spawn is not another destination.
        var start = Stopwatch.GetTimestamp();
        for (var n = 0; n < Math.Min(48, landEntries.Count); n++)
        {
            if (n > 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 2) break;
            var entry = landEntries[nextAlternative].Entry;
            nextAlternative = (nextAlternative + 1) % landEntries.Count;
            // The old journey may have missed an open window that is now in range.
            // Only the explicit retry delay survives a change of position.
            if (entry == current || (later.TryGetValue(entry, out var retry) && retry.At > now) || land.Recorded(entry) != false) continue;
            var trip = land.Inspect(entry, now);
            if (trip.Site == null || trip.Site == here || trip.Blocked != null || trip.OpensAt > now
                || trip.RetryAt > now || trip.ArrivesAt >= endsAt || trip.ClosesAt <= now) continue;
            yieldedSites.Add(here);
            land.DeferVisit();
            return;
        }
    }

    private IEnumerable<LogEntry> AvailableDiscoveries(DateTimeOffset now)
    {
        foreach (var (candidate, rank) in ready.UnorderedItems)
            if (rank.Section != EarlyTrip || (landStops.GetValueOrDefault(candidate).LocalOpen ?? rank.Window) <= now)
                yield return candidate;

        // A missing slot may finish its retry delay while we gather another item at this node.
        // It skipped inspection during the survey. Check it now, then the worker checks the live slot.
        if (later.Count == 0) yield break;
        foreach (var (candidate, opens) in landEntries)
        {
            if (candidate == Current || opens is not { } at || at > now
                || !later.TryGetValue(candidate, out var retry) || retry.At != at || worker.Recorded(candidate) != false) continue;
            var trip = worker.Inspect(candidate, now);
            if (trip.Blocked == null && !(trip.OpensAt > now || trip.RetryAt > now || trip.ClosesAt <= now))
                yield return candidate;
        }
    }

    private void Work(DateTimeOffset now, bool saleDue)
    {
        if (batcher != null) { WorkBatch(batcher, now, saleDue); return; }
        bool CanContinueVisit() => !workerStopping && now < deadline && !worker.Finished && !worker.NeedsReview && worker.Failure == null;
        var entry = Current!;
        // A stun or an interruption during defence can hide the log after it has already credited the kill.
        if (!confirmedKill && (!workerStopping || worker.TrackKillCredit) && worker.Recorded(entry) == true)
        {
            if (worker is IGatheringLogWorker gathering && !saleDue && (ready.Count != 0 || later.Count != 0) && CanContinueVisit()
                && gathering.ContinueAtNode(AvailableDiscoveries(now)) is { } next)
            {
                Credit(entry);
                if (ready.Remove(next, out _, out var rank)) StartSection(next, rank);
                Current = next;
                Status = worker.Status;
                return;
            }
            confirmedKill = worker.TrackKillCredit;
            if (!worker.Finished) RequestWorkerStop(now);
        }
        worker.Tick();
        Status = requestedStop ?? requestedPause ?? worker.Status;
        if (fishingTogether.Count > 0) CheckCatches(now, worker.Finished || worker.Failure != null || worker.NeedsReview);
        if (worker is IGatheringLogWorker land && CanContinueVisit()) CheckOtherWindows(land, entry, now);
        var review = worker.NeedsReview;
        if (!review && !worker.Finished && worker.Failure == null)
        {
            if (now >= deadline) Stop(L("The current action took too long to finish. Check it in game."), true, true, now);
            return;
        }

        var failure = worker.Failure;
        var windowClosed = worker.WindowClosed;
        var credited = confirmedKill || (!review || worker.TrackKillCredit) && worker.Recorded(entry) == true;
        var yieldedHunt = worker.PausedAfterHunt;
        if (!review && requestedPause != null && requestedStop == null && yieldedHunt)
        {
            pausedHunt = entry;
            Hold(L("Paused"));
            return;
        }
        worker.Cancel();
        if (credited) Credit(entry);
        // The game can credit the last kill before defence fails. A new survey would skip this entry.
        if (review)
        {
            var why = failure ?? L("Check the last action in game before resuming.");
            if (requestedStop != null) End(why, true);
            else Hold(why);
            return;
        }
        if (requestedStop is { } stop) { End(stop, stopProblem); return; }
        if (requestedPause != null) { Hold(L("Paused")); return; }
        if (worker.SingleTarget) { End(failure ?? Status, failure != null); return; }
        if (yieldedHunt && saleDue && (stoppingForBags || resurveyAfterHunt) && TrySell())
        {
            Current = null;
            resurveyAfterHunt = false;
            return;
        }
        if (resurveyAfterHunt)
        {
            resurveyAfterHunt = false;
            Current = null;
            NewSurvey();
            return;
        }
        if (credited) { AfterEntry(); return; }
        if (stoppingForBags && failure == null)
        {
            Current = null;
            checkSalesAt = default;
            NewSurvey();
            return;
        }
        if (windowClosed && failure == null) { Current = null; NewSurvey(); return; }
        if (failure != null)
        {
            var times = later.GetValueOrDefault(entry).Times + 1;
            if (worker.TryLater && times < TryLaterTimes)
            {
                var delay = (worker as IGatheringLogWorker)?.RetryDelay ?? TryLaterAfter;
                later[entry] = (now + delay, times);
                notes.Add(L($"{failure.TrimEnd('.')}. Trying {entry.Name} again later."));
            }
            else
            {
                later.Remove(entry);
                failed[entry] = failure;
            }
            AfterEntry();
            return;
        }
        phase = Phase.Confirm;
        deadline = now + RecordTime;
        Status = L($"Checking the log for {entry.Name}");
    }

    private void AfterEntry()
    {
        Current = null;
        checkSalesAt = default;
        if (rankAfterTravel || fishingTogether.Count != 0) NewSurvey();
        else { phase = Phase.Choose; Status = L("Checking the next entry"); }
    }

    private void RequestWorkerStop(DateTimeOffset now)
    {
        if (workerStopping) return;
        workerStopping = true;
        deadline = now.AddMinutes(3);
        // The game can credit the last entry several seconds before synthesis finishes.
        // Another batch, a timed node or a sale needs the character free to travel.
        if (batcher != null && !Pausing) batcher.RequestHandoff();
        else worker.RequestStop();
    }

    public void Pause(DateTimeOffset now)
    {
        if (!Active || Paused || Pausing) return;
        if (phase == Phase.Selling) { sales!.Cancel(); Hold(sales.Failure ?? L("Paused")); return; }
        if (phase == Phase.Confirm)
        {
            recordsBy = deadline;
            unshown.AddRange(batcher == null ? [Current!] : batch.Where(e => !recordedInBatch.Contains(e) && !failed.ContainsKey(e)));
        }
        if (phase != Phase.Work) { Hold(L("Paused")); return; }
        requestedPause = L("Pausing after the current action");
        RequestWorkerStop(now);
    }

    public void Resume(DateTimeOffset now)
    {
        if (!Paused) return;
        failed.Clear();
        retryAlone.Clear();
        outOfReach.Clear();
        retriedForStock.Clear();
        nodeRest.Clear();
        later.Clear();
        yieldedSites.Clear();
        stillDue.Clear();
        soloFailures.Clear();
        if (pausedHunt is { } entry)
        {
            pausedHunt = null;
            resurveyAfterHunt = true;
            Current = entry;
            worker.ResumeHuntCheck();
            phase = Phase.Work;
            deadline = now.AddMinutes(3);
            return;
        }
        resurveyAfterHunt = false;
        checkSalesAt = default;
        NewSurvey();
    }

    public void Stop(string reason, bool problem, bool immediately, DateTimeOffset now)
    {
        if (!Active) return;
        if (phase == Phase.Work && !immediately)
        {
            if (requestedStop != null) return;
            requestedStop = reason;
            stopProblem = problem;
            RequestWorkerStop(now);
            return;
        }
        if (phase == Phase.Work || pausedHunt != null) worker.Cancel();
        pausedHunt = null;
        if (phase == Phase.Selling) sales!.Cancel();
        End(reason, problem);
    }

    private void Hold(string reason)
    {
        EndComparison();
        phase = Phase.Paused;
        Current = null;
        requestedPause = requestedStop = null;
        Status = reason;
    }

    private void End(string reason, bool problem)
    {
        EndComparison();
        phase = Phase.Ended;
        Current = null;
        requestedPause = requestedStop = null;
        Problem = problem;
        Status = reason;
    }
}
