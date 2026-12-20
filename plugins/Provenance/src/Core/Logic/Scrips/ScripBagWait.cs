using System;

namespace Provenance.Core.Logic.Scrips;

internal enum ScripBagStep { Wait, Ready, Stop }

/// <summary>A loading bag is neither empty nor full. Check before counting copies or free slots.</summary>
internal sealed class ScripBagWait
{
    private DateTime? since;

    public void Reset() => since = null;

    public ScripBagStep Check(DateTime now, bool ready)
    {
        if (ready)
        {
            Reset();
            return ScripBagStep.Ready;
        }
        since ??= now;
        return now - since.Value >= TimeSpan.FromSeconds(10) ? ScripBagStep.Stop : ScripBagStep.Wait;
    }

    public (ScripBagStep Step, int Free) Read(DateTime now, bool ready, Func<int> freeSlots)
    {
        var step = Check(now, ready);
        return (step, step == ScripBagStep.Ready ? freeSlots() : 0);
    }
}
