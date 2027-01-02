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
    /// <param name="ours">This visit opened the bell or called a retainer: a list the player opened stays open.</param>
    public static RetainerCleanup Cleanup(RetainerStep step, bool inventoryVisible, bool sameRetainer, bool ours) => step switch
    {
        RetainerStep.RetainerMenu or RetainerStep.Withdraw or RetainerStep.Dismiss
            when inventoryVisible && sameRetainer => RetainerCleanup.Inventory,
        RetainerStep.Talk or RetainerStep.PickRetainer or RetainerStep.CloseList when ours && !inventoryVisible => RetainerCleanup.List,
        _ => RetainerCleanup.None,
    };

    // A close request may have been ignored during a busy scene. A submitted bell interaction
    // can also open a list on the frame after the gathering session requested a stop.
    /// <param name="ours">This visit opened the bell or called a retainer. At a list the player opened nothing of it is pending.</param>
    /// <param name="held">The visit ended at a pause, with every window closed.</param>
    public static bool NeedsReviewOnStop(RetainerStep step, bool opening, bool listVisible, bool ours, bool held = false)
        => !held && (step is RetainerStep.RetainerMenu or RetainerStep.Withdraw or RetainerStep.Dismiss
            || step == RetainerStep.CloseList && ours
            || step == RetainerStep.Talk && opening
            || step is RetainerStep.Talk or RetainerStep.PickRetainer && listVisible && ours);

    /// <summary>The farewell of a dismissed retainer, when the game counts nobody as called any more.</summary>
    /// <param name="active">The retainer called at the bell: 0 for none, null when that can't be read.</param>
    public static bool ClicksFarewell(bool inventoryVisible, ulong? active) => !inventoryVisible && active == 0;

    // Crystal stacks in particular can move only in part. Credit what actually left the source.
    public static int Confirmed(int before, int remaining, int bagBefore, int bagNow)
    {
        var moved = Math.Max(0, before - remaining);
        return bagNow - bagBefore >= moved ? moved : 0;
    }
}
