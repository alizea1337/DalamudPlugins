using System;

namespace Provenance.Core.Logic.Run;

internal sealed class RetainerSampling
{
    private DateTime next;

    public bool Due(DateTime now, bool beforeDismiss)
    {
        if (!beforeDismiss && now < next) return false;
        next = now.AddSeconds(1);
        return true;
    }
}

internal enum RetainerStep { Idle, FindBell, City, Travel, Home, Talk, PickRetainer, RetainerMenu, Withdraw, Dismiss, CloseList, Done, Failed }
internal enum RetainerCleanup { None, List, Inventory }

internal static class RetainerWithdrawal
{
    // A parent run can cancel the visit again after Fail already cancelled it.
    public static RetainerCleanup Cleanup(RetainerStep step, bool inventoryVisible, bool sameRetainer) => step switch
    {
        RetainerStep.RetainerMenu or RetainerStep.Withdraw or RetainerStep.Dismiss
            when inventoryVisible && sameRetainer => RetainerCleanup.Inventory,
        RetainerStep.Talk or RetainerStep.PickRetainer or RetainerStep.CloseList when !inventoryVisible => RetainerCleanup.List,
        _ => RetainerCleanup.None,
    };

    // A close request may have been ignored during a busy scene. A submitted bell interaction
    // can also open a list on the frame after the gathering session requested a stop.
    /// <param name="held">The visit ended at a pause, with every window closed.</param>
    public static bool NeedsReviewOnStop(RetainerStep step, bool opening, bool listVisible, bool held = false)
        => !held && (step is RetainerStep.RetainerMenu or RetainerStep.Withdraw or RetainerStep.Dismiss or RetainerStep.CloseList
            || step == RetainerStep.Talk && opening
            || step is RetainerStep.Talk or RetainerStep.PickRetainer && listVisible);

    // Crystal stacks in particular can move only in part. Credit what actually left the source.
    public static int Confirmed(int before, int remaining, int bagBefore, int bagNow)
    {
        var moved = Math.Max(0, before - remaining);
        return bagNow - bagBefore >= moved ? moved : 0;
    }
}
