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

namespace Provenance.Modules.Cosmic.Run;

internal sealed class MechRun(CoreContext core)
{
    private enum Step { Idle, Choose, Panel, Apply, Lottery, CounterTrip, Counter, Purchase, Board, Boarding, Field, Join, Joining, Work, Target, Scanner, Result }
    private readonly Travel travel = new() { FailFast = true };
    private readonly Dictionary<uint, DateTime> used = new();
    private Step step;
    private Planet planet;
    private MechSite site = null!;
    private CosmicNpc counter = null!;
    private MechMark? target;
    private IReadOnlyList<QuestionShape> application = [], purchase = [];
    private bool mayPilot, groundOnly, entered, submitted, accepted, lost, needsLicence, triedCounter, spoke, requested, applied;
    private bool joined, joinOffered, scannerReady, delivered, confirmedEnd, personalReward, points;
    private int price, credits, contribution, loads;
    private DateTime by, next, progressBy;
    public (uint Id, long Ends) Event { get; private set; }
    public bool Done => step == Step.Idle;
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    private bool AllowsPilot => mayPilot && core.Config.Cosmic.ApplyAsPilot && !groundOnly;
    private bool CanBuy(int amount) => CosmicSideRules.CanBuyLicence(AllowsPilot, core.Config.Cosmic.BuyPilotLicence,
        GameState.CurrencyCount(planet.CreditItem()), amount);
    private static bool Open(MechEvent op) => CosmicSideRules.RegistrationOpen(op, GameState.ServerTime());

    public bool TryStart(Planet p, MechEvent op, bool applyAsPilot)
    {
        if (!Done || ArtifactSearch.Dialogue || ArtifactSearch.AppraisalOpen || MechOperation.Site(op, p) is not { } found) return false;
        planet = p; site = found; mayPilot = applyAsPilot; Event = (op.Id, op.Ends);
        entered = groundOnly = lost = needsLicence = triedCounter = spoke = requested = applied = false;
        joinOffered = scannerReady = delivered = confirmedEnd = personalReward = points = false;
        submitted = op.Submitted; accepted = op.Accepted; joined = op.Joined;
        contribution = MechOperation.Contribution(); points = joined && contribution > 0;
        used.Clear(); target = null; loads = 0; Failure = null;
        application = Questions.Addon(16991); purchase = Questions.Raw(MechOperation.Counter, 1, 0, 5);
        price = 0;
        Game.Cosmic.CloseBoard();
        Services.Chat.LogMessage += OnLog;
        Set(Step.Choose, $"Preparing for {site.Name}");
        return true;
    }

    private void OnLog(ILogMessage message)
    {
        switch (message.LogMessageId)
        {
            case 10831: submitted = true; break;
            case 10835: submitted = accepted = true; break;
            case 10838 when submitted || applied: lost = true; accepted = false; break;
            case 10844: joinOffered = true; break;
            case 10845: joined = true; break;
            case 10851 when joined: points = true; progressBy = DateTime.UtcNow.AddSeconds(75); break;
            case 10864 when joined: delivered = true; progressBy = DateTime.UtcNow.AddSeconds(75); break;
            case 10855 when joined: confirmedEnd = true; break;
            case 10859 when joined: personalReward = true; break;
            case 10894 when step is Step.Panel or Step.Apply: needsLicence = true; break;
            case 10837 when accepted: case 10846: case 10847: case 10849 when joined: case 10853 when joined: case 10856:
                Failure = "The game ended your participation in this mech operation."; break;
        }
    }

    public void Tick()
    {
        if (Done) return;
        var now = DateTime.UtcNow;
        if (Failure is { } reported) { Fail(reported); return; }
        if (Game.Cosmic.CurrentPlanet != planet || Game.Cosmic.ActiveMission != 0 || Services.Objects.LocalPlayer is not { IsDead: false } ||
            GameState.CurrentJob is < 8 or > 18 || Services.Condition[ConditionFlag.InDutyQueue])
        { Fail("The character, planet or duty changed during the mech operation."); return; }
        if (personalReward || confirmedEnd && points) { Finish($"Completed {site.Name} with a confirmed contribution."); return; }
        var op = MechOperation.Read();
        if (op.Id != Event.Id || op.Ends != Event.Ends || GameState.ServerTime() >= Event.Ends || confirmedEnd)
        {
            if (step != Step.Result) { CancelTravel(); Set(Step.Result, "Checking the operation result and your contribution", 12); }
            else if (now >= by) Fail("The mech operation ended without a confirmed personal contribution.");
            return;
        }
        if (op.Submitted) submitted = true;
        if (op.Accepted && !lost) accepted = true;
        if (op.Joined) joined = true;
        if (accepted && !AllowsPilot) { Fail("The pilot option is off. Your pilot selection is waiting in the game."); return; }
        if (now >= by) { Fail($"Timed out while {Status.TrimEnd('.').ToLowerInvariant()}."); return; }
        if (step is Step.CounterTrip or Step.Field or Step.Target)
        {
            if (step == Step.CounterTrip && (!CanBuy(1) || !Open(op))) { CancelTravel(); groundOnly = true; Set(Step.Choose, "Waiting for ground support", 120); return; }
            if (step == Step.Target && (!op.Joined || !op.Active)) { CancelTravel(); Set(Step.Choose, "Checking mech operation participation"); return; }
            travel.Tick(); Status = travel.Status;
            if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? "Could not reach the mech operation."); return; }
            if (travel.Current == Travel.State.Arrived)
            {
                if (step == Step.CounterTrip) Set(Step.Counter, "Requesting one pilot application from Alerot", 45);
                else if (step == Step.Field) Set(Step.Join, "Joining the ground support team", 90);
                else if (target is { Scanner: true }) Set(Step.Scanner, "Delivering gathered resources to the field scanner", 12);
                else Set(Step.Work, $"Contributing to {site.Name}", 80);
            }
            return;
        }
        if (now < next) return;
        next = now.AddMilliseconds(350);
        switch (step)
        {
            case Step.Choose: Choose(op); break;
            case Step.Panel:
                if (submitted || accepted) { Set(Step.Lottery, "Waiting for pilot selection", 180); break; }
                if (needsLicence) { Licence(op); break; }
                if (!AllowsPilot || !Open(op)) { groundOnly = true; Set(Step.Choose, "Waiting for ground support", 120); break; }
                if (Scene.Busy || ArtifactSearch.Dialogue) break;
                if (Interact.IsOpen(MechOperation.EntryName))
                {
                    if (MechOperation.ClickNamed(MechOperation.EntryName, 16829, 33, 34))
                    { applied = true; Set(Step.Apply, "Checking the pilot application", 20); }
                    else if (MechOperation.ApplicationUnavailable()) Licence(op);
                }
                else if (!entered && MechOperation.OpenPanel()) entered = true;
                break;
            case Step.Apply:
                if (submitted || accepted) { ClosePanel(); Set(Step.Lottery, "Waiting for pilot selection", 180); break; }
                if (needsLicence) { Licence(op); break; }
                if (AllowsPilot && Open(op) && !Scene.Busy && Interact.IsOpen("SelectYesno") &&
                    Questions.Answer(application) == QuestionAnswer.Answered) Set(Step.Lottery, "Waiting for the pilot application receipt", 180);
                break;
            case Step.Lottery:
                if (needsLicence && !submitted) { Licence(op); break; }
                if (accepted) { ClosePanel(); Set(Step.Board, "Boarding the selected mech", 60); break; }
                if (lost) { ClosePanel(); Set(Step.Choose, "Pilot lottery lost. Joining ground support", 150); }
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
                Set(Step.Choose, "Pilot application purchased. Checking registration", 120);
                break;
            case Step.Board:
                if (op.Joined && MechOperation.Piloting(site)) { StartWork(); break; }
                if (accepted && AllowsPilot && !Scene.Busy && !ArtifactSearch.Dialogue && MechOperation.Board())
                    Set(Step.Boarding, "Waiting for the mech to reach the operation", 100);
                break;
            case Step.Boarding:
                if (op.Joined && MechOperation.Piloting(site)) StartWork();
                break;
            case Step.Join:
                if (op.Joined) { StartWork(); break; }
                if (op.Active && joinOffered && !Scene.Busy && !ArtifactSearch.Dialogue && MechOperation.Join())
                    Set(Step.Joining, "Checking ground support registration");
                break;
            case Step.Joining:
                if (op.Joined) StartWork();
                break;
            case Step.Work: Work(op, now); break;
            case Step.Scanner:
                if (delivered || target != null && used.TryGetValue(target.Layout, out var arrival) && now - arrival >= TimeSpan.FromSeconds(7))
                {
                    if (delivered) { loads = 0; scannerReady = false; }
                    target = null;
                    Set(Step.Work, $"Contributing to {site.Name}", 80);
                }
                break;
        }
    }

    private void Choose(MechEvent op)
    {
        var role = CosmicSideRules.Mech(op with { Submitted = submitted, Accepted = accepted }, GameState.ServerTime(), AllowsPilot, lost);
        switch (role)
        {
            case MechWork.Apply: Set(Step.Panel, "Opening pilot registration"); break;
            case MechWork.WaitSelection: Set(Step.Lottery, "Waiting for pilot selection", 180); break;
            case MechWork.Board: Set(Step.Board, "Boarding the selected mech", 60); break;
            case MechWork.Support: case MechWork.Pilot: StartWork(); break;
            case MechWork.Ground:
                ClosePanel();
                TravelTo(site.Name, site.Entrance, 8, () => site.Entrance, false);
                Set(Step.Field, $"Travelling to {site.Name} for ground support", 210);
                break;
        }
    }

    private void Licence(MechEvent op)
    {
        ClosePanel();
        if (!CanBuy(1) || !Open(op) || triedCounter || MechOperation.CounterNpc(planet) is not { } npc)
        { groundOnly = true; Set(Step.Choose, "Waiting for ground support", 150); return; }
        triedCounter = true; counter = npc;
        TravelTo("Alerot", npc.Position, 3f, () => MechOperation.CounterNpc(planet) is { } here ? ArtifactSearch.Npc(here.Id)?.Position : null, false);
        Set(Step.CounterTrip, "Travelling to Alerot for a pilot application", 150);
    }

    private void Counter(MechEvent op)
    {
        if (!CanBuy(1) || !Open(op))
        { Fail("Pilot registration or the authorised credit balance changed at Alerot's counter."); return; }
        if (!spoke)
        {
            if (Scene.Busy || ArtifactSearch.Dialogue || MechOperation.CounterNpc(planet) is not { } npc || ArtifactSearch.Npc(npc.Id) is not { } actor) return;
            counter = npc; spoke = Interact.With(actor); return;
        }
        if (Services.Targets.Target?.BaseId != counter.Id) { Fail("Alerot is no longer selected."); return; }
        int shown = MechOperation.PriceQuote(planet);
        if (shown > 0) price = shown;
        if (Scene.Busy) return;
        if (Interact.IsOpen("SelectYesno"))
        {
            if (!requested || !CanBuy(price)) return;
            credits = GameState.CurrencyCount(planet.CreditItem());
            if (Questions.Answer(purchase) == QuestionAnswer.Answered)
                Set(Step.Purchase, "Checking the pilot application's credit receipt", 25);
        }
        else if (Interact.IsOpen("SelectString"))
        {
            if (!requested) requested = ArtifactSearch.Choose(ArtifactSearch.Text(MechOperation.Counter, 7));
            else ArtifactSearch.Choose(MechOperation.PlanetLabel(planet));
        }
        else Interact.SkipTalk();
    }

    private void StartWork()
    {
        joined = true; progressBy = DateTime.UtcNow.AddSeconds(75);
        Set(Step.Work, $"Contributing to {site.Name}", 80);
    }

    private void Work(MechEvent op, DateTime now)
    {
        if (!op.Active || !op.Joined || Scene.Busy || ArtifactSearch.Dialogue) return;
        bool pilot = MechOperation.Piloting(site);
        if (accepted != pilot || pilot && !AllowsPilot) return;
        var score = MechOperation.Contribution();
        if (score > contribution) { contribution = score; points = true; progressBy = now.AddSeconds(75); }
        if (now >= progressBy) { Fail("The mech operation did not confirm any further contribution."); return; }
        if (Services.Objects.LocalPlayer is not { } me) return;
        bool scanner = !pilot && scannerReady;
        var marks = MechOperation.Marks(site, pilot, scanner);
        if (scanner && marks.Count == 0) { scannerReady = false; target = null; return; }
        if (target != null && !marks.Any(m => m.Layout == target.Layout)) target = null;
        target ??= marks.Where(m => !used.TryGetValue(m.Layout, out var time) || now >= time)
            .OrderBy(m => Vector3.Distance(me.Position, m.At)).FirstOrDefault();
        if (target == null) return;
        if (Vector3.Distance(me.Position, target.At) > (scanner ? 2.8f : 7f))
        {
            var mark = target;
            TravelTo(scanner ? "the field scanner" : "the operation target", mark.At, scanner ? 2f : 5f,
                () => MechOperation.Marks(site, pilot, scanner).FirstOrDefault(m => m.Layout == mark.Layout)?.At, true);
            if (scanner) { delivered = false; used[mark.Layout] = now; }
            Set(Step.Target, scanner ? "Taking resources to the field scanner" : "Approaching the operation target", 65);
            return;
        }
        if (scanner)
        {
            delivered = false; used[target.Layout] = now;
            Set(Step.Scanner, "Delivering gathered resources to the field scanner", 12);
            return;
        }
        if (MechOperation.Work(site, pilot, target))
        {
            used[target.Layout] = now.AddSeconds(5);
            if (!pilot && ++loads >= 2) scannerReady = true;
            target = null; next = now.AddSeconds(2);
        }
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
        Services.Chat.LogMessage -= OnLog;
        step = Step.Idle;
    }
}
