using System;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// When a zone whose map failed (its terrain list couldn't be read, a thread didn't start) is read again: fifteen seconds after it was seen
/// to fail, and once more a minute after that. Another layout, or a map that got done, starts over.
/// </summary>
internal sealed class FailedVisitRetry
{
    private static readonly TimeSpan[] Waits = [TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(60)];
    private MapLayoutKey? zone;
    private TimeSpan? since;
    private int tries;

    public bool Due(MapPhase phase, MapLayoutKey key, TimeSpan now)
    {
        if (key != zone || phase == MapPhase.Ready) (zone, since, tries) = (key, null, 0);
        if (phase != MapPhase.Failed || tries == Waits.Length) return false;
        since ??= now;
        if (now - since < Waits[tries]) return false;
        since = now;
        tries++;
        return true;
    }
}
