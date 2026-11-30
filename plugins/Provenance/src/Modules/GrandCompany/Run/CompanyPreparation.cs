using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using Provenance.Core.Workers.Fishing;
using Provenance.Core.Workers.Gathering;
using Provenance.Modules.GrandCompany.Game;
using Provenance.Modules.GrandCompany.Logic;

namespace Provenance.Modules.GrandCompany.Run;

/// <summary>One expedition's independent production queue. Its parent owns the activity and the officer visit.</summary>
internal sealed partial class CompanyPreparation
{
    private enum Step { Idle, Plan, Exchange, Learn, Shop, Hunt, Gather, Fish, ReelIn, Travel, Craft, Finished }

    private readonly CoreContext core;
    private readonly Crafter crafter;
    private readonly Gatherer gatherer;
    private readonly Shopper shopper;
    private readonly Hunter hunter;
    private readonly BookBuyer exchange;
    private readonly Homecoming travel;
    private Fisher? fisher;
    private Step step;
    private IReadOnlyList<CompanyRequest> requests = [];
    private IReadOnlyList<CraftJob> jobs = [];
    private List<GatherTarget> fieldWork = [];
    private HashSet<uint> keep = [];
    private readonly Dictionary<uint, GatherTarget> reductions = [];
    private readonly Dictionary<uint, string> blocked = [];
    private IReadOnlyDictionary<uint, string> skipped = new Dictionary<uint, string>();
    private readonly Dictionary<uint, int> targetCounts = [];
    private uint reading;
    private bool readSent, pauseRequested;
    private DateTime deadline, nextSafety;
    private long startGil;
    private string? fieldProblem;

    public CompanyPreparation(CoreContext core)
    {
        this.core = core;
        crafter = new Crafter(core, Log);
        gatherer = new Gatherer(core, Log);
        shopper = new Shopper(core, Log, GilLeft);
        hunter = new Hunter(core, Log);
        exchange = new BookBuyer(core, Log);
        travel = new Homecoming(core, Log);
    }

    public bool Finished => step == Step.Finished;
    public bool Paused { get; private set; }
    public bool NeedsReview { get; private set; }
    public string? Failure { get; private set; }
    public string Status { get; private set; } = "";
    private GameCatalog Catalog => core.Plans.Catalog!;
    private static int InBags(uint id) => GameState.BagCount(id, false) + GameState.BagCount(id, true);
    private static void Log(string text, bool problem) => DebugLog.Write("grandcompany", (problem ? "[!] " : "") + text);
    private long? GilLeft() => core.Config.Security.MaxGilPerRun <= 0 ? null :
        Math.Max(0, core.Config.Security.MaxGilPerRun - (startGil - GameState.BagCount(1)));

    public void Begin(IReadOnlyList<CompanyRequest> fullRequests)
    {
        Cancel();
        requests = fullRequests;
        blocked.Clear();
        skipped = new Dictionary<uint, string>();
        Failure = null;
        NeedsReview = false;
        startGil = GameState.BagCount(1);
        nextSafety = default;
        Set(Step.Plan, "Checking the items in your bags", TimeSpan.FromMinutes(1));
    }

    public void Tick()
    {
        if (step is Step.Idle or Step.Finished || Paused) return;
        if (pauseRequested) { TickPause(); return; }
        if (DateTime.UtcNow >= deadline)
        {
            End($"Timed out while preparing supplies ({Status}).", review: step == Step.Craft && crafter.MidCraft);
            return;
        }
        if (step is not (Step.Plan or Step.Learn or Step.ReelIn) && DateTime.UtcNow >= nextSafety)
        {
            nextSafety = DateTime.UtcNow.AddSeconds(2);
            if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots && !(step == Step.Craft && crafter.MidCraft))
            {
                End("The bags reached the free-slot limit in Security.");
                return;
            }
        }

        switch (step)
        {
            case Step.Plan: PlanWork(); break;
            case Step.Exchange:
                exchange.Tick();
                Status = exchange.Status;
                if (exchange.Finished) BoughtOrHunted(exchange.Failure);
                break;
            case Step.Learn: TickBook(); break;
            case Step.Shop:
                shopper.Tick();
                Status = shopper.Status;
                if (shopper.Finished) BoughtOrHunted(shopper.Failure);
                break;
            case Step.Hunt:
                hunter.Tick();
                Status = hunter.Status;
                if (hunter.Finished) BoughtOrHunted(hunter.Failure);
                break;
            case Step.Gather:
                gatherer.Tick();
                Status = gatherer.Status;
                if (gatherer.OnNode || gatherer.UpkeepBusy) break;
                if (gatherer.Failure != null || gatherer.Waiting && gatherer.ReduceBlocked != null ||
                    !fieldWork.Any(t => StillInField(t) && !gatherer.Unreachable.Contains(t.ItemId)))
                    EndField(gatherer.Failure ?? gatherer.ReduceBlocked);
                break;
            case Step.Fish:
                fisher!.Tick();
                Status = fisher.Status;
                if (fisher.UpkeepBusy) break;
                if (fisher.Failure != null || !fisher.Running && fisher.ReduceBlocked != null ||
                    !fieldWork.Any(t => StillInField(t) && !fisher.Unreachable.Contains(t.ItemId)))
                {
                    fieldProblem = fisher.Failure ?? fisher.ReduceBlocked;
                    fisher.Stop();
                    Set(Step.ReelIn, "Putting the fishing rod away", TimeSpan.FromMinutes(2));
                }
                break;
            case Step.ReelIn:
                fisher!.Tick();
                if (!fisher.Busy) EndField(fieldProblem);
                break;
            case Step.Travel:
                travel.Tick();
                Status = travel.Status;
                if (!travel.Finished) break;
                if (travel.Failure != null || travel.Dropped)
                    End(travel.Failure ?? "The saved crafting place changed during the trip.");
                else StartCrafting();
                break;
            case Step.Craft:
                crafter.Tick();
                Status = crafter.Status;
                if (crafter.Finished)
                {
                    var problem = crafter.Failure ?? crafter.History.FirstOrDefault(h => h.Skipped != null).Skipped;
                    End(problem, review: crafter.ResultNeedsReview);
                }
                break;
        }
    }

    public void Pause()
    {
        if (step is Step.Idle or Step.Finished || Paused || pauseRequested) return;
        pauseRequested = true;
        if (step == Step.Craft) crafter.RequestYield();
        if (step == Step.Fish) fisher!.RequestPause();
        if (step == Step.Shop) shopper.RequestPause();
        if (step == Step.Hunt) hunter.RequestPause();
        Status = "Finishing the current action before pausing";
    }

    private void TickPause()
    {
        switch (step)
        {
            case Step.Craft:
                crafter.Tick();
                if (crafter.ResultNeedsReview) { End(crafter.Failure, true); return; }
                if (!crafter.IsPaused && !crafter.Finished) return;
                break;
            case Step.Fish:
            case Step.ReelIn:
                fisher!.Tick();
                if (fisher.Busy || step == Step.Fish && !fisher.IsPaused && fisher.Failure == null) return;
                break;
            case Step.Gather when gatherer.OnNode || gatherer.UpkeepBusy:
                gatherer.Tick();
                return;
            case Step.Shop:
                shopper.Tick();
                if (!shopper.IsPaused && !shopper.Finished) return;
                break;
            case Step.Hunt:
                hunter.Tick();
                if (!hunter.IsPaused && !hunter.Finished) return;
                break;
        }
        ReleaseWorker();
        step = Step.Plan;
        Paused = true;
        Status = "Paused";
    }

    public void Resume()
    {
        if (!Paused && !pauseRequested) return;
        pauseRequested = false;
        if (!Paused)
        {
            if (step == Step.Fish) fisher!.Resume();
            if (step == Step.Shop) shopper.Resume();
            if (step == Step.Hunt) hunter.Resume();
            if (step == Step.Craft) crafter.Resume();
            return;
        }
        Paused = false;
        Replan();
    }

    public void Cancel()
    {
        ReleaseWorker();
        step = Step.Idle;
        Paused = pauseRequested = false;
    }

    private void ReleaseWorker()
    {
        switch (step)
        {
            case Step.Exchange: exchange.Cancel(); break;
            case Step.Shop: shopper.Cancel(); break;
            case Step.Hunt: hunter.Cancel(); break;
            case Step.Gather: gatherer.Stop(); break;
            case Step.Fish:
            case Step.ReelIn:
                fisher?.Stop();
                fisher?.Dispose();
                fisher = null;
                break;
            case Step.Travel: travel.Cancel(); break;
            case Step.Craft: crafter.Release("the Grand Company preparation ended"); break;
        }
    }

    private void End(string? problem = null, bool review = false)
    {
        ReleaseWorker();
        var reasons = new List<string>();
        if (!string.IsNullOrWhiteSpace(problem)) reasons.Add(problem);
        foreach (var request in requests)
        {
            var stock = CompanyOfficer.Stock(request.ItemId);
            if (stock.LargestStack >= request.Quantity) continue;
            var name = core.Plans.Catalog?.ItemName(request.ItemId) ?? $"item {request.ItemId}";
            if (stock.NormalQuality + stock.HighQuality >= request.Quantity)
                reasons.Add($"{name} needs one stack of the same quality for hand-in.");
            else if (skipped.TryGetValue(request.ItemId, out var why)) reasons.Add(why);
            else reasons.Add($"Still short of {name} in your bags ({stock.LargestStack} of {request.Quantity}).");
        }
        Failure = reasons.Count > 0 ? string.Join(" ", reasons.Distinct()) : null;
        NeedsReview = review;
        Paused = pauseRequested = false;
        step = Step.Finished;
        Status = Failure ?? "The requested items are ready";
    }

    private void Replan() => Set(Step.Plan, "Checking the items in your bags", TimeSpan.FromMinutes(1));

    private void Set(Step next, string status, TimeSpan limit)
    {
        step = next;
        deadline = DateTime.UtcNow + limit;
        Status = status;
    }
}
