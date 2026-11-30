using System;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Modules.Diadem.Logic;

/// <summary>Flotpassant exchanges each inspected resource for one approved resource, in complete sets.</summary>
internal sealed class InspectionReceipt(int raw, int approved, int submitted, DateTime sent)
{
    public static int Quantity(int held, int allowance, int perSet)
        => perSet > 0 ? Math.Max(0, Math.Min(held, allowance)) / perSet * perSet : 0;

    public int Received(int rawNow, int approvedNow, DateTime now)
    {
        var spent = raw - rawNow;
        if (submitted > 0 && spent == submitted && approvedNow - approved == submitted) return submitted;
        return now - sent >= TimeSpan.FromSeconds(12) ? -1 : 0;
    }

    public static bool Displayed(string visible, string full)
    {
        var text = MenuText.Plain(visible);
        var name = MenuText.Plain(full);
        if (name.Length == 0 || text.Length == 0) return false;
        if (text == name) return true;
        var end = text.EndsWith('…') ? 1 : text.EndsWith("...", StringComparison.Ordinal) ? 3 : 0;
        return end > 0 && text.Length > end && name.StartsWith(text[..^end], StringComparison.Ordinal);
    }
}
