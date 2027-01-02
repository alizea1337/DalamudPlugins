using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Run;
using Provenance.Modules.GrandCompany.Game;
using Provenance.Modules.GrandCompany.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.GrandCompany.Run;

internal sealed class CompanyRun : IActivity
{
    private enum Phase { Idle, Visit, Read, Deliver, Leave, Prepare }

    private readonly CoreContext core;
    private readonly Action<CompanyDay> remember;
    private readonly CompanyOfficer officer;
    private readonly CompanyPreparation preparation;
    private Phase phase;
    private ulong character;
    private int startingGil;
    private byte company;
    private CompanySelection selection;
    private bool prepared;
    private CompanyPlan? plan;
    private IReadOnlyList<CompanyRequest> toPrepare = [];
    private DateTime readBy, loadingBy, pauseBy, started;
    private string? stopAfterPause, preparationProblem;
    private CompanyRequest? handingIn;
    /// <summary>What the run did, for the Run page: visits, hand-ins, pauses and how it ended.</summary>
    private readonly RunLog log = new();

    public CompanyRun(CoreContext core, Action<CompanyDay> remember)
    {
        this.core = core;
        officer = new CompanyOfficer(core.Recovery, core.Config);
        this.remember = remember;
        preparation = new CompanyPreparation(core);
    }

    public const string Key = "gc-supply";
    public string Name => Key;
    public string BusyMessage => L("The Grand Company expedition is running.");
    public bool Active => phase != Phase.Idle;
    public bool Working => Active && !Paused;
    /// <summary>With provisioning missions the run may fish; it's known only once the board is read, so the setting at the start goes.</summary>
    public RunWork Work => Active && selection.Provisioning ? RunWork.Fishing : RunWork.None;
    public bool Paused { get; private set; }
    public bool Pausing { get; private set; }
    public string Status { get; private set; } = "";
    public string? StatusLine => Status;
    public string? Problem { get; private set; }
    public int Delivered { get; private set; }
    public CompanyReceipt? LastReceipt { get; private set; }
    public void ForgetReceipt() => LastReceipt = null;
    public int Total => plan?.Total ?? 0;
    /// <summary>The supply and provisioning requests the run hands in, in its order.</summary>
    public IReadOnlyList<CompanyRequest> Requests => plan?.Pending ?? [];
    /// <summary>The request being handed in at the officer now, or null.</summary>
    public CompanyRequest? HandingIn => phase == Phase.Deliver ? handingIn : null;
    /// <summary>What the run did, oldest first (<see cref="RunLog"/>).</summary>
    public IReadOnlyList<CompactLine> Lines => log.Lines;

    public string? Start()
    {
        if (Active) return null;
        if (core.Activities.Blocker(this, usesJournal: true) is { } busy) return busy;
        // Provisioning missions may ask for fish, which the preparation catches: AutoHook is paused for that.
        if (OtherPlugins.StartBlocker(core.Config.GrandCompany.Provisioning ? RunWork.Fishing : RunWork.None, lookFirst: true) is { } conflict) return conflict;
        if (core.PlaceTest.Running) return L("Finish the trip on the Places page first.");
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null)
            return L("Log in first.");
        if (InDuty) return L("Leave the duty before starting Grand Company missions.");
        var faction = CompanyMissions.CurrentCompany;
        if (faction is < 1 or > 3) return L("Join a Grand Company before starting its missions.");
        if (core.Plans.Catalog == null) return L("The game data is still loading.");
        if (Navigator.CantMove is { } cantMove) return cantMove;
        var options = core.Config.GrandCompany;
        if (!options.Selection.AnyJob) return L("Select at least one crafting or gathering job.");

        company = faction;
        character = Services.PlayerState.ContentId;
        startingGil = GameState.BagCount(1);
        preparation.StartExpedition();
        selection = options.Selection;
        plan = null;
        toPrepare = [];
        prepared = false;
        Paused = Pausing = false;
        Delivered = 0;
        LastReceipt = null;
        Problem = preparationProblem = stopAfterPause = null;
        loadingBy = default;
        started = DateTime.UtcNow;
        Travel.AdvancedUnstuck = core.Config.Security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(core.Config.Security.StuckSeconds, 3, 30));
        core.Config.LastLoop = Key;
        core.Config.Save();
        core.Plans.CheckCharacter();
        DebugLog.BeginSession(Key);
        log.Clear();
        log.Add(L("Started Grand Company supply and provisioning."));
        Note(L("Started Grand Company supply and provisioning."));
        if (!PrepareFromLastVisit()) VisitOfficer();
        return null;
    }

    /// <summary>
    /// With today's list saved from an earlier visit, the items still missing are bought, crafted or gathered first (even when
    /// others are ready already) and the officer is visited only to hand them in; that visit checks the live list against the saved one. Without a saved list, or with
    /// nothing to prepare, the run starts at the officer.
    /// </summary>
    private bool PrepareFromLastVisit()
    {
        var saved = CompanyDay.Recall(core.Config.GrandCompany.OfficerVisits, character, company, GameState.ServerTime());
        if (saved == null) return false;
        if (!saved.SealsUnchanged(CompanyMissions.SealBalance()?.Held))
        {
            DebugLog.Write(Key, "today's list from the last visit, but the seals changed since: reading the officer's list first");
            return false;
        }
        var fromMemory = new CompanyPlan(saved, selection, CompanyMissions.Progress);
        var decision = fromMemory.Next(saved, CompanyOfficer.Stock, false, CompanyOfficer.SealBonus(), CompanyMissions.SealRoom());
        // Some items may be ready already; the visit waits until every missing one is prepared, so it's made once.
        var pending = fromMemory.Pending;
        if (decision.Step is not (CompanyStep.Prepare or CompanyStep.HandIn)
            || pending.All(r => CompanyOfficer.Stock(r.ItemId).LargestStack >= r.Quantity)) return false;
        plan = fromMemory;
        toPrepare = pending;
        DebugLog.Write(Key, $"today's list from the last visit ({saved.Requests.Count} request(s)); preparing {toPrepare.Count} before visiting the officer");
        phase = Phase.Prepare;
        prepared = true;
        preparation.Begin(toPrepare, startingGil);
        Status = preparation.Status;
        log.Add(Status);
        return true;
    }

    private void VisitOfficer()
    {
        phase = Phase.Visit;
        officer.BeginVisit(company);
        Status = L("Visiting your personnel officer");
        log.Add(Status);
    }

    public void Tick()
    {
        if (!Active) return;
        if (!Services.ClientState.IsLoggedIn || Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != character)
        {
            Stop(L("The character changed or logged out."), true, true);
            return;
        }
        if (plan != null && GameState.ServerTime() >= plan.Reset.ToUnixTimeSeconds())
        {
            Stop(L("The daily allowance reset. Start again to read the new requests."), true, true);
            return;
        }
        if (!Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null ||
            Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51])
        {
            if (phase == Phase.Prepare) preparation.InterruptQuiet();
            if (loadingBy == default) loadingBy = DateTime.UtcNow.AddMinutes(2);
            if (DateTime.UtcNow >= loadingBy) Stop(L("The area did not finish loading."), true, true);
            return;
        }
        loadingBy = default;
        if (CompanyMissions.CurrentCompany != company || InDuty || Services.Objects.LocalPlayer.IsDead)
        {
            Stop(L("The character can no longer do these Grand Company missions."), true, true);
            return;
        }
        if (Paused) return;
        var maxMinutes = core.Config.Security.MaxRunMinutes;
        if (maxMinutes > 0 && DateTime.UtcNow - started >= TimeSpan.FromMinutes(maxMinutes))
        {
            Stop(L("The expedition reached the time limit in Security."), true, true);
            return;
        }
        if (Pausing && DateTime.UtcNow >= pauseBy)
        {
            Stop(L("The current action took too long to finish."), true, true);
            return;
        }

        switch (phase)
        {
            case Phase.Visit:
                officer.TickVisit();
                Status = officer.Status;
                if (officer.Ready) ReadAtCounter();
                break;
            case Phase.Read:
                ReadMissions();
                break;
            case Phase.Deliver:
                officer.TickDelivery();
                Status = officer.Status;
                if (officer.SealLimit)
                {
                    if (stopAfterPause is { } stop) Finish(stop, false);
                    else if (officer.SealsToSpend is { } amount)
                        PauseAtCounter(amount == 1 ? L($"Spend at least {amount:N0} company seal, then resume.") : L($"Spend at least {amount:N0} company seals, then resume."), true);
                    else PauseAtCounter(L("Spend company seals, then resume to hand in this request."), true);
                }
                else if (officer.Delivered && officer.Receipt is { } receipt)
                {
                    plan!.Confirm(receipt.Request.JobId);
                    LastReceipt = receipt;
                    remember(receipt.Day with { HeldSeals = CompanyMissions.SealBalance()?.Held });
                    Note($"Hand-in confirmed: job {receipt.Request.JobId}, item {receipt.Request.ItemId} x{receipt.Request.Quantity}, "
                        + $"HQ {receipt.HighQuality}, seal gain {receipt.Seals?.ToString() ?? "unconfirmed"}.");
                    Delivered++;
                    log.Add(L($"Handed in {receipt.Request.Quantity} × {core.Plans.Catalog?.ItemName(receipt.Request.ItemId) ?? ""}"));
                    if (Pausing) FinishPause();
                    else ReadAtCounter();
                }
                break;
            case Phase.Leave:
                officer.TickLeave();
                Status = officer.Status;
                if (officer.Closed)
                {
                    if (toPrepare.Count == 0) Finish(Completion(), false);
                    else
                    {
                        phase = Phase.Prepare;
                        prepared = true;
                        preparation.Begin(toPrepare, startingGil);
                        Status = preparation.Status;
                        log.Add(Status);
                    }
                }
                break;
            case Phase.Prepare:
                preparation.Tick();
                Status = preparation.Status;
                if (preparation.NeedsReview)
                    Finish(preparation.Failure ?? L("Check the result of the last craft before starting again."), true);
                else if (Pausing && (preparation.Paused || preparation.Finished || preparation.Failure != null))
                    FinishPause();
                else if (preparation.Finished || preparation.Failure != null)
                {
                    preparationProblem = preparation.Failure;
                    if (preparationProblem != null) { Note(preparationProblem); log.Add(preparationProblem, true); }
                    preparation.Cancel();
                    VisitOfficer();
                }
                break;
        }
        if (Active && !Paused && phase != Phase.Prepare && officer.Failure is { } failure)
            Finish(failure, true);
    }

    private void ReadAtCounter()
    {
        phase = Phase.Read;
        readBy = DateTime.UtcNow.AddSeconds(12);
        Status = L("Reading today's requests");
    }

    private void ReadMissions()
    {
        if (officer.ReadBoard() is not { } live)
        {
            if (DateTime.UtcNow >= readBy) Finish(L("The officer's mission list could not be read."), true);
            return;
        }
        if (live.Company != company || GameState.ServerTime() >= live.Reset.ToUnixTimeSeconds())
        {
            Finish(L("The officer's list changed. Start again to read today's requests."), true);
            return;
        }
        remember(live with { HeldSeals = CompanyMissions.SealBalance()?.Held });
        plan ??= new CompanyPlan(live, selection, CompanyMissions.Progress);
        var skipped = plan.CappedJobs.Count;
        var decision = plan.Next(live, CompanyOfficer.Stock, prepared, CompanyOfficer.SealBonus(), CompanyMissions.SealRoom());
        foreach (var job in plan.CappedJobs.Skip(skipped))
            Note($"Skipped hand-in for job {job} after reaching maximum level.");
        switch (decision.Step)
        {
            case CompanyStep.HandIn:
                phase = Phase.Deliver;
                handingIn = decision.Requests[0];
                officer.BeginDelivery(decision.Requests[0], decision.HighQuality);
                Status = officer.Status;
                break;
            case CompanyStep.Prepare:
            case CompanyStep.Done:
                toPrepare = decision.Requests;
                phase = Phase.Leave;
                officer.Leave();
                break;
            case CompanyStep.Changed:
                Finish(L("Your requests changed. Start again to read the current list."), true);
                break;
            case CompanyStep.Short:
                if (preparation.ArmouryProblem(decision.Requests) is { } armoury) { Finish(armoury, true); break; }
                var missing = string.Join(", ", decision.Requests.Select(r => core.Plans.Catalog!.ItemName(r.ItemId)));
                Finish(L($"Still needed for hand-in: {missing}.") + (preparationProblem == null ? "" : " " + preparationProblem), true);
                break;
        }
    }

    private static bool InDuty => Services.Condition[ConditionFlag.BoundByDuty] || Services.Condition[ConditionFlag.BoundByDuty56]
        || Services.Condition[ConditionFlag.BoundByDuty95];

    private string Completion()
    {
        if (plan?.CappedJobs is { Count: > 0 } capped)
        {
            var jobs = string.Join(", ", capped.Select(job => ClassJobs.Abbreviation(job)));
            return L($"{Delivered} handed in. Skipped jobs that reached maximum level ({jobs}). Their items stay in your bags.");
        }
        return Total == 0 ? L("No selected missions are outstanding today.")
            : L($"{Delivered} handed in. All selected missions are complete.");
    }

    public void Pause()
    {
        if (!Working || Pausing) return;
        if (phase is Phase.Prepare or Phase.Deliver)
        {
            Pausing = true;
            pauseBy = DateTime.UtcNow.AddMinutes(3);
            if (phase == Phase.Prepare) preparation.Pause();
            return;
        }
        PauseAtCounter(L("Paused"), false);
    }

    private void PauseAtCounter(string why, bool problem)
    {
        officer.Cancel();
        Paused = true;
        Pausing = false;
        Status = why;
        // A plain pause is the player's; the seal limit asks something of them.
        log.Add(why, problem);
        Note(why);
    }

    private void FinishPause()
    {
        if (stopAfterPause is { } stop) { Finish(stop, false); return; }
        if (phase != Phase.Prepare) { PauseAtCounter(L("Paused"), false); return; }
        Paused = true;
        Pausing = false;
        Status = L("Paused");
        log.Add(Status);
    }

    public void Resume()
    {
        if (!Paused) return;
        Paused = false;
        if (phase == Phase.Prepare)
        {
            // The player may have delivered a missing item by hand while the workers were paused.
            prepared = false;
            preparationProblem = null;
            if (preparation.ResumeForOfficer()) return;
            preparation.Cancel();
        }
        VisitOfficer();
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        reason ??= L("Stopped.");
        if (!now && !problem && !Paused && (phase == Phase.Deliver || phase == Phase.Prepare && preparation.FinishesActionFirst))
        {
            if (stopAfterPause is { } first && phase == Phase.Prepare && preparation.CanEndNow) { Finish(first, false); return; }
            stopAfterPause = reason;
            Pause();
            if (phase == Phase.Prepare) preparation.PauseToStop();
            return;
        }
        Finish(reason, problem);
    }

    private void Finish(string text, bool problem)
    {
        if (phase == Phase.Prepare)
        {
            if (preparation.VerifyingTransfer)
            {
                text += " " + CompanyPreparation.TransferProblem;
                problem = true;
            }
            preparation.Cancel();
        }
        else officer.Cancel();
        phase = Phase.Idle;
        Paused = Pausing = false;
        stopAfterPause = null;
        Problem = problem ? text : null;
        Status = text;
        log.Add(text, problem);
        Note(text);
    }

    public void Note(string text) => DebugLog.Write(Key, text);

    /// <summary>Paused from outside (the character didn't stand up): as the Pause button, with the reason in the log.</summary>
    public bool PauseFor(string reason)
    {
        if (!Working || stopAfterPause != null) return false;
        Pause();
        if (!Paused && !Pausing) return false;
        Status = reason;
        log.Add(reason, true);
        Note(reason);
        return true;
    }
    public bool Pausable => true;
    /// <summary>Resumed from outside (another plugin over IPC): as the Resume button, with the reason in the log.</summary>
    public bool ResumeFor(string reason)
    {
        if (!Paused) return false;
        Resume();
        if (Paused) return false;
        log.Add(reason, false);
        Note(reason);
        return true;
    }
    public void Unload() => Stop(L("Provenance was unloaded."), true, true);
}
