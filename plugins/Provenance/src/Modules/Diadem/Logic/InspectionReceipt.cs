using System;
using Provenance.Core.Logic.Nav.Links;

namespace Provenance.Modules.Diadem.Logic;

/// <summary>Flotpassant exchanges each inspected resource for one approved resource, in complete sets.</summary>
internal sealed class InspectionReceipt(int raw, int approved, int batch, DateTime sent)
{
    public int Received(int rawNow, int approvedNow, DateTime now)
    {
        var spent = raw - rawNow;
        if (batch > 0 && spent >= batch && spent % batch == 0 && approvedNow - approved == spent) return spent;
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
