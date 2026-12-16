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

/// <summary>One consent, one character, one stage. A fired decision stays pending until verified.</summary>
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

    public string Name => RelicExchange.Owner;
    public RunWork Work => Active && phase == Phase.Produce ? RunWork.Fishing : RunWork.None;
    public bool CanProduce => RelicPlan.CanProduce(core.Config.Relics.AllowExchange, core.Config.Relics.MakeMissingItems);
    public string BusyMessage => L("A relic exchange is under way. Stop it first.");
    public bool Active { get; private set; }
    public bool Paused => Active && (Quality != null || PurchaseReview != null);
    public bool Working => Active && !Paused;
    public string? StatusLine => Active ? Status : null;
    public string? Status { get; private set; }
    public IReadOnlyDictionary<RelicQuality, int>? Quality { get; private set; }
    public RelicStatus? PurchaseReview => phase == Phase.ConfirmPurchases ? purchaseReview : null;
    public ulong Character { get; private set; }
    public RelicRunState? State => core.Config.RelicRuns.GetValueOrDefault(Character);
    public static ulong Who => Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;

    public RelicSnapshot? Progress(RelicCatalogue data) => Progress(data, out _);

    private RelicSnapshot? Progress(RelicCatalogue data, out RelicStock stock)
    {
        var snapshot = RelicReader.Read(data, core.Config.Relics.Classes, core.Reservations.Current, out stock, State, CanProduce, CheckProduction);
        if (snapshot == null) return null;
        return snapshot with { LastFinished = core.Config.Relics.LastFinished.GetValueOrDefault(Character) };
    }

    public void ObserveCharacter()
    {
        var who = Who;
        if (who == Character) return;
        Stop(now: true);
        Character = who;
        Status = State?.Stopped;
    }

    public void Start(uint job, RelicStatus consent)
    {
        if (Active || State != null || !core.Config.Relics.AllowExchange || !core.Config.Relics.Classes.Contains(job)) return;
        if (Character == 0 || Who != Character || core.Plans.Catalog?.FindPart<RelicCatalogue>() is not { } data) return;
        var snapshot = Progress(data, out var stock);
        if (Blocker(snapshot?.Classes.GetValueOrDefault(job)) is { } why) { Status = why; return; }
        if (snapshot?.FirstReady != job || !snapshot.Classes[job].MatchesConsent(consent))
        {
            Status = L("Your class, tools or stock changed. Check the next upgrade again.");
            return;
        }
        var chosen = consent.Next!.Stage;
        var state = new RelicRunState
        {
            Job = job, Previous = chosen.Previous, Tool = chosen.Tool, Quest = chosen.Quest,
            GearsetConsent = consent.Plan!.UpdatesGearset, Coffer = consent.Plan.Coffer,
            ApprovedVendorItems = consent.VendorItems.ToHashSet(),
        };
        state.CaptureGearsets(stock);
        core.Config.RelicRuns.Add(Character, state);
        Begin(data, chosen, state, false);
    }

    public void Continue()
    {
        if (Active || State is not { } state || Character == 0 || Who != Character || !core.Config.Relics.AllowExchange) return;
        if (core.Plans.Catalog?.FindPart<RelicCatalogue>() is not { } data
            || data.Lines.GetValueOrDefault(state.Job)?.Stages.SingleOrDefault(s =>
                s.Quest == state.Quest && s.Previous == state.Previous && s.Tool == state.Tool) is not { } chosen)
        {
            Status = L("The saved tool pair no longer matches the game. Check your tools and journal.");
            return;
        }
        // A pending receipt must be reconciled before planning any more work.
        RelicStatus? status = null;
        if (CanProduce && state.Pending == null && !state.Delivered
            && RelicReader.Read(data, [state.Job], core.Reservations.Current, out _, state, produce: true)
                ?.Classes.GetValueOrDefault(state.Job) is { } current && current.Next?.Stage == chosen)
            status = CheckProduction(current, state.GilSpent);
        if (Blocker(status) is { } why) { Status = why; return; }
        Begin(data, chosen, state, true);
    }

    private string? Blocker(RelicStatus? status) => core.Activities.Blocker(this, usesJournal: true)
        ?? status?.ProductionProblems.FirstOrDefault()
        ?? OtherPlugins.StartBlocker(status?.ProductionWork ?? RunWork.None, lookFirst: true)
        ?? (GameState.InDuty || Navigator.Busy ? L("Wait until you can travel freely.") : null);

    private void Begin(RelicCatalogue data, RelicStage chosen, RelicRunState state, bool continuing)
    {
        run = state;
        catalogue = data;
        stage = chosen;
        run.Stopped = null;
        if (continuing) run.RestoreGearsets();
        resume = continuing;
        Active = true;
        OtherPlugins.HoldForHandIn(true);
        Enter(Phase.Check, L("Checking your journal, tools and bags…"), 10000);
        core.Config.Save();
    }

    public void Forget()
    {
        if (Active || Character == 0 || Who != Character || !core.Config.RelicRuns.Remove(Character)) return;
        core.Reservations.Release(Name);
        core.Config.Save();
        Status = null;
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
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
        Quality = null;
        purchaseReview = null;
        OtherPlugins.HoldForHandIn(false);
        EndProduction();
        travel.Cancel();
        if (approaching != 0) Interact.StopApproach(approaching);
        if (phase == Phase.Produce && Status == reason) Status = L("Making the missing items for this stage");
        Status = run.Stopped = L($"Stopped while working on stage {stage.Number}. {Status} {reason ?? L("Check your tools and journal before continuing.")}");
        core.Config.Save();
    }

    public void Unload() => Stop(now: true);
    public void Note(string text) { }

    private void Done(bool manualUpdate = false)
    {
        Active = false;
        OtherPlugins.HoldForHandIn(false);
        Forget();
        Status = manualUpdate
            ? L($"Stage {stage.Number} complete.") + " " + RelicExchange.ManualUpdate(JobNames.Of(run.Job))
            : L($"Stage {stage.Number} complete. Your new tool is equipped.");
    }

    private void Enter(Phase step, string status, int milliseconds = 5000, bool visit = false)
    {
        phase = step;
        Status = status;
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
        if (Who != Character || State != run) { Stop(now: true); return; }
        var now = Environment.TickCount64;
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
            if (phase == Phase.EquipSet) { SkipGearsetUpdates(); return; }
            // A final passive read handles a late receipt even if no frame landed just before the deadline.
            if (run.Pending != null && !QuestSteps.Loading && Services.Objects.LocalPlayer != null
                && RelicReader.Read(catalogue, [run.Job], core.Reservations.Current, out var final, run) is { } last
                && final.Loaded && Confirm(final, last.AcceptedUpgrades.TryGetValue(stage.Quest, out var jobAtEnd) ? jobAtEnd : null))
            {
                if (run.Delivered) BeginGearset();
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
        if (Unexpected() is { } other) { Refuse(other); return; }
        if (Scene.Busy || now < nextRead) return;
        if (phase == Phase.Travel) { TickTravel(); return; }
        nextRead = now + 200;
        var snapshot = RelicReader.Read(catalogue, [run.Job], core.Reservations.Current, out var stock, run, CanProduce);
        if (snapshot == null || !stock.Loaded) return;
        var accepted = snapshot.AcceptedUpgrades.TryGetValue(stage.Quest, out var job) ? job : (uint?)null;
        if (accepted != null && accepted != run.Job)
        {
            Stop(L("This quest belongs to another class or its class is unknown. Check your journal."));
            return;
        }
        var resuming = resume;
        if (resume)
        {
            resume = false;
            if (run.Pending != null && !Confirm(stock, accepted, restarting: true)) return;
            if (run.Delivered) BeginGearset();
        }

        if (phase is Phase.EquipSet or Phase.EquipTool) { Finish(stock); return; }
        if (phase != Phase.Check && phase != Phase.ChangeClass && GameState.CurrentJob != run.Job)
        {
            Stop(L("Switch back to the chosen class before continuing."));
            return;
        }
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
        if (status.QuestBlocker is RelicReason.StoryQuest story)
        {
            var (name, giver) = catalogue.Quests[story.Quest];
            Stop(story.Instruction(name, giver));
            return;
        }
        if (status.QuestBlocker is RelicReason.StageQuest conflict)
        {
            var (name, giver) = catalogue.Quests[conflict.Quest];
            Stop(conflict.Instruction(name, giver, JobNames.Of));
            return;
        }
        var review = phase == Phase.Check && status.Next?.Stage == stage && run.SeenLow != null
            ? run.ObserveCopies(stock, stage, resuming: resuming && CanProduce) : null;
        if (review != null)
        {
            core.Config.Save();
            status = status.WithPlan(run.Job, stock, catalogue.Coffer, run, CanProduce);
        }
        if (status.ClassProblem == null && status.Next?.Stage == stage && status.Plan?.Unpaid is { } unpaid)
        {
            AskQuality(unpaid, review);
            return;
        }
        // Stock and both spending limits may change on the way to the quest giver or during a pause.
        if (phase is Phase.Check or Phase.ChangeClass or Phase.Accept)
            status = CheckProduction(status, run.GilSpent);
        if (!status.CanStart || status.Next?.Stage != stage || status.Plan is not { } plan)
        {
            Stop(status.ClassProblem ?? status.Plan?.Problem ?? status.ProductionProblems.FirstOrDefault()
                ?? L("Your class, tools or stock changed. Check the next upgrade again."));
            return;
        }
        if (purchaseReview != null)
        {
            if (!run.ApprovePurchases(status, purchaseReview))
            {
                Stop(L("Your class, tools or stock changed. Check the next upgrade again."));
                return;
            }
            purchaseReview = null;
            core.Config.Save();
        }
        if (resuming && run.NeedsPurchaseApproval(status))
        {
            purchaseReview = status;
            Enter(Phase.ConfirmPurchases, RelicStatus.PurchaseReminder, 300000);
            return;
        }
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
        if (plan.Production.Count > 0 && phase is not (Phase.Check or Phase.ChangeClass or Phase.Accept))
        {
            Stop(L("Your class, tools or stock changed. Check the next upgrade again."));
            return;
        }
        if (phase is not (Phase.Check or Phase.ChangeClass or Phase.Accept) && accepted == null)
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
            case Phase.Shop:
            case Phase.Row:
            case Phase.Trade:
            case Phase.CloseShop:
                Exchange(plan.Trade, stock);
                break;
            case Phase.WearSpare:
                if (GameState.Occupied || RelicWindows.GearsetUiOpen()) return;
                if (plan.Trade != null) { Stop(); return; }
                if (stock.CanDeliver(run.Job, stage, spare)) { Go(Phase.Deliver); return; }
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
        if (GameState.CurrentJob != run.Job)
        {
            if (phase == Phase.ChangeClass || RelicWindows.GearsetUiOpen()) return;
            var set = GameState.BestGearset(run.Job);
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
        if (run.Coffer != 0) { run.Coffer = 0; core.Config.Save(); }
        if (accepted == null) Go(Phase.Accept);
        else if (status.ProductionPlan is { } preview)
        {
            if (OtherPlugins.StartBlocker(status.ProductionWork, lookFirst: true) is { } why) { Stop(why); return; }
            BeginProduction(plan, stock, preview);
        }
        else if (plan.Trade != null) Go(Phase.Shop);
        else
        {
            spare = plan.Spare;
            Enter(Phase.WearSpare, L("Equipping the spare main hand…"), 10000);
        }
    }

    private bool Reserve(RelicPlan plan)
    {
        var current = core.Reservations.Current.Entries.Where(e => e.Owner == Name).ToArray();
        if (!run.Items.SequenceEqual(plan.Items))
        {
            run.Items = plan.Items;
            core.Config.Save();
        }
        foreach (var item in plan.Items)
        {
            var held = current.FirstOrDefault(item.Matches)?.Count ?? 0;
            if (held < item.Count && !core.Reservations.Reserve(Name, item.Item, item.Hq, item.Count - held, item.Collectable))
                return false;
        }
        foreach (var entry in current)
        {
            var excess = entry.Count - (plan.Items.FirstOrDefault(i => i.Matches(entry))?.Count ?? 0);
            if (excess > 0) core.Reservations.Release(Name, entry.ItemId, entry.Hq, excess, entry.Collectable);
        }
        return true;
    }

    public void ApprovePurchases(RelicStatus shown)
    {
        if (!Paused || !ReferenceEquals(PurchaseReview, shown) || Who != Character || guard.Expired(Environment.TickCount64)) return;
        // Check the list against a fresh plan before recording the player's approval.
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
        if (pending.Decision == RelicDecision.Convert) run.Converted++;
        if (pending.Decision == RelicDecision.Deliver)
        {
            run.Delivered = true;
            core.Config.Relics.LastFinished[Character] = run.Job;
        }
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
