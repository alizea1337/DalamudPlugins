using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using ECommons.Automation;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Provenance.Core.Game;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Gathering;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers.Gathering;

/// <summary>
/// Repair gear between nodes and fishing holes. Extract materia between nodes, when the recipe changes or when crafting ends, respecting the free-slot limit.
/// Reduce spare collectables when the bags fill up, keeping any needed for the order or for scrips.
/// Window handling follows GatherBuddy Reborn's Spiritbond and Purify parts (Apache-2.0).
/// </summary>
internal sealed unsafe class Upkeep
{
    private const uint MateriaQuest = 66174;   // Forging the Spirit
    private const uint ReductionQuest = 67633; // the aetherial reduction unlock

    /// <summary>Aetherial reduction is unlocked (its quest is done).</summary>
    public static bool ReductionUnlocked => QuestDone(ReductionQuest);

    /// <summary>
    /// Why the collectables gathered for a reduction target can't be reduced right now (something else in the
    /// bags would be reduced with them), or null. The game's reduction reduces every reducible collectable it lists.
    /// </summary>
    public string? ReduceBlocked { get; private set; }
    private const int ReduceBelowFreeSlots = 20;

    private enum Step { Idle, Repair, Materia, Closing, Reduce, Dismount, Done }
    private static readonly TimeSpan DismountRetryAfter = TimeSpan.FromMinutes(2);
    private DateTime dismountFailedUntil;

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    private readonly bool automaticReduction;
    private Step step = Step.Idle;
    private DateTime waitUntil;
    private DateTime deadline;
    private readonly MateriaExtraction extraction = new();
    private readonly MateriaRoom room = new();
    private readonly FieldRepair repairs = new();
    /// <summary>The time limits of the repair under way.</summary>
    private CraftRepair repairLimits = new();
    /// <summary>Times "Automatic" was pressed in this reduction (it reduces the rest in one go).</summary>
    private int automatics;
    /// <summary>The reserved collectables the run log was told block reduction, each once an activity run.</summary>
    private readonly HashSet<uint> heldNoted = new();
    /// <summary>The activity run <see cref="heldNoted"/> is for (<see cref="Reservations.RunStarts"/>).</summary>
    private int heldNotedRun = -1;

    public Upkeep(CoreContext core, Action<string, bool> log, bool automaticReduction)
    {
        this.core = core;
        this.log = log;
        this.automaticReduction = automaticReduction;
    }

    /// <summary>Slots the host's plan still fills: materia leaves them free. Null: none.</summary>
    public Func<int>? SlotsSpokenFor { get; set; }

    public bool Busy => step is Step.Repair or Step.Reduce or Step.Dismount || Extracting || step == Step.Closing && extraction.Closing(DateTime.UtcNow);
    /// <summary>
    /// Extracting materia right now (its windows may be open). Never past the extraction's time limit, even when nothing
    /// ticks it any more: what waits on it (the run's free-slot stop) waits a bounded time.
    /// </summary>
    public bool Extracting => step == Step.Materia && extraction.UnderWay(DateTime.UtcNow);
    public bool MateriaPending => extraction.Pending;
    public bool MateriaHandedOff => extraction.HandedOff;
    public string Status { get; private set; } = "";

    /// <summary>Equipped pieces at 100% spiritbond.</summary>
    public static int FullySpiritbonded()
    {
        var c = InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems);
        if (c == null) return 0;
        var n = 0;
        for (var i = 0; i < c->Size; i++)
        {
            var s = c->GetInventorySlot(i);
            if (s != null && s->ItemId != 0 && s->SpiritbondOrCollectability >= 10000) n++;
        }
        return n;
    }

    /// <summary>Collectables the order needs (scrip collectables, ordered collectables): reduction is off while a reducible one is in the bags.</summary>
    private Func<IReadOnlySet<uint>> neededCollectables = () => new HashSet<uint>();
    private IReadOnlySet<uint>? requested;

    /// <summary>Reducible collectables in the bags (base item ids), and whether any reducible collectable in the bags is needed or reserved.</summary>
    private ReducibleSort Reducible()
    {
        var items = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        var inBags = new List<uint>();
        foreach (var bag in new[] { InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4 })
        {
            var c = InventoryManager.Instance()->GetInventoryContainer(bag);
            if (c == null) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var s = c->GetInventorySlot(i);
                if (s == null || !s->IsCollectable()) continue;
                var id = s->GetBaseItemId();
                // Only reducible ones show up in the reduction window, so only those are at risk.
                if (items.GetRowOrDefault(id)?.AetherialReduce is not > 0) continue;
                inBags.Add(id);
            }
        }
        // Items reserved for any activity (a relic's components) count as needed: never reduced, not even by their owner.
        return ReducibleCollectables.Sort(inBags, neededCollectables(), Reservations.For(core.Config).HeldCollectableItems());
    }

    /// <summary>Starts extraction or reduction when there is something to do. True when it started.</summary>
    /// <param name="reduceNow">
    /// Collectables gathered to be reduced (for an item that only comes from aetherial reduction): reduced as soon
    /// as they're in the bags, whatever the free slots, but never together with a collectable the order needs, nor
    /// with spare ones while "Reduce spare collectables" is off.
    /// </param>
    public bool Begin(Func<IReadOnlySet<uint>> neededCollectables, IReadOnlySet<uint>? reduceNow = null)
    {
        if (Busy) return true;
        ForgetStale();
        this.neededCollectables = neededCollectables;
        requested = reduceNow;
        var s = core.Config.Run;
        var c = Services.Condition;
        // Never with the rod out: extraction and reduction with the fishing stance up aren't checked in game.
        if (c[ConditionFlag.Gathering] || c[ConditionFlag.Fishing] || c[ConditionFlag.InCombat] || c[ConditionFlag.BetweenAreas]) return false;
        // Neither works on a mount. Collectables waiting to be reduced for the order: get off first (land when
        // flying), or nothing would ever reduce them and the run would stand there.
        if (c[ConditionFlag.Mounted])
        {
            // A dismount that timed out (no ground to land on here) isn't tried again for a while: the run travels and lands as usual.
            if (DateTime.UtcNow < dismountFailedUntil) return false;
            if (reduceNow is not { Count: > 0 } || !QuestDone(ReductionQuest) || !Reducible().Spare.Any(reduceNow.Contains)) return false;
            step = Step.Dismount;
            deadline = DateTime.UtcNow.AddSeconds(20);
            Status = L("Getting off the mount to reduce collectables");
            return true;
        }
        if (BeginRepair() || TryStartMateria()) return true;
        ReduceBlocked = null;
        if (reduceNow is { Count: > 0 } && QuestDone(ReductionQuest) && Reducible() is var r && r.Spare.Any(reduceNow.Contains))
        {
            var others = r.Spare.Where(id => !reduceNow.Contains(id)).Distinct().ToList();
            var items = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>();
            string Name(uint id) => items.GetRowOrDefault(id)?.Name.ExtractText() ?? L("a collectable");
            if (r.AnyNeeded)
                ReduceBlocked = L("the bags also hold a reducible collectable the order needs, and reduction would take it too");
            else if (r.Held.Count > 0)
                ReduceBlocked = L($"the bags also hold {Name(r.Held[0])}, held for {core.Reservations.HolderOf(r.Held[0], collectable: true)}, and reduction would take it too");
            else if (!automaticReduction && others.Count > 0)
                ReduceBlocked = L($"the bags also hold other reducible collectables ({string.Join(", ", others.Take(3).Select(Name))}). Put them away before this expedition reduces its materials");
            else if (others.Count > 0 && !s.ReduceCollectables)
                ReduceBlocked = L($"the bags also hold other reducible collectables ({string.Join(", ", others.Take(3).Select(Name))}) and \"Reduce spare collectables\" is off; put them in a retainer or turn the setting on");
            else
            {
                step = Step.Reduce;
                automatics = 0;
                deadline = DateTime.UtcNow.AddSeconds(120);
                Status = L("Aetherial reduction");
                log(L($"Reducing {string.Join(", ", r.Spare.Where(reduceNow.Contains).Distinct().Select(Name))}."), false);
                return true;
            }
        }
        // Collectables to reduce for the run are in the bags, but only reserved ones: say which and for whom.
        if (reduceNow is { Count: > 0 } && QuestDone(ReductionQuest) && Reducible() is var waiting && !waiting.Holds(reduceNow)
            && waiting.Held.FirstOrDefault(reduceNow.Contains) is var reservedTarget and not 0)
        {
            NoteHeld(reservedTarget);
            return false;
        }
        // The game's reduction window reduces whatever it lists, so it only runs while no needed reducible collectable is in the bags.
        if (automaticReduction && s.ReduceCollectables && Data.Stock.FreeSlots() < ReduceBelowFreeSlots && QuestDone(ReductionQuest)
            && Reducible() is { Spare.Count: > 0, AnyNeeded: false } spareOnes)
        {
            if (spareOnes.Held.Count > 0)
            {
                // Not while spare collectables wait in the bags to be reduced for the run (that says its own reason above).
                if (!spareOnes.Holds(reduceNow)) NoteHeld(spareOnes.Held[0]);
                return false;
            }
            step = Step.Reduce;
            automatics = 0;
            deadline = DateTime.UtcNow.AddSeconds(120);
            Status = L("Aetherial reduction");
            log(L("Bags are filling up; reducing spare collectables."), false);
            return true;
        }
        return false;
    }

    private string? repairProblem;

    /// <summary>Why the last repair failed, once: for a run whose log doesn't show the worker's own lines (the Logbook).</summary>
    public string? TakeRepairProblem()
    {
        var why = repairProblem;
        repairProblem = null;
        return why;
    }

    private bool RepairDue => repairs.Due(core.Config.Crafting.RepairBelow, GameState.LowestGearCondition(), DateTime.UtcNow);

    /// <summary>Starts a repair when gathering or fishing gear is worn below "Repair gear below". True when it started.</summary>
    public bool BeginRepair()
    {
        if (Busy) return step == Step.Repair;
        var c = Services.Condition;
        // On foot only: a node or a catch leaves the character on foot, so the next stop has its chance.
        if (c[ConditionFlag.Gathering] || c[ConditionFlag.Fishing] || c[ConditionFlag.InCombat] || c[ConditionFlag.BetweenAreas]
            || c[ConditionFlag.Mounted] || c[ConditionFlag.InFlight] || c[ConditionFlag.Diving] || GameState.InCraftingStance
            || GameState.CurrentJob is not (>= 16 and <= 18) || !RepairDue) return false;
        ForgetStale();
        step = Step.Repair;
        repairLimits = new();
        deadline = default;
        Status = L("Repairing gear");
        log(L($"Gear below {core.Config.Crafting.RepairBelow}%; repairing."), false);
        return true;
    }

    private void RepairTick(DateTime now)
    {
        var ready = repairLimits.BeforeInput(now, Scene.Busy, deadline);
        // Not before the scene is over: the Repair window can't be closed during one.
        if (ready != RepairReadiness.Wait && !RepairDue) { Finish(null); return; }
        switch (ready)
        {
            case RepairReadiness.Wait: Wait(0.2); return;
            case RepairReadiness.TimedOut: RepairFailed(SelfRepair.TimedOut); return;
        }
        var input = SelfRepair.Step();
        if (input.Problem is { } problem) { RepairFailed(problem); return; }
        if (input.Sent) deadline = CraftRepair.OnInput(now, deadline);
        Wait(input.Wait);

        void RepairFailed(string why)
        {
            repairs.Failed(now);
            repairProblem = why;
            log(why, true);
            Finish(null);
        }
    }

    /// <summary>
    /// Check the outgoing gear at a recipe change or at the end of crafting.
    /// Says once in the run log when pieces wait for bag space.
    /// </summary>
    public bool MateriaDueBeforeCraft((uint Id, bool Cosmic) last, (uint Id, bool Cosmic)? next, bool incomingGear)
    {
        var (action, note) = room.BeforeCraft(core.Config.Run.ExtractMateria && QuestDone(MateriaQuest), last, next,
            FullySpiritbonded(), Data.Stock.FreeSlots(), core.Config.Security.MinFreeSlots, incomingGear, SlotsSpokenFor?.Invoke() ?? 0);
        if (note != null) log(note, false);
        return action == MateriaStep.Extract;
    }

    /// <summary>Starts extraction outside the crafting log, without reduction. True when it started.</summary>
    public bool BeginMateria()
    {
        if (Busy) return Extracting;
        ForgetStale();
        var c = Services.Condition;
        if (c[ConditionFlag.Gathering] || c[ConditionFlag.Fishing] || c[ConditionFlag.InCombat] || c[ConditionFlag.BetweenAreas]
            || c[ConditionFlag.Mounted] || GameState.InCraftingStance) return false;
        return TryStartMateria();
    }

    private bool TryStartMateria()
    {
        if (!core.Config.Run.ExtractMateria || !QuestDone(MateriaQuest) || !RoomForNextPiece()) return false;
        var now = DateTime.UtcNow;
        var pieces = FullySpiritbonded();
        step = Step.Materia;
        extraction.Start(now, pieces);
        deadline = now + MateriaExtraction.TimeLimit(pieces);
        Status = L("Extracting materia");
        return true;
    }

    /// <summary>A step nothing ticked to its end (past its time limit): dropped quietly before anything new starts.</summary>
    private void ForgetStale()
    {
        if (step == Step.Idle || Busy) return;
        extraction.End();
        step = Step.Idle;
        Status = "";
    }

    /// <summary>
    /// A reserved collectable keeps reduction from running: the reason names it and its holder, and the run log hears it
    /// once per item an activity run.
    /// </summary>
    private void NoteHeld(uint held)
    {
        var name = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(held)?.Name.ExtractText() ?? L("a collectable");
        var holder = core.Reservations.HolderOf(held, collectable: true);
        ReduceBlocked = L($"{name} is held for {holder}; release it on the Character page or let {holder} finish");
        if (heldNotedRun != core.Reservations.RunStarts)
        {
            heldNotedRun = core.Reservations.RunStarts;
            heldNoted.Clear();
        }
        if (heldNoted.Add(held)) log(L($"Spare collectables can't be reduced: {ReduceBlocked}."), true);
    }

    /// <summary>
    /// Leaves whatever is under way at once (the run paused, stopped or started again): the extraction's question is
    /// answered No and its list closed, the reduction's windows closed, as far as the game takes them now.
    /// </summary>
    public void Cancel()
    {
        if (step == Step.Idle) return;
        var now = DateTime.UtcNow;
        if (extraction.UnderWay(now) || extraction.Closing(now)) CloseMateriaWindows();
        if (step == Step.Reduce) CloseReductionWindows();
        if (step == Step.Repair) Interact.Close("Repair");
        extraction.End();
        step = Step.Idle;
        Status = "";
    }

    /// <summary>Closes the extraction's question (with its No button) and its list (a callback, so never during a scene). True while one is still open.</summary>
    private static bool CloseMateriaWindows()
    {
        var open = false;
        if (Interact.Ready("MaterializeDialog") is var dialog && dialog != null)
        {
            new AddonMaster.MaterializeDialog(dialog).No();
            open = true;
        }
        if (Interact.Ready("Materialize") is var list && list != null)
        {
            if (!Scene.Busy) Callback.Fire(list, true, -1);
            open = true;
        }
        return open;
    }

    /// <summary>The bags keep more than the run's free-slot limit after the next piece's materia; the run log hears once when pieces wait.</summary>
    private bool RoomForNextPiece()
    {
        var (next, note) = room.Next(FullySpiritbonded(), Data.Stock.FreeSlots(), core.Config.Security.MinFreeSlots, SlotsSpokenFor?.Invoke() ?? 0);
        if (note != null) log(note, false);
        return next == MateriaStep.Extract;
    }

    public void Tick(bool yieldAfterPiece = false, bool jobChanged = false)
    {
        var now = DateTime.UtcNow;
        if (step == Step.Idle) return;
        // Checked before the waits: the tick on which the time runs out closes the windows and says so.
        if (step == Step.Materia && extraction.TimedOut(now)) { Finish(L("took too long; carrying on")); return; }
        if (now < waitUntil) return;
        if (step is Step.Reduce or Step.Dismount && now > deadline)
        {
            if (step == Step.Dismount) dismountFailedUntil = now + DismountRetryAfter;
            Finish(L("took too long; carrying on"));
            return;
        }
        var occupied = Services.Condition[ConditionFlag.Occupied39];
        switch (step)
        {
            case Step.Repair: RepairTick(now); return;

            case Step.Closing:
                // Bounded: a window the game won't close in a few seconds is left to the player.
                if (!extraction.Closing(now) || !CloseMateriaWindows()) { extraction.End(); step = Step.Idle; return; }
                Wait(0.5);
                return;

            case Step.Materia:
            {
                var pieces = FullySpiritbonded();
                switch (extraction.Handoff(now, jobChanged ? null : pieces, yieldAfterPiece))
                {
                    case MateriaHandoff.Wait: Wait(0.3); return;
                    case MateriaHandoff.Close: EndExtraction(); return;
                }
                if (Interact.Ready("MaterializeDialog") is var dialog && dialog != null)
                {
                    extraction.Confirmed(now, pieces);
                    new AddonMaster.MaterializeDialog(dialog).Materialize();
                    Wait(1.5);
                    return;
                }
                if (occupied || Scene.Busy) { Wait(0.3); return; }
                // The free slots only count the last materia once it is in the bags (its piece's spiritbond resets with it).
                if (extraction.AwaitingResult(now, pieces)) { Wait(0.3); return; }
                if (pieces == 0 || !RoomForNextPiece()) { EndExtraction(); return; }
                if (Interact.Ready("Materialize") is var list && list != null) { Callback.Fire(list, true, 2, 0); Wait(1); return; }
                ActionManager.Instance()->UseAction(ActionType.GeneralAction, 14);
                Wait(1.2);
                return;
            }

            case Step.Dismount:
                if (!Services.Condition[ConditionFlag.Mounted])
                {
                    // Off: the caller asks again and the reduction starts.
                    step = Step.Idle;
                    Status = "";
                    return;
                }
                ActionManager.Instance()->UseAction(ActionType.GeneralAction, 23);
                Wait(1.5);
                return;

            case Step.Reduce:
            {
                // "Automatic" reduces the rest on its own: wait while it works, then close its window.
                if (Interact.Ready("PurifyAutoDialog") is var auto && auto != null)
                {
                    var running = new AddonMaster.PurifyAutoDialog(auto);
                    if (running.PurificationActive) { Wait(0.5); return; }
                    running.CancelExit();
                    Wait(1);
                    return;
                }
                var sorted = Reducible();
                var spare = sorted.Spare;
                var more = spare.Count > 0 && !sorted.Blocked && (automaticReduction || (requested != null && spare.All(requested.Contains)));
                // The result of one reduction: the rest in one go while there is more, else close it.
                if (Interact.Ready("PurifyResult") is var result && result != null)
                {
                    if (occupied) { Wait(0.5); return; }
                    var r = new AddonMaster.PurifyResult(result);
                    if (automaticReduction && more && automatics < 2) { automatics++; r.Automatic(); Wait(2); return; }
                    r.Close();
                    Wait(1);
                    return;
                }
                if (occupied) { Wait(0.5); return; }
                if (Interact.Ready("PurifyItemSelector") is var selector && selector != null)
                {
                    if (Scene.Busy) return;
                    if (!more) { Callback.Fire(selector, true, -1); Wait(0.5); Finish(null); return; }
                    Callback.Fire(selector, true, 12, 0u);
                    Wait(1.5);
                    return;
                }
                // Every window closed: done once nothing is left to reduce.
                if (!more) { Finish(null); return; }
                ActionManager.Instance()->UseAction(ActionType.GeneralAction, 21);
                Wait(1.2);
                return;
            }
        }
    }

    /// <summary>Closes the aetherial reduction windows left open (the automatic run's, the result, the item list).</summary>
    public static void CloseReductionWindows()
    {
        if (Interact.Ready("PurifyAutoDialog") is var a && a != null) new AddonMaster.PurifyAutoDialog(a).CancelExit();
        if (Interact.Ready("PurifyResult") is var r && r != null) new AddonMaster.PurifyResult(r).Close();
        if (!Scene.Busy && Interact.Ready("PurifyItemSelector") is var s && s != null) Callback.Fire(s, true, -1);
    }

    /// <summary>Says how many pieces gave materia; <see cref="Finish"/> closes the extraction's windows.</summary>
    private void EndExtraction()
    {
        // Handoff or AwaitingResult already observed the last count from the original gear.
        var n = extraction.Extracted;
        if (n > 0) log(n == 1 ? L($"Extracted materia from {n} piece of gear.") : L($"Extracted materia from {n} pieces of gear."), false);
        Finish(null);
    }

    private void Finish(string? problem)
    {
        var wasMateria = step == Step.Materia;
        CloseReductionWindows();
        if (step == Step.Repair) Interact.Close("Repair");
        if (problem != null) log($"{Status}: {problem}.", true);
        Status = "";
        step = Step.Idle;
        if (!wasMateria) return;
        // Done, waiting for bag space or out of time: the question and the list close, tried again for a few seconds
        // when the game is busy with a scene.
        extraction.BeginClosing(DateTime.UtcNow);
        if (CloseMateriaWindows()) { step = Step.Closing; Wait(0.5); }
        else extraction.End();
    }

    private static bool QuestDone(uint quest) => UIState.Instance()->IsUnlockLinkUnlockedOrQuestCompleted(quest);

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
