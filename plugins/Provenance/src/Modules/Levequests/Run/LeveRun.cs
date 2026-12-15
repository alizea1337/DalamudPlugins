using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Lumina.Excel.Sheets;
using Lumina.Excel;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Levequests.Data;
using Provenance.Modules.Levequests.Game;
using Provenance.Modules.Levequests.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Levequests.Run;

/// <summary>
/// One delivery leve from stock, on the player's click: reconcile with the game, accept it at its counter (bound to the
/// expected leve, cost and budget right before the press and at the confirmation), then set by set reserve the items,
/// talk to the recipient, fill the hand-over window from the picked stacks only, hand over and confirm the set from the
/// bags; answer "Submit additional items?" with Yes while chosen sets remain, and confirm the reward and the closed
/// journal entry at the end. The run state is saved per character before every irreversible step
/// (<see cref="LeveRunState"/>); a stop keeps it, and Continue reconciles again: a pending step the game can't settle
/// pauses for the player and is never repeated. Every wait is bounded and ends in a stop with the reason; an unknown
/// window or question stops the run. Every step writes the probe's fields to the debug log (D12). Framework thread.
/// </summary>
internal sealed unsafe class LeveRun : IActivity
{
    public const string Owner = "levequests";

    private enum Phase { Idle, ToCounter, TalkCounter, Window, Confirm, Leave, ToRecipient, TalkRecipient, Fill, Handed, AfterSet }

    private static readonly TimeSpan WindowLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReceiptLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TravelLimit = TimeSpan.FromMinutes(6);
    private const int MaxTalks = 3;

    /// <summary>"Use … allowances to accept …?" (Addon 1092).</summary>
    private static readonly Lazy<IReadOnlyList<QuestionShape>> AcceptQuestion = new(() => Questions.Addon(1092));
    /// <summary>"Hand over the high-quality item?" (Addon 102434), only when the set hands over high quality.</summary>
    private static readonly Lazy<IReadOnlyList<QuestionShape>> QualityQuestion = new(() => Questions.Addon(102434));

    private readonly CoreContext core;
    private readonly LevequestsModule module;
    private readonly Travel travel = new() { RoofAware = true };
    private Phase phase;
    private DateTime deadline, waitUntil;
    private ulong character;
    private LeveEntry? entry;
    private List<PickedStack> picks = new();
    /// <summary>Per slot: every picker entry of its item was eligible when it was picked.</summary>
    private readonly Dictionary<int, bool> safeCopies = new();
    private bool answered;
    private int talks;
    private long gilBefore;

    public LeveRun(CoreContext core, LevequestsModule module)
    {
        this.core = core;
        this.module = module;
    }

    public string Name => "levequests";
    public string BusyMessage => L("Levequests are under way; stop them first.");
    public bool Active => phase != Phase.Idle;
    public bool Working => Active;
    public bool Paused => false;
    public string Status { get; private set; } = "";
    public string? StatusLine => Active ? Status : null;

    /// <summary>The saved run of the logged-in character, or null.</summary>
    public LeveRunState? State => Character is var id and not 0 && core.Config.LeveRuns.TryGetValue(id, out var s) ? s : null;

    private static ulong Character => Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;

    // ------------------------------------------------------------------ start, continue, forget

    /// <summary>Starts a run for this leve (the page's Start); why it can't, or null. Framework thread.</summary>
    public string? Start(uint leveId)
    {
        if (Blocked() is { } why) return why;
        if (State != null) return L("A levequest run is waiting; continue or forget it first.");
        if (module.Catalogue?.Leve(leveId) is not { } leve) return L("This leve isn't a delivery leve Provenance knows.");
        var settings = core.Config.Levequests;
        var inJournal = LeveGame.InJournal(leveId);
        var allowances = LeveGame.Allowances;
        if (!inJournal)
        {
            if (allowances < 0) return L("Your leves can't be read yet.");
            var spendable = LeveBudget.Spendable(settings.RunLimit, 0, allowances, settings.Reserve);
            switch (LeveBudget.Refusal(leve.Info, spendable, settings.LargeScale))
            {
                case LeveRefusal.LargeScaleOff: return L("Large-scale leves are switched off in the settings.");
                case LeveRefusal.Budget: return L("Not enough allowances above the ones you keep, or above this run's limit.");
            }
        }
        // A new leve needs every set in the bags; one already in the journal (its sets before unknown) needs the next set.
        var sets = inJournal ? 1 : leve.Info.Sets;
        if (CheckStart(leve.Info, sets) is not { } check) return L("Your bags can't be read yet.");
        if (!check.CanStart) return Short(check);
        var id = Character;
        core.Config.LeveRuns[id] = new LeveRunState
        {
            Leve = leveId, Job = leve.Info.Job, Cost = leve.Info.AllowanceCost, Limit = settings.RunLimit, ChosenSets = leve.Info.Sets,
            Started = DateTime.UtcNow,
        };
        core.Config.Save();
        Note($"start: leve {leveId} ({leve.Name}), class {leve.Info.Job}, cost {leve.Info.AllowanceCost}, sets {leve.Info.Sets}, "
             + $"in journal {inJournal}, allowances {allowances}, reserve {settings.Reserve}, limit {settings.RunLimit}");
        Begin(id);
        return null;
    }

    /// <summary>Continues a stopped run: reconciles with the game first (the page's Continue). Why it can't, or null.</summary>
    public string? Continue()
    {
        if (Blocked() is { } why) return why;
        if (State is not { } state) return L("No levequest run is waiting.");
        state.Stopped = false;
        state.StopReason = "";
        core.Config.Save();
        Note($"continue: leve {state.Leve}, pending {state.Pending}, sets {state.ConfirmedSets} of {state.ChosenSets}, spent {state.Spent}");
        Begin(Character);
        return null;
    }

    /// <summary>
    /// Forgets the saved run and lets go of its items (the page's Forget, for a run the player finished or gave up by hand).
    /// Changes nothing in the game.
    /// </summary>
    public void Forget()
    {
        if (Active || State is not { } state) return;
        Note($"forgotten by the player: leve {state.Leve}, pending {state.Pending}, sets {state.ConfirmedSets} of {state.ChosenSets}, spent {state.Spent}");
        core.Config.LeveRuns.Remove(Character);
        core.Reservations.Release(Owner);
        core.Config.Save();
    }

    private string? Blocked()
    {
        if (Active) return BusyMessage;
        if (core.Activities.Blocker(this) is { } busy) return busy;
        if (core.Recovery.Blocker is { } review) return review;
        if (OtherPlugins.StartBlocker(RunWork.None, lookFirst: true) is { } conflict) return conflict;
        if (Character == 0 || Services.Objects.LocalPlayer == null) return L("Log in first.");
        if (GameState.InDuty || Navigator.Busy) return L("Wait until you can travel freely.");
        if (!LeveGame.JournalReady || module.Catalogue == null) return L("Your leves can't be read yet.");
        return null;
    }

    private void Begin(ulong id)
    {
        character = id;
        var security = core.Config.Security;
        Travel.AdvancedUnstuck = security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(security.StuckSeconds, 3, 30));
        entry = module.Catalogue?.Leve(State!.Leve);
        picks.Clear();
        Reconcile();
    }

    // ------------------------------------------------------------------ reconcile

    private void Reconcile()
    {
        if (State is not { } state || entry == null) { End(L("The leve couldn't be found again."), true); return; }
        var set = SetCounts(entry.Info);
        var bags = LeveGame.Counts(set.Keys);
        var inJournal = LeveGame.InJournal(state.Leve);
        var next = LeveReconcile.Run(state, inJournal, bags, set);
        core.Config.Save();
        Step($"reconciled: in journal {inJournal}, next {next.Step} {next.Why}, sets {state.ConfirmedSets} of {state.ChosenSets}, spent {state.Spent}");
        switch (next.Step)
        {
            case LeveStep.Accept:
                if (LeveGame.Allowances is var a && LeveBudget.Spendable(state.Limit, state.Spent, a, core.Config.Levequests.Reserve) < state.Cost)
                { Stop(L("Not enough allowances above the ones you keep, or above this run's limit."), true); return; }
                ToCounter();
                return;
            case LeveStep.HandIn:
                if (!ReserveRemaining(state)) return;
                ToRecipient();
                return;
            case LeveStep.Finished:
                Finish(true);
                return;
            default:
                Stop(PauseText(next.Why), true);
                return;
        }
    }

    private static string PauseText(LevePause why) => why switch
    {
        LevePause.UnresolvedAccept => L("The leve was being accepted, but your journal doesn't show it. Check the counter and your journal; Provenance won't accept it again on its own."),
        LevePause.UnexpectedHandIn => L("A hand-in took a different number of items than the set. Check your bags and your journal."),
        LevePause.LeftJournal => L("The leve left your journal before any set was handed in."),
        LevePause.SetsDone => L("Every chosen set is handed in, but the leve is still in your journal. Finish it by hand."),
        LevePause.UnresolvedContinue => L("Another set was asked for, but the leve left your journal. Check your journal."),
        _ => L("The run needs you to check the leve."),
    };

    // ------------------------------------------------------------------ tick

    public void Tick()
    {
        if (!Active) return;
        var now = DateTime.UtcNow;
        if (Character != character) { Stop(L("The character changed or logged out."), true); return; }
        if (Services.Objects.LocalPlayer == null || GameState.AreaLoads.Loading) return;
        if (now >= deadline) { TimedOut(); return; }
        if (now < waitUntil) return;
        switch (phase)
        {
            case Phase.ToCounter:
            case Phase.ToRecipient:
                TickTravel();
                break;
            case Phase.TalkCounter: TickTalkCounter(now); break;
            case Phase.Window: TickWindow(now); break;
            case Phase.Confirm: TickConfirm(now); break;
            case Phase.Leave: TickLeave(now); break;
            case Phase.TalkRecipient: TickTalkRecipient(now); break;
            case Phase.Fill: TickFill(now); break;
            case Phase.Handed: TickHanded(now); break;
            case Phase.AfterSet: TickAfterSet(now); break;
        }
    }

    private void Enter(Phase next, TimeSpan limit, string status)
    {
        phase = next;
        deadline = DateTime.UtcNow + limit;
        Status = status;
        Note($"phase {next}: {limit.TotalSeconds:0} s");
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);

    private void TimedOut()
    {
        var reason = phase switch
        {
            Phase.ToCounter or Phase.ToRecipient => L("The trip took too long."),
            Phase.TalkCounter => L("The counter's leve window didn't open."),
            Phase.Window => L("The counter window doesn't list this leve. Switch to the leve's class (the window shows that class's leves), then press Continue."),
            Phase.Confirm => L("The journal didn't show the leve in time after accepting. Check your journal, then press Continue."),
            Phase.Leave => L("The conversation at the counter didn't end."),
            Phase.TalkRecipient => L("The recipient's hand-over window didn't open."),
            Phase.Fill => L("The hand-over window couldn't be filled in time."),
            Phase.Handed => L("The bags didn't show the set handed in. Check your bags, then press Continue."),
            Phase.AfterSet => L("Nothing Provenance knows came after the set. Check the conversation, then press Continue."),
            _ => L("A step took too long."),
        };
        Note($"[!] timed out in {phase}");
        Stop(reason, true);
    }

    // ------------------------------------------------------------------ the counter

    private void ToCounter()
    {
        if (entry == null || module.Catalogue?.Counters.GetValueOrDefault(entry.Listing.Counter) is not { } counter || counter.Territory == 0)
        { Stop(L("Provenance doesn't know where this leve's counter is."), true); return; }
        talks = 0;
        if (Interact.Ready(LeveGame.CounterWindow) != null) { Enter(Phase.Window, WindowLimit, L("Reading the counter window")); return; }
        travel.GoTo(counter.NpcName, counter.Territory, new Vector2(counter.Position.X, counter.Position.Z), 3.5f,
            () => Interact.Nearest(ObjectKind.EventNpc, id => id == counter.Npc)?.Position, height: counter.Position.Y, variedEnd: true);
        Enter(Phase.ToCounter, TravelLimit, L($"Travelling to {counter.NpcName}"));
    }

    private void TickTravel()
    {
        travel.Tick();
        Status = travel.Status;
        if (travel.Current == Travel.State.Failed) { Stop(L($"Couldn't get there: {travel.Failure ?? L("the trip failed")}."), true); return; }
        if (travel.Current != Travel.State.Arrived) return;
        talks = 0;
        answered = false;
        if (phase == Phase.ToCounter) Enter(Phase.TalkCounter, WindowLimit, L("Talking to the levemete"));
        else Enter(Phase.TalkRecipient, WindowLimit, L("Talking to the recipient"));
    }

    private void TickTalkCounter(DateTime now)
    {
        if (Interact.Ready(LeveGame.CounterWindow) != null) { Enter(Phase.Window, WindowLimit, L("Reading the counter window")); return; }
        if (Scene.Busy) return;
        if (UnknownQuestion("counter talk")) return;
        if (Interact.Menu() is { Count: > 0 } menu)
        {
            // "Tradecraft Leves." for the crafting classes, "Fieldcraft Leves." for Fisher (GuildleveAssignment 3 and 2).
            var label = SheetText("leve/GuildleveAssignment", entry!.Info.Job == 18 ? 2u : 3u);
            var at = LeveMenu.Find(menu.Select(m => m.Text).ToList(), label);
            if (at < 0) { Unknown("counter menu", "SelectString"); return; }
            menu[at].Select();
            Note($"counter menu: entry {at} of {menu.Count}");
            deadline = now + WindowLimit;
            Wait(0.5);
            return;
        }
        if (Interact.SkipTalk()) { deadline = now + WindowLimit; Wait(0.3); return; }
        Talk(module.Catalogue!.Counters[entry!.Listing.Counter].Npc, now);
    }

    private void Talk(uint npcId, DateTime now)
    {
        if (GameState.Occupied) return;
        if (Interact.Nearest(ObjectKind.EventNpc, id => id == npcId) is not { } npc) { Stop(L("Couldn't find them here."), true); return; }
        if (Interact.Refusal(npc) is { } why) { Stop(L($"Couldn't talk to them: {why}."), true); return; }
        if (++talks > MaxTalks) { Stop(L("Talking to them didn't open anything."), true); return; }
        Interact.With(npc);
        deadline = now + WindowLimit;
        Wait(1);
    }

    private void TickWindow(DateTime now)
    {
        var state = State!;
        var names = module.LeveNames;
        var offers = LeveGame.Offers(names);
        var spendable = LeveBudget.Spendable(state.Limit, state.Spent, LeveGame.Allowances, core.Config.Levequests.Reserve);
        var check = LeveAcceptCheck.Window(entry!.Info, entry.Name, offers, module.LevesNamed, spendable, core.Config.Levequests.LargeScale);
        if (check == AcceptRefusal.NotOffered) { Status = L("Waiting for the counter window to list the leve"); return; }
        if (check != AcceptRefusal.None)
        {
            Note($"[!] counter window refused: {check}, {offers?.Count ?? -1} leve names shown");
            Stop(check switch
            {
                AcceptRefusal.Ambiguous => L("Two leves share this name, so Provenance can't tell them apart. Accept it by hand."),
                AcceptRefusal.LargeScaleOff => L("Large-scale leves are switched off in the settings."),
                AcceptRefusal.OverBudget => L("Not enough allowances above the ones you keep, or above this run's limit."),
                _ => L("The counter window couldn't be read. Nothing was accepted."),
            }, true);
            return;
        }
        if (Scene.Busy) return;
        state.BeginAccept(LeveGame.Allowances);
        core.Config.Save();
        Step($"accepting leve {state.Leve}: cost {state.Cost}, allowances {state.AllowancesBefore}, spendable {spendable}");
        if (!LeveGame.Accept(state.Leve))
        {
            // Nothing was pressed: the decision stands undone.
            state.Clear();
            core.Config.Save();
            return;
        }
        answered = false;
        Enter(Phase.Confirm, ReceiptLimit, L("Waiting for the journal to show the leve"));
    }

    private void TickConfirm(DateTime now)
    {
        var state = State!;
        if (LeveGame.InJournal(state.Leve))
        {
            state.ConfirmAccept();
            core.Config.Save();
            Step($"accepted leve {state.Leve}: spent {state.Spent} this run, allowances now {LeveGame.Allowances}");
            Enter(Phase.Leave, WindowLimit + WindowLimit, L("Leaving the counter"));
            return;
        }
        var yesno = Interact.Ready("SelectYesno");
        if (yesno == null || answered || Scene.Busy) return;
        var prompt = Questions.Prompt();
        var fits = QuestionShape.AnyFits(prompt, AcceptQuestion.Value);
        var check = LeveAcceptCheck.Prompt(entry!.Info, entry.Name, prompt, fits, module.LeveNames);
        if (check == AcceptRefusal.NotOurs || check == AcceptRefusal.Unreadable && !fits) { Unknown("accept confirmation", "SelectYesno"); return; }
        if (check != AcceptRefusal.None)
        {
            Note($"[!] accept confirmation refused: {check}");
            Stop(L("The acceptance asks about a different leve or cost than expected, so it was left for you. Nothing was confirmed."), true);
            return;
        }
        switch (Questions.Answer(AcceptQuestion.Value))
        {
            case QuestionAnswer.None: return;
            case QuestionAnswer.NotOurs: Unknown("accept confirmation", "SelectYesno"); return;
            case QuestionAnswer.Unclickable: Stop(Questions.UnclickableReason, true); return;
        }
        answered = true;
        Note("accept confirmation answered Yes");
        deadline = now + ReceiptLimit;
    }

    private void TickLeave(DateTime now)
    {
        if (Scene.Busy) return;
        if (Interact.IsOpen(LeveGame.CounterWindow)) { Interact.Close(LeveGame.CounterWindow); Wait(0.5); return; }
        if (UnknownQuestion("leaving the counter")) return;
        if (Interact.Menu() is { Count: > 0 } menu)
        {
            // "Nothing." (GuildleveAssignment 8).
            var at = LeveMenu.Find(menu.Select(m => m.Text).ToList(), SheetText("leve/GuildleveAssignment", 8));
            if (at < 0) { Unknown("counter menu on leaving", "SelectString"); return; }
            menu[at].Select();
            Wait(0.5);
            return;
        }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        if (GameState.Occupied) return;
        if (!ReserveRemaining(State!)) return;
        ToRecipient();
    }

    // ------------------------------------------------------------------ the hand-in

    /// <summary>Holds the items for every set still to hand in, so no other activity uses them meanwhile.</summary>
    private bool ReserveRemaining(LeveRunState state)
    {
        var left = state.ChosenSets - state.ConfirmedSets;
        // An adopted leve's sets before the run are unknown: the next set is enough to go on (the prompt decides the rest).
        var sets = state.Adopted ? 1 : left;
        if (CheckStart(entry!.Info, sets) is not { } check) { Stop(L("Your bags can't be read."), true); return false; }
        if (!check.CanStart) { Stop(Short(check), true); return false; }
        core.Reservations.Release(Owner);
        foreach (var ((item, hq), count) in check.Reserve)
            if (!core.Reservations.Reserve(Owner, item, hq, count)) { Stop(L("The items for the leve couldn't be held for it."), true); return false; }
        Note($"reserved: {string.Join(", ", check.Reserve.Select(r => $"{r.Key.Item}{(r.Key.Hq ? " HQ" : "")} x{r.Value}"))}");
        return true;
    }

    private void ToRecipient()
    {
        var e = entry!;
        if (e.RecipientTerritory == 0) { Stop(L("Provenance doesn't know where this leve's recipient is."), true); return; }
        talks = 0;
        answered = false;
        if (Interact.Ready("Request") != null) { Enter(Phase.Fill, WindowLimit, L("Filling the hand-over window")); return; }
        var name = NpcName(e.RecipientNpc);
        travel.GoTo(name, e.RecipientTerritory, new Vector2(e.RecipientPosition.X, e.RecipientPosition.Z), 3.5f,
            () => Interact.Nearest(ObjectKind.EventNpc, id => id == e.RecipientNpc)?.Position, height: e.RecipientPosition.Y, variedEnd: true);
        Enter(Phase.ToRecipient, TravelLimit, L($"Travelling to {name}"));
    }

    private void TickTalkRecipient(DateTime now)
    {
        if (Interact.Ready("Request") != null)
        {
            ContinueResolved();
            Enter(Phase.Fill, WindowLimit, L("Filling the hand-over window"));
            return;
        }
        if (Scene.Busy) return;
        if (UnknownQuestion("recipient talk")) return;
        if (Interact.Menu() is { Count: > 0 } menu)
        {
            // Several leves for this recipient: the one with this leve's name, exactly.
            var at = LeveMenu.Find(menu.Select(m => m.Text).ToList(), entry!.Name);
            if (at < 0) { Unknown("recipient menu", "SelectString"); return; }
            menu[at].Select();
            deadline = now + WindowLimit;
            Wait(0.5);
            return;
        }
        if (Interact.SkipTalk()) { deadline = now + WindowLimit; Wait(0.3); return; }
        Talk(entry!.RecipientNpc, now);
    }

    /// <summary>A Request window after "Submit additional items?" was answered: that pending answer is settled.</summary>
    private void ContinueResolved()
    {
        if (State is { Pending: LevePending.Continue } state)
        {
            state.Clear();
            core.Config.Save();
        }
    }

    private void TickFill(DateTime now)
    {
        if (Scene.Busy) return;
        if (UnknownQuestion("hand-over window")) return;
        var state = State!;
        var leve = entry!.Info;
        var asked = LeveGame.Requested();
        if (asked == null) return;
        if (asked.Count != leve.Slots.Count || asked.Zip(leve.Slots).Any(p => p.First.ItemId != p.Second.ItemId || p.First.Count != p.Second.Count))
        {
            Note($"[!] hand-over window asks [{string.Join(",", asked.Select(a => $"{a.ItemId}x{a.Count}{(a.HighQuality ? "HQ" : "")}"))}]");
            Stop(L("The hand-over window asks for different items than the leve. Nothing was handed in."), true);
            return;
        }
        // Slots as the window asks for them (a high-quality wish counts).
        var slots = asked;
        if (picks.Count == 0 && !PickSet(slots)) return;

        // Fill the next empty slot from its picked stack.
        for (var i = 0; i < slots.Count; i++)
        {
            if (LeveGame.StagedAt(i) is not null) continue;
            var pick = picks[i];
            if (Interact.IsOpen("ContextIconMenu"))
            {
                if (LeveGame.PickerSlot != i) return;
                if (!LeveGame.PickStack(pick, out var safe, out var why))
                {
                    if (why.Length == 0) return;
                    Note($"[!] slot {i}: {why}");
                    Stop(L("The hand-over window's item list didn't offer the chosen stack safely. Nothing was handed in."), true);
                    return;
                }
                safeCopies[i] = safe;
                deadline = now + WindowLimit;
                Wait(0.4);
                return;
            }
            if (LeveGame.OpenPicker(i)) { deadline = now + WindowLimit; Wait(0.4); }
            return;
        }
        if (Interact.IsOpen("ContextIconMenu") || !ItemRequest.CanHandOver) return;

        // Every slot filled: check each staged item is the stack picked for it, then the stacks once more.
        for (var i = 0; i < slots.Count; i++)
        {
            var staged = LeveGame.StagedAt(i);
            var pick = picks[i];
            if (staged is not { } s || !StagedItem.Matches(new StagedItem(s.ItemId, s.Count, s.Hq, s.Linked, (int)s.Bag, s.BagSlot),
                    new StagedPick(pick.ItemId, pick.Count, pick.Hq, (int)pick.Bag, pick.BagSlot), safeCopies.GetValueOrDefault(i)))
            {
                Note($"[!] slot {i}: staged {staged?.ItemId}x{staged?.Count} linked {staged?.Linked} {staged?.Bag}/{staged?.BagSlot}, picked {pick.ItemId}x{pick.Count} {pick.Bag}/{pick.BagSlot}");
                Stop(L("Couldn't verify that the offered items are the unprotected stacks chosen from your bags. Nothing was handed in."), true);
                return;
            }
        }
        foreach (var group in picks.GroupBy(p => (p.Bag, p.BagSlot)))
        {
            var first = group.First();
            var take = group.Sum(p => p.Count);
            var held = core.Reservations.Current.Held(first.ItemId, first.Hq, Owner);
            if (!LeveGame.StackStill(first, take) || !Core.Logic.Inventory.ItemReservations.CanSpend(GameState.BagCount(first.ItemId, first.Hq), held, take))
            {
                Stop(L("A chosen stack changed or is held for another activity. Nothing was handed in."), true);
                return;
            }
        }
        var set = SetCounts(leve);
        state.BeginHandIn(LeveGame.Counts(set.Keys));
        core.Config.Save();
        gilBefore = LeveGame.Gil();
        Step($"handing in set {state.ConfirmedSets + 1} of leve {state.Leve}: {string.Join(", ", picks.Select(p => $"slot {p.Slot} {p.ItemId}{(p.Hq ? " HQ" : "")} x{p.Count} from {p.Bag}/{p.BagSlot}"))}");
        if (!ItemRequest.HandOver())
        {
            state.Clear();
            core.Config.Save();
            return;
        }
        answered = false;
        Enter(Phase.Handed, ReceiptLimit, L("Waiting for the bags to show the set handed in"));
    }

    /// <summary>Picks one stack per slot for one set; stops with the reason when it can't.</summary>
    private bool PickSet(IReadOnlyList<LeveSlot> slots)
    {
        var items = slots.Select(s => s.ItemId).Distinct().ToList();
        if (LeveGame.Stacks(items) is not { } bags) return false;
        var chosen = SlotPicks.ForSetWhole(slots, bags, ReservedByOthers(items));
        if (chosen == null) { Stop(L("Your bags don't hold the set's items, one stack per slot (unprotected and not held for another activity)."), true); return false; }
        safeCopies.Clear();
        var byKey = bags.ToDictionary(b => b.Key);
        picks = chosen.OrderBy(p => p.Slot).Select(p =>
        {
            var (bag, slot) = LeveGame.FromKey(p.StackKey);
            return new PickedStack(p.Slot, bag, slot, byKey[p.StackKey].ItemId, byKey[p.StackKey].HighQuality, p.Count);
        }).ToList();
        return true;
    }

    private void TickHanded(DateTime now)
    {
        var state = State!;
        if (Interact.Ready("SelectYesno") != null)
        {
            if (Scene.Busy || answered) return;
            if (picks.Any(p => p.Hq) && QuestionShape.AnyFits(Questions.Prompt(), QualityQuestion.Value))
            {
                if (Questions.Answer(QualityQuestion.Value) == QuestionAnswer.Answered) { answered = true; Note("high-quality hand-over answered Yes"); }
                return;
            }
            Unknown("set hand-over", "SelectYesno");
            return;
        }
        var set = SetCounts(entry!.Info);
        switch (SetReceipts.Check(state.BagsBefore, LeveGame.Counts(set.Keys), set))
        {
            case SetReceipt.NotYet: return;
            case SetReceipt.Unexpected:
                Step("[!] set receipt unexpected");
                Stop(PauseText(LevePause.UnexpectedHandIn), true);
                return;
        }
        state.ConfirmSet();
        foreach (var group in picks.GroupBy(p => (p.ItemId, p.Hq)))
            core.Reservations.Release(Owner, group.Key.ItemId, group.Key.Hq, group.Sum(p => p.Count));
        core.Config.Save();
        picks.Clear();
        Step($"set {state.ConfirmedSets} of {state.ChosenSets} handed in for leve {state.Leve}");
        Enter(Phase.AfterSet, ReceiptLimit, L("Waiting for the next question or the reward"));
    }

    private void TickAfterSet(DateTime now)
    {
        var state = State!;
        if (!LeveGame.InJournal(state.Leve))
        {
            var gil = LeveGame.Gil();
            if (entry!.Info.Gil > 0 && gilBefore >= 0 && gil <= gilBefore) { Status = L("Waiting for the reward"); return; }
            Step($"leve {state.Leve} left the journal; gil {gilBefore} -> {gil}");
            Finish(true);
            return;
        }
        if (Interact.Ready("Request") != null)
        {
            ContinueResolved();
            Enter(Phase.Fill, WindowLimit, L("Filling the hand-over window"));
            return;
        }
        if (Scene.Busy) return;
        if (UnknownQuestion("after the set")) return;
        if (Interact.IsOpen("JournalResult"))
        {
            // Not seen yet for delivery leves; left for the player rather than pressed blind.
            Note("[!] after the set: JournalResult: no match");
            Stop(L("A reward window opened. Collect the reward yourself, then press Continue."), true);
            return;
        }
        if (Interact.Menu() is { Count: > 0 } menu)
        {
            var texts = menu.Select(m => m.Text).ToList();
            // "Submit additional items?": "Yes." / "No, complete the current order." / "Decide later." (CraftLeveClient 1–3).
            var yes = LeveMenu.Find(texts, SheetText("leve/CraftLeveClient", 1));
            var no = LeveMenu.Find(texts, SheetText("leve/CraftLeveClient", 2));
            if (yes < 0 || no < 0) { Unknown("after the set", "SelectString"); return; }
            var next = NextSetInBags();
            var answer = LeveContinue.Decide(state.ChosenSets, state.ConfirmedSets, next);
            Step($"continuation asked: answer {answer}");
            switch (answer)
            {
                case ContinueAnswer.Another:
                    state.BeginContinue();
                    core.Config.Save();
                    menu[yes].Select();
                    talks = 0;
                    Enter(Phase.TalkRecipient, WindowLimit, L("Handing in the next set"));
                    return;
                case ContinueAnswer.PauseNoStock:
                    Stop(L("The leve asks for another set, but your bags don't hold it. Bring the items, then answer the question yourself."), true);
                    return;
                default:
                    Stop(L("The leve asks for another set after every chosen set. Declining further sets isn't supported yet: answer it yourself."), true);
                    return;
            }
        }
        if (Interact.SkipTalk()) { deadline = now + ReceiptLimit; Wait(0.3); }
    }

    private bool NextSetInBags()
    {
        var leve = entry!.Info;
        var items = leve.Slots.Select(s => s.ItemId).Distinct().ToList();
        return LeveGame.Stacks(items) is { } bags && SlotPicks.ForSetWhole(leve.Slots, bags, ReservedByOthers(items)) != null;
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The start gate for this leve and number of sets from the bags now; null while the bags can't be read.</summary>
    public StartCheck? CheckStart(LeveInfo leve, int sets)
    {
        var items = leve.Slots.Select(s => s.ItemId).Distinct().ToList();
        return LeveGame.Stacks(items) is { } bags ? LeveStart.Check(leve, sets, bags, ReservedByOthers(items)) : null;
    }

    private Dictionary<(uint Item, bool Hq), int> ReservedByOthers(IEnumerable<uint> items)
    {
        var book = core.Reservations.Current;
        var held = new Dictionary<(uint, bool), int>();
        foreach (var item in items)
            foreach (var hq in new[] { false, true })
                if (book.Held(item, hq, Owner) is > 0 and var n) held[(item, hq)] = n;
        return held;
    }

    private static Dictionary<uint, int> SetCounts(LeveInfo leve) => leve.Slots.GroupBy(s => s.ItemId).ToDictionary(g => g.Key, g => g.Sum(s => s.Count));

    private static string Short(StartCheck check) => check.Missing.Count > 0
        ? L($"Your bags are short of what this leve asks for: {Missing(check.Missing)}.")
        : L($"Each slot takes one stack: put these into fewer, larger stacks: {string.Join(", ", check.Merge.Select(ItemName))}.");

    private static string Missing(IReadOnlyDictionary<uint, int> missing)
        => string.Join(", ", missing.Select(m => $"{m.Value} × {ItemName(m.Key)}"));

    public static string ItemName(uint item) => Services.Data.GetExcelSheet<Item>().GetRowOrDefault(item)?.Name.ExtractText() is { Length: > 0 } n ? n : $"#{item}";

    private static string NpcName(uint npc) => Services.Data.GetExcelSheet<ENpcResident>().GetRowOrDefault(npc)?.Singular.ExtractText() ?? "";

    /// <summary>A text of a leve text sheet in the client's language ("" when it can't be read: then no menu entry matches).</summary>
    private static string SheetText(string sheet, uint row)
    {
        try
        {
            var s = Services.Data.Excel.GetSheet<RawRow>(Dalamud.Utility.ClientLanguageExtensions.ToLumina(Services.Data.Language), sheet);
            return s.GetRowOrDefault(row)?.ReadStringColumn(1).ExtractText() ?? "";
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "Levequests: {Sheet} couldn't be read", sheet);
            return "";
        }
    }

    /// <summary>A Yes/No is up that this step doesn't expect: the run stops and leaves it to the player.</summary>
    private bool UnknownQuestion(string operation)
    {
        if (!Interact.IsOpen("SelectYesno")) return false;
        Unknown(operation, "SelectYesno");
        return true;
    }

    /// <summary>An unknown window or prompt: stop. The log gets only the operation, the window's name and "no match", never its text.</summary>
    private void Unknown(string operation, string window)
    {
        Note($"[!] {operation}: {window}: no match");
        Stop(window == "SelectYesno" ? Questions.NotOursReason : L("A conversation Provenance doesn't know opened (left for you)."), true);
    }

    private void Finish(bool ok)
    {
        var state = State;
        core.Reservations.Release(Owner);
        if (state != null) core.Config.LeveRuns.Remove(character);
        core.Config.Save();
        Step($"finished leve {state?.Leve}: sets {state?.ConfirmedSets} of {state?.ChosenSets}, spent {state?.Spent}");
        End(L($"Leve finished: {entry?.Name ?? ""}."), !ok);
    }

    /// <summary>Stops and keeps the saved run (with its pending decision) for Continue.</summary>
    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        if (State is { } state)
        {
            state.Stopped = true;
            state.StopReason = reason ?? L("Stopped.");
            core.Config.Save();
        }
        Step($"stopped in {phase}: {(problem ? "problem" : "by request")}");
        End(reason ?? L("Stopped."), problem);
    }

    private void End(string text, bool problem)
    {
        travel.Cancel();
        phase = Phase.Idle;
        picks.Clear();
        safeCopies.Clear();
        Status = text;
        Note((problem ? "[!] " : "") + "end: " + (problem ? "problem" : "done"));
        if (problem) Services.Chat.PrintError("[Provenance] " + text);
        else if (core.Config.ChatUpdates) Services.Chat.Print("[Provenance] " + text);
    }

    public void Unload() => Stop(L("Provenance was unloaded."), true);
    public void Note(string text) => DebugLog.Write(Name, text);

    /// <summary>A debug-log line with the probe's full reading (D12).</summary>
    private void Step(string text)
    {
        Note(text);
        LeveProbe.Step(text);
    }
}
