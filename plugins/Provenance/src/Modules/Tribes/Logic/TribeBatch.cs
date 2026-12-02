using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Provenance.Modules.Tribes.Logic;

/// <summary>Where something of a quest is: a zone and a spot in it.</summary>
public sealed record BatchSpot(uint Territory, Vector3 Position);

/// <summary>Who a quest is turned in to (an ENpc id) and where they stand, when that's known.</summary>
public sealed record BatchTurnIn(uint Npc, BatchSpot? Spot);

/// <summary>A quest's crafting, put off to be done in one go with the batch's other crafting.</summary>
/// <param name="Quest">The quest (Quest sheet row) it's for.</param>
/// <param name="Remaining">How many are still wanted.</param>
/// <param name="ClassJob">The class it's crafted as (the one the quest was accepted as).</param>
/// <param name="Hq">Only high-quality copies count.</param>
public sealed record BatchCraft(uint Quest, uint Product, int Remaining, uint ClassJob, bool Hq);

/// <summary>Where a quest of the batch is.</summary>
public enum BatchState
{
    /// <summary>Its objectives are still to do (or to go on with after the crafting).</summary>
    Objectives,
    /// <summary>Waiting for the batch's crafting in one go.</summary>
    Crafting,
    /// <summary>Only the report is left: turned in with the others.</summary>
    AtReport,
    /// <summary>Turned in (or finished otherwise).</summary>
    Done,
    /// <summary>Failed or left to the player: <see cref="BatchQuest.Why"/> says why. Its turn-in is skipped.</summary>
    Skipped,
}

/// <summary>A quest of the batch and where it is.</summary>
public sealed class BatchQuest
{
    public BatchQuest(uint quest, bool carryover = false)
    {
        Quest = quest;
        Carryover = carryover ? new CarryoverHandIn() : null;
    }

    /// <summary>The Quest sheet row.</summary>
    public uint Quest { get; }
    public CarryoverHandIn? Carryover { get; }
    public BatchState State { get; internal set; }
    /// <summary>Why it was skipped (for the log), when it was.</summary>
    public string? Why { get; internal set; }
    /// <summary>Its crafting was put off once already: a second ask is crafted on the spot.</summary>
    public bool Supplied { get; internal set; }
    /// <summary>The crafting put off, while it waits for it.</summary>
    public BatchCraft? Craft { get; internal set; }
}

/// <summary>Hand-in evidence for one prior-day journal entry, shared by its batch and its active stepper.</summary>
public sealed class CarryoverHandIn
{
    private StepKind? receipt;
    private bool acceptedAgain;
    private DateTime? missingSince;

    /// <returns>True when the game reports accepting a new copy after this entry ended.</returns>
    internal bool Observe(uint message)
    {
        if (acceptedAgain) return false;
        switch (message)
        {
            case 1602: receipt ??= StepKind.Done; break;
            case 1604: receipt ??= StepKind.Failed; break;
            case 1601 when receipt != null:
                acceptedAgain = true;
                return true;
        }
        return false;
    }

    /// <summary>The old entry's outcome, or null while it is still in the journal.</summary>
    public StepKind? Result(bool accepted, bool completedToday, DateTime now)
    {
        if (accepted && !acceptedAgain)
        {
            missingSince = null;
            return null;
        }
        if (receipt != null) return receipt;
        if (completedToday) return StepKind.Done;
        // The journal can change a few frames before the game's completion message reaches the chat queue.
        missingSince ??= now;
        return now - missingSince.Value < TimeSpan.FromSeconds(3) ? StepKind.Wait : StepKind.Failed;
    }
}

/// <summary>
/// The dailies accepted together at a giver (with those of today already in the journal): every one's objectives
/// first, the crafting they ask for in one go per class, then all the turn-ins, one giver's together. No game calls:
/// the run says where each quest is, this says which comes next.
/// </summary>
/// <remarks>
/// The objectives go nearest next from where the character is (in its zone; a quest elsewhere, or with no known place,
/// after those, in the batch's order). The turn-ins go giver by giver: the nearest giver first, and every quest turned
/// in to them before the next. A quest that fails or is left to the player stops nothing: its turn-in is skipped.
/// </remarks>
public sealed class TribeBatch
{
    private readonly List<BatchQuest> quests;
    private uint lastTurnIn;

    /// <param name="questRows">The quests (Quest sheet rows), in the order the plan has them.</param>
    public TribeBatch(IEnumerable<uint> questRows, IReadOnlySet<uint>? carryovers = null)
    {
        quests = questRows.Distinct().Select(q => new BatchQuest(q, carryovers?.Contains(q) == true)).ToList();
        HasCarryovers = quests.Any(q => q.Carryover != null);
    }

    public bool HasCarryovers { get; }
    public CarryoverHandIn? Carryover(uint quest) => Find(quest)?.Carryover;

    /// <summary>The game's accepted, completed and abandoned messages name the full Quest sheet row in argument zero.</summary>
    public bool ObserveQuestLog(uint message, int questRow) => questRow > 0 && Carryover((uint)questRow)?.Observe(message) == true;

    /// <summary>Before choosing the next step, count hand-ins the player made while another quest was selected or the run paused.</summary>
    public IEnumerable<uint> TakeHandIns(Func<uint, bool> accepted, Func<uint, bool> completedToday, DateTime now)
    {
        foreach (var q in quests)
        {
            if (q.Carryover == null || q.State == BatchState.Done) continue;
            var inJournal = accepted(q.Quest);
            if (q.Carryover.Result(inJournal, !inJournal && completedToday(q.Quest), now) != StepKind.Done) continue;
            q.State = BatchState.Done;
            q.Why = null;
            q.Craft = null;
            yield return q.Quest;
        }
    }

    public IReadOnlyList<BatchQuest> Quests => quests;
    public IEnumerable<BatchQuest> Skipped => quests.Where(q => q.State == BatchState.Skipped);
    /// <summary>Every quest is turned in or skipped.</summary>
    public bool Finished => quests.All(q => q.State is BatchState.Done or BatchState.Skipped);
    /// <summary>No objectives or crafting are left: the turn-ins are next.</summary>
    public bool ReportsDue => quests.All(q => q.State is not (BatchState.Objectives or BatchState.Crafting)) && quests.Any(q => q.State == BatchState.AtReport);

    /// <summary>The quest whose objectives come next, or null when none are left.</summary>
    /// <param name="spotOf">Where a quest's next objective is, when that's known.</param>
    public uint? NextObjective(uint territory, Vector3 at, Func<uint, BatchSpot?> spotOf)
        => Nearest(quests.Where(q => q.State == BatchState.Objectives).Select(q => q.Quest), territory, at, spotOf);

    /// <summary>
    /// The quest to turn in next, or null when none is left: one more for the giver a turn-in was last started at
    /// (<see cref="TurningIn"/>), else the nearest giver's.
    /// </summary>
    public uint? NextReport(uint territory, Vector3 at, Func<uint, BatchTurnIn> turnInOf)
    {
        if (!ReportsDue) return null;
        var due = quests.Where(q => q.State == BatchState.AtReport).Select(q => q.Quest).ToList();
        var same = due.FirstOrDefault(q => lastTurnIn != 0 && turnInOf(q).Npc == lastTurnIn);
        return same != 0 ? same : Nearest(due, territory, at, q => turnInOf(q).Spot);
    }

    /// <summary>A turn-in at this giver starts: their other quests come next.</summary>
    public void TurningIn(uint npc) => lastTurnIn = npc;

    /// <summary>
    /// Where the crafting in one go is done, once nothing but it and the turn-ins is left: at the nearest giver the
    /// batch turns in to (a safe place, where the hand-overs mostly are), not where the last objective left the
    /// character. Null while objectives are left, or when no giver's place is known (it's done where the character is).
    /// </summary>
    public BatchTurnIn? CraftAt(uint territory, Vector3 at, Func<uint, BatchTurnIn> turnInOf)
    {
        if (quests.Any(q => q.State == BatchState.Objectives)) return null;
        var going = quests.Where(q => q.State is BatchState.Crafting or BatchState.AtReport).Select(q => q.Quest).ToList();
        if (Nearest(going, territory, at, q => turnInOf(q).Spot) is not { } first) return null;
        var turnIn = turnInOf(first);
        return turnIn.Spot != null ? turnIn : null;
    }

    /// <summary>The quest's crafting may be put off to the batch's one go (it wasn't once already).</summary>
    public bool MayPark(uint quest) => Find(quest) is { Supplied: false, State: BatchState.Objectives };

    /// <summary>Puts a quest's crafting off to the batch's one go.</summary>
    public void Park(BatchCraft craft)
    {
        if (Find(craft.Quest) is not { } q) return;
        q.State = BatchState.Crafting;
        q.Craft = craft;
    }

    /// <summary>
    /// The crafting put off, one list per class (one go each); the same item of two quests is one entry with both
    /// counts.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<BatchCraft>> Crafts()
        => quests.Where(q => q.State == BatchState.Crafting && q.Craft != null).Select(q => q.Craft!)
            .GroupBy(c => c.ClassJob)
            .Select(g => (IReadOnlyList<BatchCraft>)g.GroupBy(c => (c.Product, c.Hq))
                .Select(p => p.First() with { Remaining = p.Sum(c => c.Remaining) }).ToList())
            .ToList();

    /// <summary>
    /// The one go is over: those quests go on with their objectives (the hand-over), and craft on the spot if asked again.
    /// </summary>
    public void Crafted()
    {
        foreach (var q in quests.Where(q => q.State == BatchState.Crafting))
        {
            q.State = BatchState.Objectives;
            q.Supplied = true;
            q.Craft = null;
        }
    }

    public void AtReport(uint quest) => Set(quest, BatchState.AtReport);
    public void Done(uint quest) => Set(quest, BatchState.Done);

    /// <summary>The quest failed or is left to the player: its turn-in is skipped, the others go on.</summary>
    public void Skip(uint quest, string why)
    {
        if (Find(quest) is not { } q) return;
        q.State = BatchState.Skipped;
        q.Why = why;
        q.Craft = null;
    }

    private void Set(uint quest, BatchState state)
    {
        if (Find(quest) is { } q) q.State = state;
    }

    private BatchQuest? Find(uint quest) => quests.FirstOrDefault(q => q.Quest == quest);

    /// <summary>The nearest in this zone on the ground; else the first of the rest, in the given order.</summary>
    private static uint? Nearest(IEnumerable<uint> candidates, uint territory, Vector3 at, Func<uint, BatchSpot?> spotOf)
    {
        uint? best = null, first = null;
        var bestAway = float.MaxValue;
        foreach (var q in candidates)
        {
            first ??= q;
            if (spotOf(q) is not { } spot || spot.Territory != territory) continue;
            var away = Vector2.DistanceSquared(new Vector2(spot.Position.X, spot.Position.Z), new Vector2(at.X, at.Z));
            if (away >= bestAway) continue;
            best = q;
            bestAway = away;
        }
        return best ?? first;
    }
}
