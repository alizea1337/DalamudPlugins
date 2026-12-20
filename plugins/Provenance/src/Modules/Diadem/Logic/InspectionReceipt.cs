using System;
using System.Linq;
using Provenance.Core.Logic.Nav.Links;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Logic;

/// <summary>Count only approved items received on this order that are also free to use.</summary>
internal sealed class ApprovedProgress(int wanted, int freeAtStart)
{
    private int receipts, stalled, best;
    public int Received { get; private set; }
    public int Missing => Math.Max(0, wanted - Received);
    public string? Refusal { get; private set; }

    public bool AnotherBatch(int held, int allowance, int batch)
        => Refusal == null && Missing > 0 && InspectionReceipt.Quantity(held, allowance, batch) > 0;

    public void Recheck(int free) => Received = Math.Min(receipts, Math.Max(0, free - freeAtStart));

    public string? Record(int output, int free)
    {
        receipts += output;
        Recheck(free);
        stalled = Received > best ? 0 : stalled + 1;
        best = Math.Max(best, Received);
        if (stalled >= 2)
            Refusal = output == 0 ? L("Two inspections yielded no approved items.")
                : L("The approved items are reserved or no longer in your bags.");
        return Refusal;
    }
}

/// <summary>The whole submitted stack must leave the bags before any output can be credited.</summary>
internal sealed class InspectionReceipt(int raw, int approved, int submitted, DateTime sent)
{
    public int Submitted => submitted;

    public static int Quantity(int held, int allowance, int perSet)
        => perSet > 0 ? Math.Max(0, Math.Min(held, allowance)) / perSet * perSet : 0;

    public int Received(int rawNow, int approvedNow, DateTime now)
        => Read(rawNow, approvedNow, now, false) ?? 0;

    public int? Measured(int rawNow, int approvedNow, DateTime now)
        => Read(rawNow, approvedNow, now, true);

    private int? Read(int rawNow, int approvedNow, DateTime now, bool measureOutput)
    {
        var spent = raw - rawNow;
        var gain = approvedNow - approved;
        var settled = now - sent >= TimeSpan.FromSeconds(12);
        // A partial bag update can precede the rest of the output. Allow it the full receipt window.
        if (submitted > 0 && spent == submitted && (gain == submitted || measureOutput && settled && gain >= 0)) return gain;
        return settled ? -1 : null;
    }

    /// <summary>Shortest cut name (plain characters) accepted without an ellipsis.</summary>
    public const int CutPrefix = 12;

    /// <summary>
    /// Whether a staging row's label shows this item name: in full, cut with an ellipsis, or, only when the row's icon
    /// is the item's own, cut by the text node's width with no ellipsis. A cut without an ellipsis must keep at least
    /// <see cref="CutPrefix"/> characters and must not also start the name of any other inspection item
    /// (<paramref name="rivals"/>), so the cut text alone still names this item.
    /// </summary>
    public static bool Displayed(string visible, string full, bool iconMatches = false, params string[] rivals)
    {
        var text = MenuText.Plain(visible);
        var name = MenuText.Plain(full);
        if (name.Length == 0 || text.Length == 0) return false;
        if (text == name) return true;
        var end = text.EndsWith('…') ? 1 : text.EndsWith("...", StringComparison.Ordinal) ? 3 : 0;
        if (end > 0) return text.Length > end && name.StartsWith(text[..^end], StringComparison.Ordinal);
        return iconMatches && text.Length >= CutPrefix && name.StartsWith(text, StringComparison.Ordinal)
            && !rivals.Any(r => MenuText.Plain(r) is var other && other != name && other.StartsWith(text, StringComparison.Ordinal));
    }

    /// <summary>
    /// The set size a staging row shows: its number, which may be repeated ("10/10" is 10). 0 when the label holds no
    /// number or two different ones ("5/10"), so a staged-of-set count never passes as the set size.
    /// </summary>
    public static int SetSize(string label)
    {
        int? size = null;
        for (var i = 0; i < label.Length;)
        {
            if (label[i] is < '0' or > '9') { i++; continue; }
            var start = i;
            while (i < label.Length && label[i] is >= '0' and <= '9') i++;
            if (!int.TryParse(label.AsSpan(start, i - start), out var value) || size is { } seen && value != seen) return 0;
            size = value;
        }
        return size ?? 0;
    }
}
