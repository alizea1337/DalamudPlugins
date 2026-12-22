using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Run;

internal sealed class MechRun(CoreContext core)
{
    private enum Step { Idle, Choose, Panel, Apply, Lottery, CounterTrip, Counter, Purchase, Board, Boarding, Field, Join, Joining, Work, Target, Scanner, Result }
    private readonly Travel travel = new() { FailFast = true };
    private readonly Dictionary<uint, DateTime> used = new();
    private MechEventWatch eventWatch = new();
    private bool purchaseRecorded;
    private CosmicReadWait readWait = new();
    private Step step;
    private Planet planet;
    private ulong character;
    private MechSite site = null!;
    private CosmicNpc counter = null!;
    private MechMark? target;
    private IReadOnlyList<QuestionShape> application = [], priceQuestion = [], requestQuestion = [];
    private bool mayPilot, groundOnly, entered, submitted, accepted, lost, needsLicence, triedCounter, spoke, requested, applied;
    private bool joined, joinOffered, delivered, confirmedEnd, personalReward, points;
    private int price, credits, contribution, loads;
    private DateTime by, next, progressBy, scannerArrived, refresh;
    public (uint Id, long Ends) Event { get; private set; }
    public bool Done => step == Step.Idle;
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public bool OwnsOperation
    {
        get
        {
            if (!Services.Framework.IsInFrameworkUpdateThread || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId != character ||
                confirmedEnd || personalReward || GameState.ServerTime() >= Event.Ends) return false;
            var op = MechOperation.Read();
            return (op.Id, op.Ends) == Event && (op.Joined || joined || !lost && (submitted || accepted || op.Submitted || op.Accepted));
        }
    }
    private bool AllowsPilot => mayPilot && core.Config.Cosmic.ApplyAsPilot && !groundOnly;
    private bool CanBuy(int amount) => CosmicSideRules.CanBuyLicence(AllowsPilot, core.Config.Cosmic.BuyPilotLicence,
        GameState.CurrencyCount(planet.CreditItem()), amount);
    private static bool Open(MechEvent op) => CosmicSideRules.RegistrationOpen(op, GameState.ServerTime());

    public bool TryStart(Planet p, MechEvent op, bool applyAsPilot)
    {
        if (!Done || ArtifactSearch.Dialogue || ArtifactSearch.AppraisalOpen || MechOperation.Site(op, p) is not { } found) return false;
        planet = p; site = found; mayPilot = applyAsPilot; Event = (op.Id, op.Ends);
        character = Services.PlayerState.ContentId;
        readWait = new();
        eventWatch = new();
        purchaseRecorded = false;
        entered = groundOnly = lost = needsLicence = triedCounter = spoke = requested = applied = false;
        joinOffered = delivered = confirmedEnd = personalReward = points = false;
        submitted = op.Submitted; accepted = op.Accepted; joined = op.Joined;
        contribution = MechOperation.Contribution(); points = joined && contribution > 0;
        used.Clear(); target = null; loads = 0; Failure = null;
        application = Questions.Addon(16991);
        priceQuestion = Questions.Raw(MechOperation.Counter, 1, 0);
        requestQuestion = Questions.Raw(MechOperation.Counter, 1, 5);
        price = 0;
        Game.Cosmic.CloseBoard();
        Services.Chat.LogMessage += OnLog;
        if (!op.Joined && (op.Submitted || op.Accepted)) WaitForLottery();
        else Set(Step.Choose, L($"Preparing for {site.Name}"));
        return true;
    }

    private void OnLog(ILogMessage message)
    {
        if (MechObjectives.LicenceMissing(message.LogMessageId, applied, submitted || accepted))
        { needsLicence = true; return; }
        switch (message.LogMessageId)
        {
            case 10831: submitted = true; break;
            case 10835: submitted = accepted = true; break;
            case 10838 when submitted || applied: lost = true; accepted = false; break;
            case 10844: joinOffered = true; break;
            case 10845: joined = true; break;
            case 10851 when joined: points = true; Progress(); break;
            case 10864 when joined: delivered = true; Progress(); break;
            case 10855 when joined: confirmedEnd = true; break;
            case 10859 when joined: personalReward = true; break;
            case 10892 when applied || submitted:
                lost = true; submitted = false; Failure = L("Your pilot application was withdrawn."); break;
            case 10837 when accepted: case 10846: case 10847: case 10849 when joined: case 10853 when joined: case 10856:
                joined = accepted = submitted = false; lost = true;
                Failure = L("The game ended your participation in this mech operation."); break;
        }
    }

    public void Tick()
    {
        if (Done) return;
        var now = DateTime.UtcNow;
        if (Failure is { } reported) { Fail(reported); return; }
        var unavailable = StellarPlayer.Unavailable(character, planet.Territory(), waitForRevival: false);
        if (readWait.Pending(now, !unavailable))
        {
            eventWatch.Unreadable();
            return;
        }
        if (by != default) by += readWait.ResumedAfter;
        if (progressBy != default) progressBy += readWait.ResumedAfter;
        if (unavailable) { Fail(L("The character or mission data could not be read in time.")); return; }
        if (StellarPlayer.LoggedOut || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId != character || Game.Cosmic.CurrentPlanet != planet ||
            Game.Cosmic.ActiveMission != 0 || Services.Objects.LocalPlayer is not { IsDead: false } ||
            GameState.CurrentJob is < 8 or > 18 || Services.Condition[ConditionFlag.InDutyQueue])
        { Fail(L("The character, planet or duty changed during the mech operation.")); return; }
        if (personalReward || confirmedEnd && points) { Finish(L($"Completed {site.Name} with a confirmed contribution.")); return; }
        var op = MechOperation.Read();
        var serverTime = GameState.ServerTime();
        var observation = eventWatch.Observe(now, (op.Id, op.Ends) == Event, serverTime >= Event.Ends || confirmedEnd || step == Step.Result);
        if (observation == MechObservation.Wait) return;
        if (observation == MechObservation.Ended)
        {
            if (step != Step.Result) { CancelTravel(); Set(Step.Result, L("Checking the operation result and your contribution"), 12); }
            else if (now >= by) Fail(L("The mech operation ended without a confirmed personal contribution."));
            return;
        }
        if (op.Submitted) submitted = true;
        if (op.Accepted && !lost) accepted = true;
        if (op.Joined) joined = true;
        if (accepted && !AllowsPilot) { Fail(L("The pilot option is off. Your pilot selection is waiting in the game.")); return; }
        if (step is Step.Panel or Step.Apply && (submitted || accepted || lost))
        {
            ClosePanel();
            WaitForLottery();
        }
        if (step == Step.Lottery)
        {
            if (needsLicence && !submitted && !accepted && !lost) { Licence(op); return; }
            switch (MechObjectives.PilotSelection(op, serverTime, accepted, lost))
            {
                case MechWork.Board: ClosePanel(); Set(Step.Board, L("Boarding the selected mech"), 60); break;
                case MechWork.Ground: ClosePanel(); Set(Step.Choose, L("Pilot lottery lost. Joining ground support"), 150); break;
                case MechWork.WaitSelection: if (submitted) Status = L("Waiting for pilot selection"); break;
                case MechWork.None: Fail(L("The game did not confirm the pilot lottery result after registration closed.")); break;
            }
            return;
        }
        if (step is Step.Work or Step.Target or Step.Scanner)
        {
            var score = MechOperation.Contribution();
            if (score > contribution) { contribution = score; points = true; Progress(); }
        }
        if (MechObjectives.TimedOut(now, by, progressBy, step == Step.Work))
        { Fail(step == Step.Work ? L("The mech operation did not confirm any further contribution.") : L($"Timed out while {Status.TrimEnd('.').ToLowerInvariant()}.")); return; }
        if (step is Step.CounterTrip or Step.Field or Step.Target)
        {
            if (step == Step.CounterTrip && (!CanBuy(1) || !Open(op))) { CancelTravel(); groundOnly = true; Set(Step.Choose, L("Waiting for ground support"), 120); return; }
            if (step == Step.Target && (!op.Joined || !op.Active)) { CancelTravel(); Set(Step.Choose, L("Checking mech operation participation")); return; }
            if (step == Step.Target && now >= refresh && target is { } previous)
            {
                refresh = now.AddMilliseconds(600);
                target = MechOperation.Marks(site, accepted, previous.Object.Station).FirstOrDefault(m => m.Key == previous.Key);
                if (target == null) { CancelTravel(); Set(Step.Work, L($"Contributing to {site.Name}"), 80); return; }
            }
            travel.Tick(); Status = travel.Status;
            if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? L("Could not reach the mech operation.")); return; }
            if (travel.Current == Travel.State.Arrived)
            {
                if (step == Step.CounterTrip) Set(Step.Counter, L("Requesting one pilot application from Alerot"), 45);
                else if (step == Step.Field) Set(Step.Join, L("Joining the ground support team"), 90);
                else if (target is { Object.Station: not MechStation.None }) AtStation();
                else Set(Step.Work, L($"Contributing to {site.Name}"), 80);
            }
            return;
        }
        if (now < next) return;
        next = now.AddMilliseconds(350);
        switch (step)
        {
            case Step.Choose: Choose(op); break;
            case Step.Panel:
                if (needsLicence) { Licence(op); break; }
                if (!AllowsPilot || !Open(op)) { groundOnly = true; Set(Step.Choose, L("Waiting for ground support"), 120); break; }
                if (Scene.Busy || ArtifactSearch.Dialogue) break;
                if (Interact.IsOpen(MechOperation.EntryName))
                {
                    if (MechOperation.ClickNamed(MechOperation.EntryName, 16829, () => applied = true, 33, 34))
                        Set(Step.Apply, L("Checking the pilot application"), 20);
                    else if (MechOperation.ApplicationUnavailable()) Licence(op);
                }
                else if (!entered && MechOperation.OpenPanel()) entered = true;
                break;
            case Step.Apply:
                if (needsLicence) { Licence(op); break; }
                if (AllowsPilot && Open(op) && ArtifactSearch.CanConfirm() &&
                    Questions.Answer(application) == QuestionAnswer.Answered) WaitForLottery();
                break;
            case Step.Counter: Counter(op); break;
            case Step.Purchase:
                if (price <= 0 || credits - GameState.CurrencyCount(planet.CreditItem()) != price) break;
                if (ArtifactSearch.Dialogue)
                {
                    if (Services.Targets.Target?.BaseId == counter.Id && !Scene.Busy) { if (!Interact.SkipTalk()) ArtifactSearch.Choose(ArtifactSearch.Text(MechOperation.Counter, 10)); }
                    break;
                }
                needsLicence = false; entered = applied = false;
                Set(Step.Choose, L("Pilot application purchased. Checking registration"), 120);
                break;
            case Step.Board:
                if (op.Joined && MechOperation.Piloting(site)) { StartWork(); break; }
                if (accepted && AllowsPilot && !Scene.Busy && !ArtifactSearch.Dialogue && MechOperation.Board())
                    Set(Step.Boarding, L("Waiting for the mech to reach the operation"), 100);
                break;
            case Step.Boarding:
                if (op.Joined && MechOperation.Piloting(site)) StartWork();
                break;
            case Step.Join:
                if (op.Joined) { StartWork(); break; }
                if (op.Active && !Scene.Busy && !ArtifactSearch.Dialogue && Services.Objects.LocalPlayer is { } support &&
                    Vector3.Distance(support.Position, site.Entrance) <= 30f && MechOperation.Join(site.Name, joinOffered))
                    Set(Step.Joining, L("Checking ground support registration"));
                break;
            case Step.Joining:
                if (op.Joined) StartWork();
                break;
            case Step.Work: Work(op, now); break;
            case Step.Scanner:
                if (target != null && MechObjectives.Supplied(target.Object.Station, delivered, MechOperation.HasFormula) ||
                    now - scannerArrived >= TimeSpan.FromSeconds(7))
                {
                    if (target != null) used[target.Key] = now.AddSeconds(12);
                    loads = 0;
                    target = null;
                    Set(Step.Work, L($"Contributing to {site.Name}"), 80);
                }
                break;
        }
    }

    private void Choose(MechEvent op)
    {
        var role = CosmicSideRules.Mech(op with { Submitted = submitted, Accepted = accepted }, GameState.ServerTime(), AllowsPilot, lost);
        switch (role)
        {
            case MechWork.Apply: Set(Step.Panel, L("Opening pilot registration")); break;
            case MechWork.WaitSelection: WaitForLottery(); break;
            case MechWork.Board: Set(Step.Board, L("Boarding the selected mech"), 60); break;
            case MechWork.Support: case MechWork.Pilot: StartWork(); break;
            case MechWork.Ground:
                ClosePanel();
                TravelTo(site.Name, site.Entrance, 8, () => site.Entrance, false);
                Set(Step.Field, L($"Travelling to {site.Name} for ground support"), 210);
                break;
        }
    }

    private void WaitForLottery()
    {
        step = Step.Lottery;
        Status = submitted || accepted ? L("Waiting for pilot selection") : L("Waiting for the pilot application receipt");
    }

    private void Licence(MechEvent op)
    {
        ClosePanel();
        if (!CanBuy(1) || !MayIssue(op) || triedCounter || MechOperation.CounterNpc(planet) is not { } npc)
        { groundOnly = true; Set(Step.Choose, L("Waiting for ground support"), 150); return; }
        triedCounter = true; counter = npc;
        TravelTo("Alerot", npc.Position, 3f, () => MechOperation.CounterNpc(planet) is { } here ? ArtifactSearch.Npc(here.Id)?.Position : null, false);
        Set(Step.CounterTrip, L("Travelling to Alerot for a pilot application"), 150);
    }

    private bool MayIssue(MechEvent op) => Services.PlayerState.IsLoaded && CosmicSideRules.MayIssueLicence(
        core.Config.Cosmic.PilotPurchases ??= [], Services.PlayerState.ContentId, op, GameState.ServerTime());

    private bool RecordPurchase(MechEvent op)
    {
        if (!CanBuy(price) || !MayIssue(op)) return false;
        var now = GameState.ServerTime();
        var issued = core.Config.Cosmic.PilotPurchases;
        issued.RemoveAll(r => r.Ends <= now);
        issued.Add(new(Services.PlayerState.ContentId, op.Id, op.Ends));
        // Save before issuing the only priced click. A disconnect after the click can leave its receipt unavailable.
        core.Config.Save();
        purchaseRecorded = true;
        return true;
    }

    private void Counter(MechEvent op)
    {
        if (purchaseRecorded) { Fail(L("The pilot application purchase was not confirmed. Check your credits and application.")); return; }
        if (!CanBuy(1) || !MayIssue(op))
        { Fail(L("Pilot registration or the authorised credit balance changed at Alerot's counter.")); return; }
        if (!spoke)
        {
            if (Scene.Busy || ArtifactSearch.Dialogue || MechOperation.CounterNpc(planet) is not { } npc || ArtifactSearch.Npc(npc.Id) is not { } actor) return;
            if (Interact.RefusalOnFoot(actor) is { } why) { Fail(why); return; }
            counter = npc; spoke = Interact.With(actor); return;
        }
        if (Services.Targets.Target?.BaseId != counter.Id) { Fail(L("Alerot is no longer selected.")); return; }
        int shown = MechOperation.PriceQuote(planet);
        if (shown > 0) price = shown;
        if (Scene.Busy) return;
        if (Interact.IsOpen("SelectYesno"))
        {
            if (!requested || !CanBuy(price) || !ArtifactSearch.CanConfirm()) return;
            credits = GameState.CurrencyCount(planet.CreditItem());
            bool priced = MechOperation.PriceQuote(planet, "SelectYesno") == price;
            var known = priced ? priceQuestion : requestQuestion;
            if (QuestionShape.AnyFits(Questions.Prompt(), known) && RecordPurchase(op) && Questions.Answer(known) == QuestionAnswer.Answered)
                Set(Step.Purchase, L("Checking the pilot application's credit receipt"), 25);
        }
        else if (Interact.IsOpen("SelectString"))
        {
            if (!requested) { requested = ArtifactSearch.Choose(ArtifactSearch.Text(MechOperation.Counter, 7)); return; }
            if (CanBuy(price) && MechOperation.PriceQuote(planet, "SelectString") == price)
            {
                credits = GameState.CurrencyCount(planet.CreditItem());
                if (ArtifactSearch.Choose(MechOperation.YesLabel(), () => RecordPurchase(op)))
                    Set(Step.Purchase, L("Checking the pilot application's credit receipt"), 25);
            }
            else ArtifactSearch.Choose(MechOperation.PlanetLabel(planet));
        }
        else Interact.SkipTalk();
    }

    private void StartWork()
    {
        joined = true; progressBy = DateTime.UtcNow.AddSeconds(75);
        Set(Step.Work, L($"Contributing to {site.Name}"), 80);
    }

    private void Progress()
    {
        progressBy = DateTime.UtcNow.AddSeconds(75);
    }

    private void Work(MechEvent op, DateTime now)
    {
        if (!op.Active || !op.Joined || Scene.Busy || ArtifactSearch.Dialogue) return;
        bool pilot = MechOperation.Piloting(site);
        if (accepted != pilot || pilot && !AllowsPilot) return;
        if (Services.Objects.LocalPlayer is not { } me) return;
        var station = site.Objectives.Station(pilot, MechOperation.HasFormula, loads);
        var marks = MechOperation.Marks(site, pilot, station);
        if (station != MechStation.None && marks.All(m => used.TryGetValue(m.Key, out var time) && now < time))
        { station = MechStation.None; marks = MechOperation.Marks(site, pilot, station); }
        if (target != null) target = marks.FirstOrDefault(m => m.Key == target.Key);
        target ??= marks.Where(m => !used.TryGetValue(m.Key, out var time) || now >= time)
            .OrderBy(m => Vector3.Distance(me.Position, m.At)).FirstOrDefault();
        if (target == null) return;
        var device = station != MechStation.None;
        var name = station switch { MechStation.Tank => L("the formula tank"), MechStation.Scanner => L("the field scanner"), _ => L("the operation target") };
        if (Vector3.Distance(me.Position, target.At) > (device ? 2.8f : 7f))
        {
            TravelTo(name, target.At, device ? 2f : 5f, () => target?.At, true);
            refresh = now.AddMilliseconds(600);
            if (device) delivered = false;
            Set(Step.Target, L($"Approaching {name}"), 65);
            return;
        }
        if (device)
        {
            delivered = false; AtStation();
            return;
        }
        if (MechOperation.Work(site, pilot, target))
        {
            used[target.Key] = now.AddSeconds(5);
            if (!pilot) loads++;
            target = null; next = now.AddSeconds(2);
        }
    }

    private void AtStation()
    {
        scannerArrived = DateTime.UtcNow;
        Set(Step.Scanner, target?.Object.Station == MechStation.Tank ? L("Replenishing the sprayer at a formula tank") : L("Delivering gathered resources to the field scanner"), 12);
    }

    private void TravelTo(string label, Vector3 at, float range, Func<Vector3?> exact, bool participating)
    {
        travel.OnFoot = participating; travel.NoFly = participating; travel.KeepMount = participating && accepted;
        travel.GoTo(label, planet.Territory(), new(at.X, at.Z), range, exact, at.Y);
    }
    private void ClosePanel()
    {
        if (entered && Interact.IsOpen(MechOperation.EntryName) && !Scene.Busy && !ArtifactSearch.Dialogue)
            Interact.Close(MechOperation.EntryName);
    }
    private void Set(Step value, string text, int seconds = 25) { step = value; Status = text; by = DateTime.UtcNow.AddSeconds(seconds); next = default; }
    private void CancelTravel() { if (step is Step.CounterTrip or Step.Field or Step.Target) travel.Cancel(); }
    private void Finish(string message) { Stop(); Status = message; }
    private void Fail(string reason) { Failure = reason; Finish(reason); }
    public void Stop()
    {
        if (Done) return;
        CancelTravel();
        if (step == Step.Counter) Interact.StopApproach();
        Services.Chat.LogMessage -= OnLog;
        step = Step.Idle;
    }
}
