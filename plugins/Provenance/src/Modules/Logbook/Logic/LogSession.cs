using System;
using System.Collections.Generic;
using System.Diagnostics;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Logic;

/// <summary>One visit to sell this run's spare output, between log entries.</summary>
internal interface ILogSaleVisit
{
    bool TryBegin();
    void Tick();
    void Cancel();
    bool Finished { get; }
    string? Failure { get; }
    string Status { get; }
}

/// <summary>Finds reachable missing records, lends the character to one worker, then checks the game's record again.</summary>
internal sealed class LogSession(ILogWorker worker, IReadOnlyList<LogEntry> entries, int startingGil,
    bool rankAfterTravel = false, Func<string?>? beforeEntry = null, ILogSaleVisit? sales = null)
{
    private enum Phase { Survey, Choose, Work, Confirm, Wait, Selling, Paused, Ended }

    internal const int SellBelowFreeSlots = 10;

    private readonly PriorityQueue<LogEntry, (bool OpensLater, double Cost, int Level, uint Job, uint Id)> ready = new();
    private readonly Dictionary<LogEntry, string> failed = [];
    private Phase phase;
    private uint surveyTerritory;
    private int index, unread;
    private bool consumed, workerStopping, stoppingForBags, stopProblem;
    private string? firstBlock, otherExpedition, requestedPause, requestedStop;
    private DateTimeOffset deadline, checkWindowsAt, nextDeparture, checkSalesAt;
    private DateTimeOffset? firstOpening;
    private LogEntry? windowEntry, pausedHunt;
    private bool resurveyAfterHunt;

    public bool Active => phase != Phase.Ended;
    public bool Paused => phase == Phase.Paused;
    public bool Pausing => requestedPause != null || requestedStop != null;
    public bool Problem { get; private set; }
    public string Status { get; private set; } = L("Checking missing entries");
    public LogEntry? Current { get; private set; }
    public int Added { get; private set; }
    public DateTimeOffset? NextWindow { get; private set; }

    public static string? InventoryBlocker(int freeSlots, int reserve) => freeSlots <= reserve
        ? L($"Your inventory has {reserve} or fewer free slots.") : null;

    public void Tick(DateTimeOffset now, uint territory, DateTimeOffset? runUntil = null, string? securityStop = null,
        bool sellOutputs = false, int freeSlots = int.MaxValue)
    {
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
            case Phase.Confirm:
                if (worker.Recorded(Current!) == true) { Added++; AfterEntry(); }
                else if (now >= deadline)
                {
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
                else if (sales.Finished) NewSurvey();
                break;
        }
    }

    private void CheckInventory(DateTimeOffset now, string? securityStop, bool sellOutputs, int freeSlots)
    {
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
            if (securityStop != null || now >= checkSalesAt)
            {
                checkSalesAt = now.AddSeconds(1);
                if (sales.TryBegin()) { phase = Phase.Selling; return; }
            }
        }
        if (securityStop != null) Stop(securityStop, true, false, now);
    }

    private void NewSurvey()
    {
        index = unread = 0;
        firstBlock = otherExpedition = null;
        consumed = false;
        NextWindow = null;
        firstOpening = null;
        windowEntry = null;
        ready.Clear();
        phase = Phase.Survey;
        Status = L("Checking missing entries");
    }

    private void Survey(DateTimeOffset now, DateTimeOffset? runUntil)
    {
        // Several thousand records, some with weather forecasts. Yield to the game between small batches.
        var start = Stopwatch.GetTimestamp();
        for (var n = 0; index < entries.Count && n < 48; n++)
        {
            var entry = entries[index++];
            switch (worker.Recorded(entry))
            {
                case false:
                    if (entry.Expedition != null) otherExpedition ??= entry.Expedition;
                    else if (failed.TryGetValue(entry, out var reason)) RememberBlock(entry, reason);
                    else Rank(entry, worker.Inspect(entry, now), now, runUntil);
                    break;
                case null: unread++; break;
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
        if (opportunity.OpensAt is { } opens && opens > now && (firstOpening == null || opens < firstOpening))
            firstOpening = opens;
        if (!WaitForWindow(entry, opportunity, now, runUntil))
            ready.Enqueue(entry, (opportunity.OpensAt > now, opportunity.TravelCost, entry.Level, entry.JobId, entry.Id));
    }

    private bool WaitForWindow(LogEntry entry, LogOpportunity opportunity, DateTimeOffset now, DateTimeOffset? runUntil)
    {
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
        if (NextWindow == null || depart < nextDeparture || depart == nextDeparture && opens < NextWindow)
        {
            nextDeparture = depart;
            NextWindow = opens;
            windowEntry = entry;
        }
        return true;
    }

    private void RememberBlock(LogEntry entry, string reason) => firstBlock ??= $"{entry.Name} — {reason}";

    private void Choose(DateTimeOffset now, DateTimeOffset? runUntil)
    {
        if (ready.TryDequeue(out var entry, out _))
        {
            consumed = true;
            if (worker.Recorded(entry) != false) return;
            var opportunity = worker.Inspect(entry, now);
            if (opportunity.OpensAt > now && firstOpening <= now) { NewSurvey(); return; }
            if (opportunity.Blocked != null || WaitForWindow(entry, opportunity, now, runUntil)) return;
            if (beforeEntry?.Invoke() is { } busy) { Hold(busy); return; }
            Current = entry;
            phase = Phase.Work;
            workerStopping = stoppingForBags = false;
            deadline = now.AddHours(2);
            worker.Begin(entry, startingGil);
            Status = worker.Status;
            return;
        }
        // Credit, whereabouts and timed windows can have changed since we populated the queue.
        if (consumed) { NewSurvey(); return; }
        if (NextWindow is { } next && windowEntry is { } timed)
        {
            var when = next.LocalDateTime.ToString("g", Provenance.Core.Logic.Text.Loc.Culture);
            if (next >= runUntil) { Hold(L($"The next window for {timed.Name} opens at {when} local time, beyond your run time limit.")); return; }
            phase = Phase.Wait;
            checkWindowsAt = now.AddSeconds(30);
            Status = L($"Waiting for {timed.Name}. The next window opens at {when} local time.");
            return;
        }
        if (firstBlock != null) { Hold(firstBlock); return; }
        if (unread > 0 || entries.Count == 0) { Hold(L("The game has not supplied all the log records. Resume to check again.")); return; }
        if (otherExpedition != null) { var ocean = L("Ocean Fishing"); End(L($"Only {ocean} entries remain."), false); return; }
        End(L("All entries in this log are complete."), false);
    }

    private void Work(DateTimeOffset now, bool saleDue)
    {
        var entry = Current!;
        if (!workerStopping && worker.Recorded(entry) == true && !worker.Finished) RequestWorkerStop(now);
        worker.Tick();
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
            if (now >= deadline) Stop(L("The current action took too long to finish. Check it in game."), true, true, now);
            return;
        }

        var failure = worker.Failure;
        var windowClosed = worker.WindowClosed;
        var credited = worker.Recorded(entry) == true;
        var yieldedHunt = worker.PausedAfterHunt;
        if (requestedPause != null && requestedStop == null && yieldedHunt)
        {
            pausedHunt = entry;
            Hold(L("Paused"));
            return;
        }
        worker.Cancel();
        if (credited) Added++;
        if (requestedStop is { } stop) { End(stop, stopProblem); return; }
        if (requestedPause != null) { Hold(L("Paused")); return; }
        if (yieldedHunt && saleDue && (stoppingForBags || resurveyAfterHunt) && sales?.TryBegin() == true)
        {
            Current = null;
            resurveyAfterHunt = false;
            phase = Phase.Selling;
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
            failed[entry] = failure;
            AfterEntry();
            return;
        }
        phase = Phase.Confirm;
        deadline = now.AddSeconds(8);
        Status = L($"Checking the log for {entry.Name}");
    }

    private void AfterEntry()
    {
        Current = null;
        checkSalesAt = default;
        if (rankAfterTravel) NewSurvey();
        else { phase = Phase.Choose; Status = L("Checking the next entry"); }
    }

    private void RequestWorkerStop(DateTimeOffset now)
    {
        if (workerStopping) return;
        workerStopping = true;
        deadline = now.AddMinutes(3);
        worker.RequestStop();
    }

    public void Pause(DateTimeOffset now)
    {
        if (!Active || Paused || Pausing) return;
        if (phase == Phase.Selling) { sales!.Cancel(); Hold(sales.Failure ?? L("Paused")); return; }
        if (phase != Phase.Work) { Hold(L("Paused")); return; }
        requestedPause = L("Pausing after the current action");
        RequestWorkerStop(now);
    }

    public void Resume(DateTimeOffset now)
    {
        if (!Paused) return;
        failed.Clear();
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
        phase = Phase.Paused;
        Current = null;
        requestedPause = requestedStop = null;
        Status = reason;
    }

    private void End(string reason, bool problem)
    {
        phase = Phase.Ended;
        Current = null;
        requestedPause = requestedStop = null;
        Problem = problem;
        Status = reason;
    }
}
