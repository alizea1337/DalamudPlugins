using System;

namespace Provenance.Modules.GrandCompany.Logic;

/// <summary>Closing the officer's windows, by window id: each once, and once more when it is still open after a moment, since the game can swallow a close.</summary>
internal sealed class CompanyDismissal
{
    private static readonly TimeSpan RepeatAfter = TimeSpan.FromSeconds(2);
    private ushort window;
    private DateTime sent;
    private bool repeated;

    /// <summary>True when a close may be sent to this window now.</summary>
    public bool Next(ushort id, DateTime now)
    {
        if (window == id && (repeated || now - sent < RepeatAfter)) return false;
        repeated = window == id;
        window = id;
        sent = now;
        return true;
    }

    public void Reset() => window = 0;
}
