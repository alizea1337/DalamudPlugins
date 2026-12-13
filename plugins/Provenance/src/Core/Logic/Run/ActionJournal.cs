using System.Collections.Generic;

namespace Provenance.Core.Logic.Run;

public enum ActionKind { Purchase, Company, Delivery }

/// <summary>Evidence for the player, never instructions to repeat an action.</summary>
public sealed record PendingAction(ActionKind Kind, uint Item, int Quantity, int Before, uint Job, long Submitted,
    long Gil = 0, bool HighQuality = false, uint Source = 0, uint RequestJob = 0, int Used = 0, long Reset = 0)
{
    internal bool MatchesCount(int held) => (long)held - Before == (Kind == ActionKind.Purchase ? Quantity : -Quantity);
    internal bool SameAllowance(long now) => now > 0 && now >= Submitted && now < Reset;
}

/// <summary>Only one activity runs at a time. Never overwrite a missing receipt, even on a new run.</summary>
public sealed class ActionJournal
{
    public bool Enabled { get; set; }
    public Dictionary<ulong, PendingAction> Pending { get; set; } = new();

    internal PendingAction? For(ulong character) => character == 0 ? null : Pending.GetValueOrDefault(character);

    internal bool TryRecord(ulong character, PendingAction action) =>
        Enabled && character != 0 && Pending.TryAdd(character, action);

    // A worker or review button must refer to this very entry, never another with similar contents.
    internal bool Resolve(ulong character, PendingAction action) =>
        ReferenceEquals(For(character), action) && Pending.Remove(character);
}
