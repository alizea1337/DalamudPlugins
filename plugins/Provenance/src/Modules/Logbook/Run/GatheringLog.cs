using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Timing;
using Provenance.Core.Workers.Gathering;
using Provenance.Modules.Logbook.Data;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Run;

internal sealed unsafe class GatheringLog(CoreContext core) : ILogDiscipline, IGatheringLogWorker
{
    private static readonly IReadOnlySet<uint> NoCollectables = new HashSet<uint>();
    private readonly Gatherer gatherer = new(core, (message, _) => DebugLog.Write(LogbookRun.Key, message)) { LeaveRatherThanRetry = true };
    private GatheringSurvey? survey;
    private DateTimeOffset surveyUntil;
    private ulong surveyCharacter;
    private uint surveyZone;
    private LogEntry? current;
    private uint nodeItem;
    private GatheringSite site;
    private int startingCount;
    private bool visitedNode, gained, stopping;
    private DateTimeOffset nextCheck;
    private GatheringDeparture? departure;
    private string? pendingFailure;
    /// <summary>The node groups that failed this run, by entry: another try goes to another place when there is one.</summary>
    private readonly Dictionary<uint, HashSet<uint>> failedGroups = [];
    /// <summary>When each entry last failed in this run, on the schedule's clock.</summary>
    private readonly Dictionary<uint, DateTimeOffset> lastFailed = [];

    public static CatalogPart GameData => CatalogPart.Of(GatheringBookReader.Read);

    public IReadOnlyList<LogEntry> Entries(GameCatalog catalog) => catalog.Part<GatheringBook>().ForJobs(core.Config.LogbookGatheringJobs);

    public string Status { get; private set; } = "";
    public bool Finished { get; private set; } = true;
    public string? Failure => Finished || NeedsReview ? pendingFailure : null;
    public bool NeedsReview { get; private set; }
    public bool InSections => true;
    public string? DoneText => LogJobs.DoneText(core.Config.LogbookGatheringJobs);
    public string? TakeRepairProblem() => gatherer.TakeRepairProblem();
    public bool WindowClosed { get; private set; }
    public bool TryLater { get; private set; }
    public TimeSpan? RetryDelay { get; private set; }
    private static readonly TimeSpan BusyLimit = TimeSpan.FromSeconds(30);
    private DateTimeOffset? busySince;
    public bool OwnsOutput(LogOutputAction action, uint itemId)
    {
        if (action != LogOutputAction.Gather || current == null || gained) return false;
        var selected = gatherer.ClickedItem;
        return selected != 0 && (itemId == selected || (selected == nodeItem && itemId == current.ItemId));
    }

    public bool? Recorded(LogEntry entry)
        => LogbookCharacter.Ready && entry.Id is > 0 and < 10_000 && QuestManager.Addresses.Instance.Value != 0
            && QuestManager.Instance() != null && QuestManager.MemberFunctionPointers.IsGatheringItemGathered != null
            ? QuestManager.IsGatheringItemGathered((ushort)entry.Id) : null;

    public LogEntry? ContinueAtNode(IEnumerable<LogEntry> candidates)
    {
        if (stopping || current == null || !LogbookCharacter.Ready || core.Plans.Catalog is not { } catalog) return null;
        gatherer.ObserveNode();
        if (nodeItem != current.ItemId || gatherer.OtherDiscoveries is not { } offer
            || site.Territory != Services.ClientState.TerritoryType || site.JobId != GameState.CurrentJob) return null;

        var book = catalog.Part<GatheringBook>();
        var level = GameState.JobLevel(site.JobId);
        var perception = GameState.LiveStats(Discipline.Land)[1];
        foreach (var entry in candidates)
        {
            // Failed groups influence travel. For entries past their retry delay we can see the slot directly.
            if (!offer.Items.Contains(entry.ItemId)) continue;
            if (!GatheringBook.CanShare(entry, book[entry.Id], site, offer, catalog.GatherPoints(entry.ItemId), level, perception, ItemUnlocks.IsLearned)
                || Recorded(entry) != false || !gatherer.ContinueVisit(entry.ItemId)) continue;
            current = entry;
            nodeItem = entry.ItemId;
            gained = false;
            startingCount = GameState.GatheredInBags(entry.ItemId);
            nextCheck = default;
            Status = L($"Gathering {entry.Name}");
            return entry;
        }
        return null;
    }

    public (uint Territory, uint Group)? WaitingAt => !stopping && site.Timed && LogbookCharacter.Ready
        && !Scene.Busy && gatherer.WaitingAtEmptySite ? (site.Territory, site.BaseId) : null;

    public TimeSpan OpeningLeft
    {
        get
        {
            var now = GameState.ScheduleNow;
            return TimedNodeWindows.Closes(site.Mask, now) - now;
        }
    }

    public bool Rechecking(LogEntry entry)
    {
        var at = GameState.ScheduleNow;
        return survey?.Inspect(entry, at) is { Site: { } point, Opportunity.OpensAt: { } opens } && TimedNodeWindows.IsRecheck(point.Mask, opens, at);
    }

    public void DeferVisit()
    {
        gatherer.TimedWindows.RetryUnconfirmed(site.Territory, site.BaseId, site.Mask, GameState.ScheduleNow);
        WindowClosed = true;
        RequestStop();
    }

    public LogOpportunity Inspect(LogEntry entry, DateTimeOffset now)
    {
        if (!LogbookCharacter.Ready || core.Plans.Catalog is not { } catalog) return new LogOpportunity(Blocked: L("Waiting for your character."));
        if (survey == null || now >= surveyUntil || surveyCharacter != Services.PlayerState.ContentId || surveyZone != Services.ClientState.TerritoryType)
        {
            survey = new GatheringSurvey(core, catalog, failedGroups, gatherer.TimedWindows);
            surveyUntil = now.AddSeconds(1);
            surveyCharacter = Services.PlayerState.ContentId;
            surveyZone = Services.ClientState.TerritoryType;
        }
        var at = GameState.ScheduleNow;
        var (trip, point) = survey.Inspect(entry, at);
        // LogSession's limits, retries and departure countdowns all run on the local clock.
        return trip with
        {
            Site = point is { } p ? (p.Territory, p.BaseId) : null,
            OpensAt = ScheduleClock.Translate(trip.OpensAt, at, now),
            DepartsAt = ScheduleClock.Translate(trip.DepartsAt, at, now),
            ArrivesAt = ScheduleClock.Translate(trip.ArrivesAt, at, now),
            ClosesAt = ScheduleClock.Translate(trip.ClosesAt, at, now),
        };
    }

    public void Begin(LogEntry entry, int startingGil)
    {
        pendingFailure = null;
        RetryDelay = null;
        NeedsReview = WindowClosed = TryLater = visitedNode = gained = stopping = false;
        busySince = null;
        Finished = true;
        Status = L($"Gathering {entry.Name}");
        if (Recorded(entry) is not false || core.Plans.Catalog is not { } catalog) return;
        if (gatherer.NodeWindowOpen) { NeedsReview = true; pendingFailure = L("Close the gathering window before starting Logbook."); return; }
        var now = GameState.ScheduleNow;
        var (opportunity, chosen) = new GatheringSurvey(core, catalog, failedGroups, gatherer.TimedWindows).Inspect(entry, now);
        if (chosen == null) { pendingFailure = opportunity.Blocked; return; }
        if (opportunity.DepartsAt > now) { WindowClosed = true; return; }
        site = chosen.Value;
        var here = Services.ClientState.TerritoryType;
        if (site.Territory != here)
        {
            var teleport = Teleporter.NearestTo(site.Territory, site.Position) ?? Teleporter.AethernetRoute(site.Territory)?.Main;
            if (teleport != null && teleport.TerritoryId != here && !Teleporter.Payment.CanPay(teleport.GilCost, GameState.BagCount(1)))
            { pendingFailure = L($"You need {teleport.GilCost:N0} gil for this teleport."); return; }
        }
        current = entry;
        var discovery = catalog.Part<GatheringBook>()[entry.Id];
        nodeItem = discovery.NodeItemId;
        startingCount = GameState.GatheredInBags(entry.ItemId);
        nextCheck = default;
        var target = new GatherTarget(discovery.NodeItemId, site.Timed ? Supply.GatherTimed : Supply.Gather, 1, 1);
        gatherer.Begin([target], _ => Recorded(entry) == false ? 1 : 0, () => NoCollectables,
            visit: new GatherVisit(site.BaseId, site.Territory, site.Position, discovery.NodeItemId != entry.ItemId, opportunity.OpensAt));
        Finished = false;
    }

    public void Tick()
    {
        if (Finished || current == null) return;
        var now = DateTimeOffset.UtcNow;
        if (stopping) { CloseNode(now); return; }
        if (!LogbookCharacter.Ready) { busySince = null; return; }
        // A single discovery can claim only its first gain. A late notebook update must not
        // let a manual swing on the same slot become part of this run's sale.
        if (!gained && gatherer.ClickedItem == nodeItem && GameState.GatheredInBags(current.ItemId) > startingCount)
            gained = true;
        if (!gained) gatherer.ObserveVisitClick();
        if (Scene.Busy)
        {
            gatherer.ObserveNode();
            busySince ??= now;
            if (now - busySince > BusyLimit) { pendingFailure = L("The game stayed busy at the node."); RequestStop(); }
            return;
        }
        busySince = null;
        visitedNode |= gatherer.OwnsNode;
        // Bags and the window can update before the notebook. Give its entry up to three seconds
        // without another click or trip. LogSession still checks for credit every frame.
        if (gatherer.AwaitingVisitResult)
        {
            gatherer.ObserveNode();
            nextCheck = default;
            return;
        }
        if (now >= nextCheck)
        {
            nextCheck = now.AddMilliseconds(300);
            // A fresh item from this visit ends the physical attempt. Only the game's notebook can award credit.
            if (gained || Recorded(current) == true || (visitedNode && GameState.GatheredInBags(current.ItemId) > startingCount))
            { RequestStop(); return; }
            var need = core.Plans.Catalog!.Part<GatheringBook>()[current.Id].Perception;
            if (need > 0 && GameState.CurrentJob == site.JobId && GameState.LiveStats(Discipline.Land)[1] < need)
            { pendingFailure = L($"Requires {need} Perception."); RequestStop(); return; }
        }
        gatherer.Tick();
        Status = gatherer.Status;
        if (gatherer.NeedsReview)
        {
            NeedsReview = Finished = true;
            pendingFailure = gatherer.Failure;
            current = null;
        }
        else if (gatherer.Failure is { } why)
        {
            pendingFailure = why;
            var retryable = gatherer.TryAgain.Count > 0;
            var failedAt = GameState.ScheduleNow;
            var retry = site.AfterFailure(retryable, gatherer.SlotMissing, lastFailed.TryGetValue(current.Id, out var last) ? last : null,
                gatherer.TimedWindows, failedAt);
            lastFailed[current.Id] = failedAt;
            RetryDelay = retry.Delay;
            if (retry.AvoidGroup) Failed(current.Id, site.BaseId);
            // Another place to gather it that hasn't been tried is worth another go, whatever was wrong with this one.
            TryLater = retryable || new GatheringSurvey(core, core.Plans.Catalog!, failedGroups, gatherer.TimedWindows)
                .Inspect(current, GameState.ScheduleNow).Site is { } next && !failedGroups[current.Id].Contains(next.BaseId);
            RequestStop();
        }
        else if (gatherer.VisitEnded) { WindowClosed = true; RequestStop(); }
        else if (gatherer.Waiting && site.Timed
            && site.AfterVisit(gatherer.UsedUp, gatherer.TimedWindows, GameState.ScheduleNow) is { Over: true } end)
        {
            WindowClosed = true;
            if (end.Tried)
            {
                pendingFailure = L("The gathering point was used up without a new log entry.");
                TryLater = true; // after the usual rest: another source can be open now, but GP is short and others want a turn
            }
            RequestStop();
        }
    }

    private void Failed(uint entry, uint group)
    {
        if (!failedGroups.TryGetValue(entry, out var groups)) failedGroups[entry] = groups = [];
        groups.Add(group);
    }

    public IEnumerable<string> Describe() => Finished ? [] : gatherer.Describe();

    public void RequestStop()
    {
        if (Finished || stopping) return;
        stopping = true;
        var now = DateTimeOffset.UtcNow;
        departure = gatherer.StopAtNode(now);
        Status = L("Leaving the gathering point");
        CloseNode(now);
    }

    private void CloseNode(DateTimeOffset now)
    {
        var action = departure == null ? LeaveGathering.Done : Gatherer.LeaveNode(departure, now);
        if (action is not (LeaveGathering.Done or LeaveGathering.NeedsReview)) return;
        if (action == LeaveGathering.NeedsReview) { NeedsReview = true; pendingFailure = GatheringDeparture.ManualClose; }
        Finished = true;
        current = null;
        departure = null;
    }

    public void Cancel()
    {
        if (!Finished && !stopping) gatherer.Stop();
        departure = null;
        current = null;
        Finished = true;
    }

    public void Reset()
    {
        Cancel();
        survey = null;
        failedGroups.Clear();
        lastFailed.Clear();
    }
}
