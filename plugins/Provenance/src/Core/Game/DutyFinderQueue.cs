using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Provenance.Core.Logic.Duties;

namespace Provenance.Core.Game;

/// <summary>The Duty Finder's queue as an NPC duty registration reads it (Ocean Fishing, the Diadem). Framework thread only.</summary>
internal static unsafe class DutyFinderQueue
{
    /// <summary>Any queue, offer or accepted offer: an NPC registration starts only without one.</summary>
    public static bool Active()
    {
        var finder = ContentsFinder.Instance();
        return Services.Condition[ConditionFlag.InDutyQueue] || Interact.IsOpen("ContentsFinderConfirm")
            || finder != null && finder->QueueInfo.QueueState is ContentsFinderQueueState.Pending
                or ContentsFinderQueueState.Queued or ContentsFinderQueueState.Ready or ContentsFinderQueueState.Accepted;
    }

    public static DutyQueueState State(ContentsFinderQueueState state) => state switch
    {
        ContentsFinderQueueState.Pending or ContentsFinderQueueState.Queued => DutyQueueState.Queued,
        ContentsFinderQueueState.Ready => DutyQueueState.Ready,
        ContentsFinderQueueState.Accepted => DutyQueueState.Accepted,
        ContentsFinderQueueState.None => DutyQueueState.None,
        _ => DutyQueueState.Other,
    };

    /// <summary>The one regular duty the queue names, without a roulette and for <paramref name="classJob"/>; otherwise null.
    /// Withdrawal needs the duty named in the queue itself.</summary>
    public static uint? OnlyQueuedDuty(ref ContentsFinderQueueInfo queue, uint classJob)
    {
        if (queue.QueuedContentRouletteId != 0 || queue.QueuedClassJobId != classJob) return null;
        uint onlyDuty = 0;
        foreach (var e in queue.QueuedEntries)
        {
            if (e.Id == 0) continue;
            if (onlyDuty != 0 || e.ContentType != ContentsType.Regular) return null;
            onlyDuty = e.Id;
        }
        return onlyDuty == 0 ? null : onlyDuty;
    }
}
