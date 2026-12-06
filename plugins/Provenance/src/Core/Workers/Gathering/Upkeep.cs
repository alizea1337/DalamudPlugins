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
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers.Gathering;

/// <summary>
/// Between nodes (and, for the crafter, between crafts): extract materia from fully spiritbonded gear (never down to the
/// run's free-slot limit), and aetherially reduce spare collectables when the bags fill up (never collectables the order or
/// the scrip earning still needs).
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

    private enum Step { Idle, Materia, Reduce, Dismount, Done }

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    private readonly bool automaticReduction;
    private Step step = Step.Idle;
    private DateTime waitUntil;
    private DateTime deadline;
    private int extracted;
    /// <summary>Pieces at 100% when the last extraction was confirmed, and when: its materia and spiritbond reset arrive a moment later.</summary>
    private int piecesAtConfirm;
    private DateTime confirmedAt;
    private static readonly TimeSpan ConfirmArrives = TimeSpan.FromSeconds(5);
    private readonly MateriaRoom room = new();
    /// <summary>Times "Automatic" was pressed in this reduction (it reduces the rest in one go).</summary>
    private int automatics;

    public Upkeep(CoreContext core, Action<string, bool> log, bool automaticReduction)
    {
        this.core = core;
        this.log = log;
        this.automaticReduction = automaticReduction;
    }

    public bool Busy => step is Step.Materia or Step.Reduce or Step.Dismount;
    /// <summary>Extracting materia right now (its windows may be open).</summary>
    public bool Extracting => step == Step.Materia;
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

    /// <summary>Reducible collectables in the bags (base item ids), and whether any reducible collectable in the bags is needed.</summary>
    private (List<uint> Spare, bool AnyNeeded) Reducible()
    {
        var items = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        var result = new List<uint>();
        var anyNeeded = false;
        var needed = neededCollectables();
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
                if (needed.Contains(id)) { anyNeeded = true; continue; }
                result.Add(id);
            }
        }
        return (result, anyNeeded);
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
            if (reduceNow is not { Count: > 0 } || !QuestDone(ReductionQuest) || !Reducible().Spare.Any(reduceNow.Contains)) return false;
            step = Step.Dismount;
            deadline = DateTime.UtcNow.AddSeconds(20);
            Status = L("Getting off the mount to reduce collectables");
            return true;
        }
        if (TryStartMateria()) return true;
        ReduceBlocked = null;
        if (reduceNow is { Count: > 0 } && QuestDone(ReductionQuest) && Reducible() is var r && r.Spare.Any(reduceNow.Contains))
        {
            var others = r.Spare.Where(id => !reduceNow.Contains(id)).Distinct().ToList();
            var items = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>();
            string Name(uint id) => items.GetRowOrDefault(id)?.Name.ExtractText() ?? L("a collectable");
            if (r.AnyNeeded)
                ReduceBlocked = L("the bags also hold a reducible collectable the order needs, and reduction would take it too");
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
        // The game's reduction window reduces whatever it lists, so it only runs while no needed reducible collectable is in the bags.
        if (automaticReduction && s.ReduceCollectables && Data.Stock.FreeSlots() < ReduceBelowFreeSlots && QuestDone(ReductionQuest)
            && Reducible() is { Spare.Count: > 0, AnyNeeded: false })
        {
            step = Step.Reduce;
            automatics = 0;
            deadline = DateTime.UtcNow.AddSeconds(120);
            Status = L("Aetherial reduction");
            log(L("Bags are filling up; reducing spare collectables."), false);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Between crafts: an extraction is due now ("Extract materia" on, its quest done, gear at 100%, room in the bags, not a
    /// Cosmic Exploration mission). Says once in the run log when pieces wait for bag space.
    /// </summary>
    public bool MateriaDueBeforeCraft(bool cosmicMission)
    {
        var (next, note) = room.BeforeCraft(core.Config.Run.ExtractMateria && QuestDone(MateriaQuest), cosmicMission,
            FullySpiritbonded(), Data.Stock.FreeSlots(), core.Config.Security.MinFreeSlots);
        if (note != null) log(note, false);
        return next == MateriaStep.Extract;
    }

    /// <summary>Starts materia extraction alone, with no reduction (between crafts, out of the crafting log). True when it started.</summary>
    public bool BeginMateria()
    {
        if (Busy) return Extracting;
        var c = Services.Condition;
        if (c[ConditionFlag.Gathering] || c[ConditionFlag.Fishing] || c[ConditionFlag.InCombat] || c[ConditionFlag.BetweenAreas]
            || c[ConditionFlag.Mounted] || GameState.InCraftingStance) return false;
        return TryStartMateria();
    }

    private bool TryStartMateria()
    {
        if (!core.Config.Run.ExtractMateria || !QuestDone(MateriaQuest) || !RoomForNextPiece()) return false;
        step = Step.Materia;
        extracted = 0;
        confirmedAt = default;
        // A few seconds a piece: a whole set (up to 13 pieces) still fits, and one that hangs ends on its own.
        deadline = DateTime.UtcNow.AddSeconds(20 + 6 * FullySpiritbonded());
        Status = L("Extracting materia");
        return true;
    }

    /// <summary>The bags keep more than the run's free-slot limit after the next piece's materia; the run log hears once when pieces wait.</summary>
    private bool RoomForNextPiece()
    {
        var (next, note) = room.Next(FullySpiritbonded(), Data.Stock.FreeSlots(), core.Config.Security.MinFreeSlots);
        if (note != null) log(note, false);
        return next == MateriaStep.Extract;
    }

    public void Tick()
    {
        if (!Busy || DateTime.UtcNow < waitUntil) return;
        if (DateTime.UtcNow > deadline) { Finish(L("took too long; carrying on")); return; }
        var occupied = Services.Condition[ConditionFlag.Occupied39];
        switch (step)
        {
            case Step.Materia:
                if (Interact.Ready("MaterializeDialog") is var dialog && dialog != null)
                {
                    piecesAtConfirm = FullySpiritbonded();
                    confirmedAt = DateTime.UtcNow;
                    new AddonMaster.MaterializeDialog(dialog).Materialize();
                    extracted++;
                    Wait(1.5);
                    return;
                }
                if (occupied || Scene.Busy) { Wait(0.3); return; }
                // The free slots only count the last materia once it is in the bags (its piece's spiritbond resets with it).
                if (confirmedAt != default && FullySpiritbonded() >= piecesAtConfirm && DateTime.UtcNow - confirmedAt < ConfirmArrives) { Wait(0.3); return; }
                if (FullySpiritbonded() == 0 || !RoomForNextPiece()) { EndExtraction(); return; }
                if (Interact.Ready("Materialize") is var list && list != null) { Callback.Fire(list, true, 2, 0); Wait(1); return; }
                ActionManager.Instance()->UseAction(ActionType.GeneralAction, 14);
                Wait(1.2);
                return;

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
                var (spare, anyNeeded) = Reducible();
                var more = spare.Count > 0 && !anyNeeded && (automaticReduction || (requested != null && spare.All(requested.Contains)));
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

    /// <summary>Says how many pieces gave materia; <see cref="Finish"/> closes the extraction list.</summary>
    private void EndExtraction()
    {
        if (extracted > 0) log(extracted == 1 ? L($"Extracted materia from {extracted} piece of gear.") : L($"Extracted materia from {extracted} pieces of gear."), false);
        Finish(null);
    }

    private void Finish(string? problem)
    {
        // Done, waiting for bag space or out of time: no extraction list stays open behind it.
        if (step == Step.Materia && !Scene.Busy && Interact.Ready("Materialize") is var list && list != null) Callback.Fire(list, true, -1);
        CloseReductionWindows();
        if (problem != null) log($"{Status}: {problem}.", true);
        step = Step.Idle;
        Status = "";
    }

    private static bool QuestDone(uint quest) => UIState.Instance()->IsUnlockLinkUnlockedOrQuestCompleted(quest);

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
