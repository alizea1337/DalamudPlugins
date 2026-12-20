using System;
using System.Collections.Generic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Scrips;

/// <summary>Apply live order edits before spending gil or submitting a copy. Never remove an
/// outstanding submission from the front of the queue until its receipt has been checked.</summary>
internal sealed class AppraisalVisit(Func<uint, bool> protectedItem, Action<string> warn)
{
    private bool reportedOrder;
    public string? Problem { get; private set; }

    // The run can use the combined detail for its stop notification. Each part was already logged.
    public bool Reported(string detail) => Problem == detail;

    public void Reset()
    {
        reportedOrder = false;
        Problem = null;
    }

    public void Report(string message)
    {
        Problem = Problem == null ? message : Problem + " " + message;
        warn(message);
    }

    public bool KeepForOrder(uint item)
    {
        if (!protectedItem(item)) return false;
        if (!reportedOrder)
        {
            reportedOrder = true;
            Report(L("Your saved order now needs these collectables. They are staying in your bags."));
        }
        return true;
    }

    public bool StillNeeded(List<uint> queue, bool pending = false)
    {
        if (!pending) queue.RemoveAll(KeepForOrder);
        return queue.Count > 0;
    }
}
