using System;

namespace Provenance.Core.Logic.Scrips;

internal enum ScripBagStep { Wait, Ready, Stop, InProgress }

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

    /// <summary>The run's look at every check: a stage that counts collectables needs the main bags, one that is over the whole stock.</summary>
    public (ScripBagStep Step, int Free) AtStage(DateTime now, bool counting, bool handingOver, Func<bool> bagsReady, Func<bool> stockReady,
        Func<int> freeSlots)
        => Read(now, handingOver ? stockReady() : !counting || bagsReady(), freeSlots, handingOver);

    public (ScripBagStep Step, int Free) Read(DateTime now, bool ready, Func<int> freeSlots, bool handingOver = true)
    {
        // While a receipt is pending the worker keeps its own deadline. A pause or failure
        // also belongs to the worker, even when the bags cannot be read.
        if (!ready && !handingOver)
        {
            Reset();
            return (ScripBagStep.InProgress, 0);
        }
        var step = Check(now, ready);
        return (step, step == ScripBagStep.Ready ? freeSlots() : 0);
    }
}
