using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Text;

namespace Provenance.Modules.Logbook.Logic;

internal readonly record struct LogSalePrompt(uint Window, string? Question, bool MustKeep)
{
    public string? ReplyKey => Question == null ? null : QuestionShape.Normal(Question);

    // Record the attempt before handing control to the game. Only a known pre-click refusal is retryable.
    // A quantity (null) or the same question can reappear under a new window id during one sale.
    public bool TrySend(HashSet<string?> attempted, Func<bool> send)
    {
        var key = ReplyKey;
        if (!attempted.Add(key)) return false;
        if (send()) return true;
        attempted.Remove(key);
        return false;
    }
}

/// <summary>One sale sent to a gil shop, with the bag total for this item and quality before the click.</summary>
internal readonly record struct LogSaleReceipt(int BeforeCount, int StackSize, int BeforeGil)
{
    public static bool MustKeep(bool collectable, bool materia, bool bonded, string? prompt, IReadOnlyList<QuestionShape> warnings)
        => collectable || materia || bonded || QuestionShape.AnyFits(prompt, warnings);

    // Square Enix's product comparison gives both possession limits.
    public static bool CanReceiveGil(int? gil, bool freeTrial, uint price = 1, int quantity = 1, bool highQuality = false)
    {
        var cap = freeTrial ? 300_000 : 999_999_999;
        // The HQ premium rounds up per item. The ordinary output filter excludes value from attached materia.
        var unit = highQuality ? (price * 11L + 9) / 10 : price;
        return gil >= 0 && quantity > 0 && unit > 0 && unit <= (cap - gil) / quantity;
    }

    public bool Confirmed(int? count, int? gil, bool slotCleared)
        => slotCleared && count == BeforeCount - StackSize && gil > BeforeGil;

    public bool Declined(bool ownedDismissal, bool shopIdle, int? count, bool sameSlot)
        => ownedDismissal && shopIdle && count == BeforeCount && sameSlot;
}
