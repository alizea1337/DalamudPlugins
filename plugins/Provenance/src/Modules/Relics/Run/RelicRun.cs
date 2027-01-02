using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Relics.Data;
using Provenance.Modules.Relics.Game;
using Provenance.Modules.Relics.Logic;
using Phase = Provenance.Modules.Relics.Logic.RelicPhase;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Run;

/// <summary>One character and one active stage. A fired decision stays pending until verified.</summary>
internal sealed partial class RelicRun(CoreContext core) : IActivity
{
    private readonly Travel travel = new() { RoofAware = true };
    private readonly RelicGuard guard = new();
    private Phase phase;
    private long nextRead;
    private RelicStage stage = null!;
    private RelicCatalogue catalogue = null!;
    private RelicRunState run = null!;
    private uint spare;
    private int switchingTo;
    private uint switchingTool;
    private int gearsetToUpdate;
    private bool resume;
    private RelicStatus? purchaseReview;
    private bool reviewStorageConfirmed;
    /// <summary>A production pass met a vendor price that wasn't approved: the next check opens the purchase review.</summary>
    private bool reviewAfterPass;
    /// <summary>What the run did, for the Run page: each step it entered, and how it stopped or ended.</summary>
    private readonly RunLog log = new();

    public string Name => RelicExchange.Owner;
    public RunWork Work => supply?.Order.Work ?? (Active && phase == Phase.Produce ? RunWork.Fishing : RunWork.None);
    public bool CanProduce => RelicPlan.CanProduce(core.Config.Relics.AllowExchange, core.Config.Relics.MakeMissingItems);
    public string BusyMessage => L("A relic exchange is under way. Stop it first.");
    public bool Active { get; private set; }
    public bool Problem { get; private set; }
    public bool Paused => Active && (Quality != null || PurchaseReview != null);
    public bool Working => Active && !Paused;
    public string? StatusLine => Active ? Status : null;
    public string? Status { get; private set; }
    /// <summary>What the run did, oldest first (<see cref="RunLog"/>).</summary>
    public IReadOnlyList<CompactLine> Lines => log.Lines;
    public IReadOnlyDictionary<RelicQuality, int>? Quality { get; private set; }
    public RelicStatus? PurchaseReview => phase == Phase.ConfirmPurchases ? purchaseReview : null;
    public ulong Character { get; private set; }
    public RelicRunState? State => core.Config.RelicRuns.GetValueOrDefault(Character);
    public string? ForgetBlocker => State?.ForgetBlocker
        ?? (RelicPurchaseReview.Owned(core.Recovery.Pending) != null ? RelicRunState.PendingPurchase : null);
    public static ulong Who => Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;

    public RelicSnapshot? Progress(RelicCatalogue data) => Progress(data, out _);

    private RelicSnapshot? Progress(RelicCatalogue data, out RelicStock stock)
    {
        var snapshot = Read(data, Settings.Classes, out stock, State, preview: true);
        if (snapshot == null) return null;
        return Settings.StagesPerRun == 1
            ? snapshot with { LastFinished = Settings.Last(data.Track.Series).GetValueOrDefault(Character) } : snapshot;
    }

    public void ObserveCharacter()
    {
        var who = Who;
        if (who == Character) return;
        if (who == 0 && Active && phase == Phase.Diadem && State == run && supply != null &&
            TripCharacter(supply, Environment.TickCount64, who) == RelicSupply.Traveller.Waiting) return;
        Stop(now: true);
        settlement = null;
        ForgetReview = null;
        storage.Clear();
        // A retainer visit can precede the first time either legacy series is shown.
        if (who != 0)
        {
            storage[RelicSeries.Lucis] = new();
            storage[RelicSeries.Resplendent] = new();
        }
        Character = who;
        Problem = false;
        Status = State?.Stopped;
    }

    public RelicRoute? Preview(uint job)
    {
        if (Active) return null;
        if (State != null) Status = L("Finish or forget the saved run first.");
        else if (!Settings.AllowExchange) Status = L("Turn on relic exchanges in Settings below to continue.");
        else if (Character == 0 || Who != Character) Status = L("Log in to see your tools.");
        else if (Selected is not { } data) Status = L("The tool data couldn’t be read.");
        else
        {
            if (Forecast(job, data, out var snapshot, out _) is { } route) return route;
            Status = snapshot?.Classes.GetValueOrDefault(job) is { CanStart: false } status
                ? Reason(status, data) : L("Your class, tools or stock changed. Check the next upgrade again.");
        }
        DebugLog.Write(Name, $"start refused for job {job}: {Status}");
        return null;
    }

    public void Start(RelicRoute consent, bool storageConfirmed)
    {
        if (Active || State != null || !Settings.AllowExchange || Character == 0 || Who != Character
            || Selected is not { } data || consent.Stages.Count == 0) return;
        var job = consent.Stages[0].Job;
        var route = Forecast(job, data, out var snapshot, out var stock);
        if (route == null || snapshot == null || !route.Matches(consent) || route.CheckStorage && !storageConfirmed)
        {
            DebugLog.Write(Name, $"start refused for job {job}: route {(route == null ? "none" : route.Matches(consent) ? "matches" : "differs")}, "
                + $"storage check {route?.CheckStorage} confirmed {storageConfirmed}");
            Status = L("Your class, tools or stock changed. Check the next upgrade again.");
            return;
        }
        var status = snapshot.Classes[job];
        if (Blocker(status) is { } why) { DebugLog.Write(Name, $"start refused for job {job}: {why}"); Status = why; return; }
        log.Clear();
        DebugLog.BeginSession(Name);
        var journey = route.Start(storageConfirmed);
        while (journey.NextJob != job) journey.FinishClass(Reason(snapshot.Classes[journey.NextJob], data));
        var state = journey.BeginStage(status, stock);
        core.Config.RelicRuns.Add(Character, state);
        Begin(data, status.Next!.Stage, state, false);
    }

    public void Continue()
    {
        if (Active || State is not { } state || Character == 0 || Who != Character || !core.Config.Relics.AllowExchange) return;
        ForgetReview = null;
        if (state.ConfirmedOrder != null)
        {
            // A retry can check the evidence again. It cannot issue another order.
            if (settlement is { Finished: true }) settlement = null;
            Status = CheckingPurchase;
            return;
        }
        if (state.PendingVendor != null)
        {
            CheckVendor();
            if (state.PendingVendor != null) return;
        }
        if (Selected is not { } data
            || data.Lines.GetValueOrDefault(state.Job)?.Routes.SingleOrDefault(s =>
                s.Quest == state.Quest && s.Previous == state.Previous && s.Tool == state.Tool) is not { } chosen)
        {
            Status = L("The saved tool pair no longer matches the game. Check your tools and journal.");
            return;
        }
        RelicStatus? status = null;
        if (!RelicJourney.CanSkipClass(Settings.StagesPerRun) && CanProduce && state.Pending == null && !state.Delivered
            && Read(data, [state.Job], out _, state)?.Classes.GetValueOrDefault(state.Job) is { } current
            && current.Next?.Stage == chosen)
            status = CheckProduction(current, state.GilSpent);
        if (Blocker(status) is { } why) { DebugLog.Write(Name, $"continue refused: {why}"); Status = why; return; }
        DebugLog.BeginSession(Name);
        // A legacy save approved just one exchange, without exact purchase quantities or prices.
        state.Journey ??= new()
        {
            Jobs = [state.Job],
            Approved = [new(state.Job, chosen.Number, state.Quest, state.Previous, state.Tool, state.Coffer, state.GearsetConsent)],
        };
        state.AllowTrips();
        Begin(data, chosen, state, true);
    }

    private string? Blocker(RelicStatus? status) => core.Activities.Blocker(this, usesJournal: true)
        ?? status?.ProductionProblems.FirstOrDefault()
        ?? OtherPlugins.StartBlocker(status?.ProductionWork ?? RunWork.None, lookFirst: true)
        ?? (GameState.InDuty || Navigator.Busy ? L("Wait until you can travel freely.") : null);

    private void Begin(RelicCatalogue data, RelicStage chosen, RelicRunState state, bool continuing)
    {
        run = state;
        run.StageNumber = chosen.Number;
        purchaseReview = null;
        reviewAfterPass = false;
        catalogue = data;
        stage = chosen;
        run.Stopped = null;
        Problem = false;
        if (continuing) run.RestoreGearsets();
        DebugLog.Write(Name, $"stage: {chosen.Series} job {state.Job} stage {chosen.Number}, quest {chosen.Quest}, previous {chosen.Previous}, "
            + $"tool {chosen.Tool}, stages per run {Settings.StagesPerRun}, continuing {continuing}, gil {state.GilSpent}, scrips {state.ScripSpent}");
        resume = continuing && !run.BetweenStages;
        Active = true;
        OtherPlugins.HoldForHandIn(true);
        Enter(run.BetweenStages ? Phase.NextStage : Phase.Check, L("Checking your journal, tools and bags…"), 10000);
        core.Config.Save();
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        if (supply != null)
        {
            supply.Stop(problem);
            if (supply.Order.Status != L("Expedition stopped.")) Status = supply.Order.Status;
            supply = null;
            reason ??= L("Stopped.");
            now = true;
        }
        if (!now && production is { Active: true })
        {
            production.RequestStop(reason);
            if (production.Active)
            {
                Status = production.Status;
                return;
            }
            reason = production.StopReason;
        }
        Active = false;
        Problem = problem;
        Quality = null;
        purchaseReview = null;
        OtherPlugins.HoldForHandIn(false);
        EndProduction();
        travel.Cancel();
        if (approaching != 0) Interact.StopApproach(approaching);
        if (phase == Phase.Produce && Status == reason) Status = L("Making the missing items for this stage");
        var why = reason ?? L("Check your tools and journal before continuing.");
        // A failed trip's status already is its reason: say it once.
        Status = run.Stopped = Status == why || string.IsNullOrEmpty(Status)
            ? L($"Stopped while working on stage {stage.Number}. {why}")
            : L($"Stopped while working on stage {stage.Number}. {Status} {why}");
        log.Add(Status, problem);
        DebugLog.Write(Name, $"{(problem ? "[!] " : "")}stopped in {phase}: {Status}");
        core.Config.Save();
    }

    public void Unload()
    {
        if (Active) Stop(now: true);
        else if (State?.PendingVendor != null && Services.Framework.IsInFrameworkUpdateThread) CheckVendor(RelicVendorAction.Decline);
    }
    public void Note(string text) { }

    private void Enter(Phase step, string status, int milliseconds = 5000, bool visit = false)
    {
        phase = step;
        Status = status;
        // The journal check comes between most steps: the log keeps the steps themselves.
        if (step != Phase.Check) log.Add(status);
        nextRead = 0;
        var now = Environment.TickCount64;
        if (visit) guard.BeginVisit(now);
        else if (step == Phase.LeaveQuest) guard.Step(RelicStep.Result, now);
        else guard.Enter(now, milliseconds);
    }

    private void Refuse(string addon)
    {
        DebugLog.Write(Name, $"{phase} {addon} no match");
        Stop(L("Check the open window yourself. Provenance left it alone."));
    }

    private bool Allow(string action, int limit = 1)
    {
        if (guard.CanPress(action, Environment.TickCount64, limit)) return true;
        Stop(L("The game didn’t confirm the last step. Check your journal and bags."));
        return false;
    }

    private void Fired(string action) => guard.Pressed(action, Environment.TickCount64);

    private void Record(RelicPending pending, string button)
    {
        pending.Button = button;
        run.Pending = pending;
        core.Config.Save();
    }

    public void Tick()
    {
        if (!Active) return;
        try { Advance(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A failed save or a thrown click must never fall back into the same phase on the next tick.
            DebugLog.Write(Name, $"{phase} {error.GetType().Name}");
            Stop(L("The exchange couldn’t be verified. Check your journal and bags before continuing."), now: true);
        }
    }

    private void Advance()
    {
        if (State != run || phase != Phase.Diadem && Who != Character) { Stop(now: true); return; }
        var now = Environment.TickCount64;
        if (phase == Phase.Diadem) { TickTrip(now); return; }
        if (phase == Phase.Produce) { TickProduction(now); return; }
        if (!core.Config.Relics.AllowExchange) { Stop(); return; }
        if (Paused)
        {
            if (guard.Timeout(now, choosing: true) is { } choiceTimeout) Stop(choiceTimeout);
            return;
        }
        // The game saves asynchronously. Read the captured set itself, including on resume and at the deadline.
        if (run.Delivered && run.Pending?.Decision == RelicDecision.UpdateGearset)
        {
            var loading = QuestSteps.Loading;
            if (!loading && Unexpected() is { } open) { Refuse(open); return; }
            if (!loading && run.ConfirmGearset(RelicWindows.GearsetTool))
            {
                resume = false;
                core.Config.Save();
                BeginGearset();
            }
            else if (guard.Expired(now)) Done(manualUpdate: true);
            return;
        }
        if (guard.Timeout(now, choosing: false) is { } timeout)
        {
            if (run.Pending?.Decision == RelicDecision.BuySupply)
            {
                if (!QuestSteps.Loading && Services.Objects.LocalPlayer != null
                    && Read(catalogue, [run.Job], out var bags, run) is { } record)
                    SupplyReceipt(record, bags, final: true);
                else Stop(CheckingPurchase);
                return;
            }
            if (phase == Phase.BaseReceipt && run.ConfirmedOrder != null && (baseTicket != null || gilShop != 0))
            {
                Enter(Phase.LeaveBaseShop, L("Leaving the exchange…"));
                return;
            }
            if (run.Pending?.Decision == RelicDecision.BuyBase)
            {
                if (!QuestSteps.Loading && Services.Objects.LocalPlayer != null
                    && Read(catalogue, [run.Job], out var end, run) is { } seen)
                    CheckBaseReceipt(seen, end, final: true);
                else Stop(run.BaseReceiptProblem(null, null));
                return;
            }
            if (phase == Phase.EquipSet) { SkipGearsetUpdates(); return; }
            // A final passive read handles a late receipt even if no frame landed just before the deadline.
            if (run.Pending != null && !QuestSteps.Loading && Services.Objects.LocalPlayer != null
                && Read(catalogue, [run.Job], out var final, run) is { } last
                && final.Loaded && Confirm(final, last.AcceptedUpgrades.TryGetValue(stage.Quest, out var jobAtEnd) ? jobAtEnd : null))
            {
                if (phase == Phase.SwapReceipt) Enter(Phase.LeaveSwap, L("Leaving the exchange…"));
                else if (run.Delivered) BeginGearset();
                else Enter(Phase.Check, L("Checking your journal, tools and bags…"), 10000);
                return;
            }
            Stop(run.DeadlineStop(phase, timeout, JobNames.Of));
            return;
        }
        if (guard.Waiting(now) || QuestSteps.Loading || Services.Objects.LocalPlayer == null) return;
        if (GameState.InDuty || QuestSteps.InCombat) { Stop(L("Leave the duty or finish combat before continuing.")); return; }
        // The two generic warnings never authorise an exchange.
        if ((phase == Phase.Deliver || run.Pending?.Decision == RelicDecision.Deliver)
            && Questions.Prompt() is { } prompt
            && RelicExchange.GearsetWarning(prompt, Questions.Addon(4649, 8895)) is { } warning)
        {
            DebugLog.Write(Name, $"{phase} SelectYesno no match");
            Stop(warning);
            return;
        }
        if (resume && phase == Phase.Check && Interact.IsOpen(RelicWindows.Shop))
        {
            if (Scene.Busy) return;
            if (!ResumeShop()) { Refuse(RelicWindows.Shop); return; }
            Enter(Phase.Shop, L("Checking the remaining components…"), 10000);
        }
        if (Unexpected() is { } other) { Refuse(other); return; }
        if (Scene.Busy || now < nextRead) return;
        if (phase == Phase.Travel) { TickTravel(); return; }
        nextRead = now + 200;
        if (phase == Phase.NextStage) { NextStage(); return; }
        if (phase is Phase.LeaveBaseShop or Phase.LeaveSwap or Phase.LeaveSupply) { LeaveCounter(); return; }
        var snapshot = Read(catalogue, [run.Job], out var stock, run);
        if (snapshot == null || !stock.Loaded) return;
        if (run.Pending?.Decision == RelicDecision.BuySupply)
        {
            SupplyReceipt(snapshot, stock);
            return;
        }
        if (run.Pending?.Decision == RelicDecision.BuyBase)
        {
            CheckBaseReceipt(snapshot, stock);
            return;
        }
        var accepted = snapshot.AcceptedUpgrades.TryGetValue(stage.Quest, out var job) ? job : (uint?)null;
        if (!run.Delivered && accepted != null && accepted != run.Job)
        {
            EndClass(L("This quest belongs to another class or its class is unknown. Check your journal."));
            return;
        }
        var resuming = resume;
        if (resume)
        {
            resume = false;
            if (run.Pending != null && !Confirm(stock, accepted, restarting: true)) return;
            if (run.Delivered) BeginGearset();
        }

        if (phase is Phase.EquipSet or Phase.EquipTool or Phase.RestoreSet) { Finish(stock); return; }
        if (phase != Phase.Check && phase != Phase.ChangeClass && GameState.CurrentJob != run.Job)
        {
            Stop(L("Switch back to the chosen class before continuing."));
            return;
        }
        if (phase == Phase.SwapReceipt) { SwapReceipt(snapshot.Classes[run.Job], stock, accepted); return; }
        if (phase == Phase.Coffer)
        {
            if (Confirm(stock, accepted)) Enter(Phase.Check, L("Checking your journal, tools and bags…"), 10000);
            return;
        }
        if (AwaitingDelivery || phase == Phase.Verify) { Verify(stock, accepted); return; }
        if (phase == Phase.Payment)
        {
            if (!Confirm(stock, accepted)) return;
            Enter(Phase.Shop, L("Checking the remaining components…"));
        }
        if (phase == Phase.Accept && accepted != null)
        {
            if (run.Pending != null && !Confirm(stock, accepted)) return;
            Enter(Phase.LeaveQuest, L("Finishing the quest conversation…"));
        }
        if (phase == Phase.LeaveQuest)
        {
            if (Interact.IsOpen("Talk")) { Talk(); return; }
            if (GameState.Occupied) return;
            Enter(Phase.Check, L("Checking your journal, tools and bags…"), 10000);
            return;
        }

        var status = snapshot.Classes[run.Job];
        if (status.QuestBlocker != null)
        {
            EndClass(Reason(status, catalogue));
            return;
        }
        var review = phase == Phase.Check && status.Next?.Stage == stage && run.SeenLow != null
            ? run.ObserveCopies(stock, stage, resuming: resuming && CanProduce) : null;
        if (review != null)
        {
            core.Config.Save();
            status = status.WithPlan(run.Job, stock, catalogue.Coffer, run, CanProduce, Settings.MaxScripsPerRun,
                scripSpent: run.ScripSpent, gilLimit: GilLimit, gilSpent: run.GilSpent, sealSpent: run.SealsSpent);
        }
        if (review != null && stage.Series == RelicSeries.Resplendent && status.ClassProblem == null)
        {
            AskQuality(review);
            return;
        }
        if (status.ClassProblem == null && status.Next?.Stage == stage && status.Plan?.Unpaid is { } unpaid)
        {
            AskQuality(unpaid, review);
            return;
        }
        // Stock and both spending limits may change on the way to the quest giver or during a pause.
        if (phase is Phase.Check or Phase.ChangeClass or Phase.Accept or Phase.BaseShop)
            status = CheckProduction(status, run.GilSpent);
        if (!status.CanStart || status.Next?.Stage != stage || status.Plan is not { } plan)
        {
            if (RelicJourney.CanSkipClass(Settings.StagesPerRun) && phase is Phase.Check or Phase.ChangeClass && status.Next?.Stage == stage)
                EndClass(Reason(status, catalogue));
            else Stop(status.ClassProblem ?? status.BaseProblem ?? status.Plan?.Problem ?? status.ProductionProblems.FirstOrDefault()
                    ?? L("Your class, tools or stock changed. Check the next upgrade again."));
            return;
        }
        if (purchaseReview != null)
        {
            if (!run.ApprovePurchases(status, purchaseReview, reviewStorageConfirmed))
            {
                Stop(L("Your class, tools or stock changed. Check the next upgrade again."));
                return;
            }
            purchaseReview = null;
            core.Config.Save();
        }
        var multiStage = RelicJourney.CanSkipClass(Settings.StagesPerRun);
        if ((resuming || multiStage || reviewAfterPass || status.Work != null && phase == Phase.Check) && run.NeedsPurchaseApproval(status))
        {
            if (phase is not (Phase.Check or Phase.ChangeClass) || RelicWindows.Unexpected() != null)
            {
                Stop(RelicStatus.PurchaseReminder);
                return;
            }
            purchaseReview = status;
            reviewAfterPass = false;
            reviewStorageConfirmed = false;
            Enter(Phase.ConfirmPurchases, multiStage ? L("The plan changed. Review the stage on the Relics page before continuing.")
                : RelicStatus.PurchaseReminder, 300000);
            return;
        }
        reviewAfterPass = false; // nothing to approve after all
        if (!run.Approves(status))
        {
            Stop(L("The stage now needs a different vendor purchase. Bring the missing items or choose Forget, then Start to review the purchases."));
            return;
        }
        if (!Reserve(plan)) { Stop(L("The components couldn’t be reserved. Check your bags.")); return; }
        if (plan.Production.Count == 0) run.RetryTargets.Clear();
        if (plan.Low != null)
        {
            AskQuality(plan.Low, review);
            return;
        }
        var exchangingBatch = stage.SplitQuotas && phase is Phase.Shop or Phase.Row or Phase.Trade or Phase.CloseShop;
        if (plan.Production.Count > 0 && !exchangingBatch
            && phase is not (Phase.Check or Phase.ChangeClass or Phase.Accept or Phase.BaseShop or Phase.Supply))
        {
            Stop(L("Your class, tools or stock changed. Check the next upgrade again."));
            return;
        }
        if (phase is not (Phase.Check or Phase.ChangeClass or Phase.Accept or Phase.BaseShop) && stage.Quest != 0 && accepted == null)
        {
            Stop(L("The stage quest is missing. Check your journal before continuing."));
            return;
        }

        switch (phase)
        {
            case Phase.Check:
            case Phase.ChangeClass:
                Prepare(status, stock, accepted);
                break;
            case Phase.Accept: Accept(); break;
            case Phase.BaseShop: BuyBase(status); break;
            case Phase.Supply: BuySupply(status, stock); break;
            case Phase.Swap: Swap(plan, stock); break;
            case Phase.Shop:
            case Phase.Row:
            case Phase.Trade:
            case Phase.CloseShop:
                Exchange(plan.Trade, stock);
                break;
            case Phase.WearSpare:
                if (GameState.Occupied || RelicWindows.GearsetUiOpen()) return;
                if (plan.Trade != null || plan.Barter != null) { Stop(); return; }
                if (stock.CanDeliver(run.Job, stage, spare)) { Go(stage.Shop != 0 ? Phase.Swap : Phase.Deliver); return; }
                if (stock.Unique(spare) is { Place: not RelicPlace.Equipped, Usable: true } hand
                    && hand.Job == run.Job && Allow("spare") && GameState.Equip(spare)) Fired("spare");
                break;
            case Phase.Deliver: Deliver(stock); break;
        }
    }

    private void Prepare(RelicStatus status, RelicStock stock, uint? accepted)
    {
        var plan = status.Plan!;
        if (GameState.Occupied) return;
        if (GameState.CurrentJob != run.Job || phase != Phase.ChangeClass && run.Gearset >= 0 && GameState.CurrentGearset != run.Gearset)
        {
            if (phase == Phase.ChangeClass || RelicWindows.GearsetUiOpen()) return;
            var set = run.Gearset >= 0 ? run.Gearset : GameState.BestGearset(run.Job);
            if (set < 0 || !Allow("class")) { Stop(); return; }
            switchingTo = set;
            switchingTool = RelicWindows.GearsetTool(set, run.Job);
            if (switchingTool == 0) { Stop(); return; }
            if (!GameState.EquipGearset(set)) { Stop(L("The gearset changed. Check it before continuing.")); return; }
            Fired("class");
            Enter(Phase.ChangeClass, L("Switching to the chosen class…"), 10000);
            return;
        }
        if (phase == Phase.ChangeClass)
        {
            if (GameState.CurrentGearset != switchingTo || RelicWindows.GearsetTool(switchingTo, run.Job) != switchingTool
                || !GameState.Wearing(switchingTool % 1_000_000)) return;
            run.Gearset = switchingTo;
            run.GearsetTool = switchingTool;
            core.Config.Save();
            // Once the set is verified, a required tool may replace its main hand.
            Enter(Phase.Check, L("Checking your journal, tools and bags…"), 10000);
        }
        if (run.Gearset >= 0 && GameState.CurrentGearset != run.Gearset) { Stop(); return; }
        if (plan.Coffer != 0)
        {
            if (GameState.ItemUseBlocker() != ItemBusy.None || !GameState.CanUse(ActionType.Item, plan.Coffer)) return;
            if (!guard.CanPress("coffer", Environment.TickCount64)
                || !run.OpenCoffer(status, GameState.CurrentJob, core.Config.Relics.AllowExchange, core.Config.Save,
                    item => GameState.UseItem(item, hq: false)))
            {
                Stop(run.CofferFailed(JobNames.Of(run.Job)));
                return;
            }
            Fired("coffer");
            Enter(Phase.Coffer, L("Checking the coffer and starting tool…"), 10000);
            return;
        }
        // A player may have obtained the tool while the run was stopped.
        if (status.BuyNow is { } order) { StartSupply(order); return; }
        if (plan.Purchase != null) { Go(Phase.BaseShop); return; }
        if (run.Coffer != 0 || !run.BaseAcquired)
        {
            run.Coffer = 0;
            run.BaseAcquired = true;
            run.BaseConsent = null;
            core.Config.Save();
        }
        if (stage.Quest != 0 && accepted == null) Go(Phase.Accept);
        else if (plan.TradeFirst) Go(Phase.Shop);
        else if (status.ProductionPlan is { } preview)
        {
            if (OtherPlugins.StartBlocker(status.ProductionWork, lookFirst: true) is { } why) { EndClass(why); return; }
            // An ingredient trip may have changed both the class and the main hand.
            var required = run.ProductionTool(stage, status.Trip);
            if (required != 0 && !GameState.Wearing(required))
            {
                Status = L("Equipping the previous tool…");
                if (!RelicWindows.GearsetUiOpen() && guard.CanPress("productionTool", Environment.TickCount64)
                    && GameState.Equip(required)) Fired("productionTool");
                return;
            }
            if (status.Trip is { } request) BeginTrip(request, stock, preview, status.Diadem);
            else BeginProduction(plan, stock, preview);
        }
        else if (plan.Trade != null) Go(Phase.Shop);
        else if (plan.Barter != null) Go(Phase.Swap);
        else if (stage.Series == RelicSeries.Resplendent && stock.CanDeliver(run.Job, stage, 0)) Go(Phase.Swap);
        else
        {
            spare = plan.Spare;
            Enter(Phase.WearSpare, L("Equipping the spare main hand…"), 10000);
        }
    }

    private bool Reserve(RelicPlan plan)
    {
        if (!run.Items.SequenceEqual(plan.Items))
        {
            run.Items = plan.Items;
            core.Config.Save();
        }
        return ReserveItems(run);
    }

    private bool ReserveItems(RelicRunState state)
    {
        var current = core.Reservations.Current.Entries.Where(e => e.Owner == Name).ToArray();
        foreach (var item in state.Items)
        {
            var held = current.FirstOrDefault(item.Matches)?.Count ?? 0;
            if (held < item.Count && !core.Reservations.Reserve(Name, item.Item, item.Hq, item.Count - held, item.Collectable))
                return false;
        }
        foreach (var entry in current)
        {
            var excess = entry.Count - (state.Items.FirstOrDefault(i => i.Matches(entry))?.Count ?? 0);
            if (excess > 0) core.Reservations.Release(Name, entry.ItemId, entry.Hq, excess, entry.Collectable);
        }
        return true;
    }

    public void ApprovePurchases(RelicStatus shown, bool storageConfirmed)
    {
        if (!Paused || !ReferenceEquals(PurchaseReview, shown) || Who != Character || guard.Expired(Environment.TickCount64)) return;
        // Check the list against a fresh plan before recording the player's approval.
        reviewStorageConfirmed = storageConfirmed;
        Enter(Phase.Check, L("Checking your journal, tools and bags…"), 10000);
    }

    private void AskQuality(RelicQuality low, IReadOnlyDictionary<RelicQuality, int>? review = null)
        => AskQuality(low.Batch(review));

    private void AskQuality(IReadOnlyDictionary<RelicQuality, int> review)
    {
        if (run.Pending != null) { Stop(); return; }
        Quality = review;
        Enter(Phase.Quality, L("Choose what to do with the lower collectability on the Relics page."), 300000);
    }

    public void Decide(IReadOnlyDictionary<RelicQuality, int> review, bool accept, int budget)
    {
        if (!Paused || Quality != review || Who != Character || guard.Expired(Environment.TickCount64)) return;
        var inShop = Interact.IsOpen(RelicWindows.Shop);
        if (!run.Decide(review, accept, budget, CanProduce && !inShop ? stage : null)) return;
        Quality = null;
        core.Config.Save();
        Enter(RelicGuard.AfterChoice(inShop), L("Checking your journal, tools and bags…"), 10000);
    }

    private bool Confirm(RelicStock stock, uint? accepted, bool restarting = false)
    {
        var pending = run.Pending!;
        var result = pending.Check(stage, stock, run.Job, accepted, restarting, catalogue.Coffer);
        if (result == Receipt.Pause) Stop(L("The last action is unconfirmed. Check your journal and bags. Provenance won’t repeat it."));
        if (result != Receipt.Confirmed) return false;
        if (pending.Decision is RelicDecision.Barter or RelicDecision.Convert
            && !Reserve(RelicPlan.From(run.Job, stage, stock, run, CanProduce)))
        {
            Stop(L("The components couldn’t be reserved. Check your bags."));
            return false;
        }
        if (pending.Decision == RelicDecision.Convert) run.Converted++;
        if (pending.Decision == RelicDecision.OpenCoffer) run.BaseAcquired = true;
        if (pending.Decision == RelicDecision.Deliver) run.Delivered = true;
        run.Pending = null;
        core.Config.Save();
        if (run.Delivered) core.Reservations.Release(Name);
        return true;
    }

    private void BeginGearset() => Enter(Phase.EquipSet, L("Equipping your new tool…"), RelicGuard.GearsetWait);

    private void SkipGearsetUpdates()
    {
        gearsetToUpdate = -1;
        run.ManualGearsetUpdate = true;
        core.Config.Save();
        Enter(Phase.EquipTool, L("Equipping your new tool…"), 10000);
    }

    private void EquipSet(RelicStock stock)
    {
        var current = GameState.CurrentGearset;
        if (guard.SetRequested)
        {
            if (current != gearsetToUpdate) return;
        }
        else
        {
            gearsetToUpdate = run.NextGearset(stock, current);
            if (gearsetToUpdate >= 0 && current != gearsetToUpdate)
            {
                if (!Allow("set")) return;
                if (GameState.EquipGearset(gearsetToUpdate)) Fired("set");
                else SkipGearsetUpdates();
                return;
            }
        }
        Enter(Phase.EquipTool, L("Equipping your new tool…"), 10000);
    }

    private void Finish(RelicStock stock)
    {
        if (phase == Phase.EquipSet && GameState.Occupied) return;
        if (GameState.CurrentJob != run.Job || stock.Count(stage.Previous) != 0
            || stock.Unique(stage.Tool) is not { Count: 1, Usable: true } incoming || incoming.Job != run.Job)
        {
            Stop(L("Switch back to the chosen class and check your new tool."));
            return;
        }
        if (RelicWindows.GearsetUiOpen()) return;
        if (phase == Phase.EquipSet) { EquipSet(stock); return; }
        if (phase == Phase.RestoreSet)
        {
            var saved = RelicWindows.GearsetTool(run.Gearset, run.Job);
            if (run.NeedsRestore(GameState.CurrentGearset, saved))
            {
                if (!GameState.Occupied && guard.CanPress("restore", Environment.TickCount64)
                    && run.MayRestore(saved) && GameState.EquipGearset(run.Gearset))
                    Fired("restore");
                return;
            }
            if (incoming.Place == RelicPlace.Equipped) Done(!run.Updated(stock));
            else if (!GameState.Occupied && guard.CanPress("equip", Environment.TickCount64) && GameState.Equip(stage.Tool))
                Fired("equip");
            return;
        }
        if (gearsetToUpdate >= 0 && GameState.CurrentGearset != gearsetToUpdate)
        {
            Stop(L("The gearset changed. Check it before continuing."));
            return;
        }
        if (incoming.Place != RelicPlace.Equipped)
        {
            if (!GameState.Occupied && guard.CanPress("equip", Environment.TickCount64) && GameState.Equip(stage.Tool)) Fired("equip");
            return;
        }
        if (gearsetToUpdate < 0 || run.NextGearset(stock, gearsetToUpdate) != gearsetToUpdate)
        {
            Done(manualUpdate: !run.Updated(stock));
            return;
        }
        if (!Allow("update")) return;
        var pending = new RelicPending
        {
            Decision = RelicDecision.UpdateGearset, Gearset = gearsetToUpdate, Outgoing = stage.Previous, Incoming = stage.Tool,
        };
        if (!run.Press(pending, "update", core.Config.Save, () => RelicWindows.UpdateSet(run, Character, gearsetToUpdate)))
        {
            Done(manualUpdate: true);
            return;
        }
        Fired("update");
        Enter(Phase.UpdateSet, L("Checking the updated gearset…"), RelicGuard.GearsetWait);
    }
}
