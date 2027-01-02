using System;
using System.Numerics;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.GrandCompany.Logic;

internal readonly record struct ArmourySlot(int Page, int Slot);

/// <summary>One unstackable supply item. No earlier copy, the shop receipt, the exact payment
/// and a new piece in a previously empty slot must all agree.</summary>
internal sealed record CompanyGearOrder(VendorPurchase Order, int Page, ulong EmptySlots, long OrderedAt)
{
    private ArmourySlot? seen;
    private bool paid, invalid;
    public bool AwaitingDebit => !invalid && seen.HasValue && !paid;

    /// <summary>Gil and the item can arrive on separate frames. Never regain proof after losing the piece or seeing a duplicate.</summary>
    public bool Observe(long now, int? owned, int? gil, ArmourySlot? source)
    {
        paid |= gil == Order.GilBefore - Order.Cost;
        invalid |= now < OrderedAt || now - OrderedAt >= ExchangeReceipt.TimeoutSeconds * 1000L
            || gil != (paid ? Order.GilBefore - Order.Cost : Order.GilBefore)
            || owned != (source == null ? 0 : 1) || seen.HasValue && seen != source;
        seen ??= source;
        return !invalid;
    }

    public ArmourySlot? NewSlot(int page, ulong empty)
    {
        var added = EmptySlots & ~empty;
        if (page != Page || (empty & ~EmptySlots) != 0 || !BitOperations.IsPow2(added)) return null;
        return new(Page, BitOperations.TrailingZeroCount(added));
    }

    public bool Received(uint item, int amount, int? owned, int? gil, ArmourySlot? source)
        => !invalid && item != 0 && item == Order.Item && amount == 1 && Order.Count == 1 && Order.Before == 0 && Order.Received(owned, gil)
            && source is { Slot: >= 0 and < 64 } at && at.Page == Page && (EmptySlots & (1UL << at.Slot)) != 0;
}

internal enum GearPurchase { Buy, InChest, InGearset, Unreadable }

/// <summary>The copies of a requested piece in the Armoury Chest.</summary>
/// <param name="Kept">Those that are never handed in and can't be the one the run is about to get, nor one it got before a restart.
/// Null: the gearsets or the chest can't be read.</param>
/// <param name="InGearset">A gearset holds the very piece the run is about to get. The game knows a gearset's pieces by what they are,
/// not by where they lie, so a new one would belong to it as well and could never be handed in.</param>
internal readonly record struct ArmouryCopies(int Held, int? Kept, bool InGearset = false)
{
    /// <summary>One could be handed in, or was got before a restart: a reason not to get another.</summary>
    public bool Blocks => Held > (Kept ?? 0);

    /// <summary>A look at one copy, with the gearsets at hand.</summary>
    /// <param name="canHandIn">Neither materia, dye or glamour nor a gearset keeps it from being handed in.</param>
    /// <param name="likeNew">It has no materia, dye or glamour and the quality the run is about to get: if it can't be handed in, a gearset holds it.</param>
    public ArmouryCopies See(bool canHandIn, bool likeNew)
        => canHandIn ? this : likeNew ? this with { InGearset = true } : this with { Kept = (Kept ?? 0) + 1 };

    /// <summary>The same for a copy in the bags, which are no part of the count.</summary>
    public ArmouryCopies SeeInBags(bool canHandIn, bool likeNew) => this with { InGearset = InGearset || !canHandIn && likeNew };

    public GearPurchase Check(bool readable, bool boughtBefore)
        => boughtBefore ? GearPurchase.InChest : InGearset ? GearPurchase.InGearset : Blocks ? GearPurchase.InChest
            : readable ? GearPurchase.Buy : GearPurchase.Unreadable;
}

/// <summary>Leave: nothing was moved, so the piece stays where it is. Stop: a move was asked for and is in doubt.</summary>
internal enum GearMoveStep { Wait, Send, Done, Leave, Stop }

/// <summary>One purchase, one move. Both ends can update on different frames. Time is in milliseconds.</summary>
internal sealed class CompanyGearMove(uint item, ArmourySlot source)
{
    public uint Item { get; } = item;
    public ArmourySlot Source { get; } = source;
    public bool SentRequest { get; private set; }
    /// <summary>Counted from the first try: until then the rest of the vendor's list is bought, with the piece watched all along.</summary>
    private long deadline = long.MaxValue;

    public bool Expired(long now) => now >= deadline;
    public void Interrupt() => deadline = long.MinValue;
    public GearMoveStep AfterFailure => SentRequest ? GearMoveStep.Stop : GearMoveStep.Leave;

    public GearMoveStep Next(long now, bool idle, bool safeSource, bool room)
    {
        if (deadline == long.MaxValue) deadline = now + 30_000;
        if (Expired(now)) return AfterFailure;
        if (SentRequest) return GearMoveStep.Wait;
        if (!safeSource || !room) return AfterFailure;
        return idle ? GearMoveStep.Send : GearMoveStep.Wait;
    }

    /// <summary>The player's own window a move waits for, as the status says it. Null: none is open.</summary>
    public static string? HeldUpBy(Func<string, bool> open, string piece)
        => open("ArmouryBoard") ? L($"Close your Armoury Chest so {piece} can be moved into your bags")
            : open("InventoryBuddy") ? L($"Close your chocobo saddlebag so {piece} can be moved into your bags")
            : open("ContextMenu") || open("InventoryContext") ? L($"Close the item menu so {piece} can be moved into your bags")
            : open("InputNumeric") ? L($"Close the number window so {piece} can be moved into your bags") : null;

    public void Sent(long now)
    {
        SentRequest = true;
        deadline = now + 10_000;
    }

    public GearMoveStep Check(long now, bool sourceEmpty, bool arrived, int? total)
    {
        if (!SentRequest || Expired(now)) return GearMoveStep.Stop;
        return sourceEmpty && arrived && total == 1 ? GearMoveStep.Done : GearMoveStep.Wait;
    }
}
