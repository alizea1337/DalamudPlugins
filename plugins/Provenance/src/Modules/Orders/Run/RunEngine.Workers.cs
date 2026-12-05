using System;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Game;
using Provenance.Core.Logic.Planning;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: the gatherer and the fisher, one at a time: who works now, and the hand-over.
internal sealed partial class RunEngine
{
    // ------------------------------------------------------------------ choosing the worker

    /// <summary>Clears the worker hand-over state for a new gathering stage.</summary>
    private void ResetWorkers()
    {
        worker = Worker.Land;
        switchingTo = null;
        handoverAt = default;
        landWaitingSince = null;
        landIdleUntil = default;
        reelInSince = null;
        reelInHard = false;
        fisherStuck = false;
        strayNodeSince = null;
        workerError = null;
        onlyUnreachableSince = null;
        fishWaits.Clear();
        fishWindowsEnd = default;
        usedAsBait.Clear();
    }

    /// <summary>
    /// Which worker should work now, and whether either has something to do right now: a fish whose
    /// window is open (or about to) first, then nodes that are up, then fish that always bite. With
    /// nothing to do, whoever has the next window waits for it (the gatherer goes ahead to timed nodes).
    /// </summary>
    private (Worker? Want, bool Work) WantedWorker()
    {
        var fishNow = Fish.HasWorkNow;
        if (fishNow && DueFish() != null) return (Worker.Fish, true);
        if (LandHasWork()) return (Worker.Land, true);
        if (fishNow) return (Worker.Fish, true);

        var landLeft = workTargets.Any(t => t.Supply != Supply.Fish && WorkLeft(t) > 0 && !Gather.Unreachable.Contains(t.ItemId));
        var fishLeft = fishWaits.Keys.Any(id => !Fish.Unreachable.Contains(id));
        if (landLeft != fishLeft) return (landLeft ? Worker.Land : Worker.Fish, false);
        if (!landLeft) return (null, false);
        var landNext = LandNextWindow();
        var fishNext = SoonestFishWindow()?.Wait;
        if (landNext is { } l && (fishNext is not { } f || l <= f)) return (Worker.Land, false);
        return (fishNext != null ? Worker.Fish : null, false);
    }

    /// <summary>
    /// The gatherer has something to do now. While it works (and has had a moment to look), its own view
    /// counts: busy with a node, a trip or upkeep is work, so is waiting for a timed node that opens within
    /// the lead, and "nothing to gather" for a few seconds isn't. Otherwise it goes by the targets: a regular
    /// item, or a timed node that is up or opens within the lead.
    /// </summary>
    private bool LandHasWork()
    {
        var now = DateTime.UtcNow;
        if (worker == Worker.Land && switchingTo == null && Gather.Running && now - landActiveSince >= TimeSpan.FromSeconds(1))
        {
            if (!Gather.Waiting)
            {
                landWaitingSince = null;
                landIdleUntil = default;
                return true;
            }
            // A timed node that isn't up yet but opens within the lead: the gatherer only takes nodes that are up,
            // so it waits for this one and sets out the moment it opens. That's its own wait, not "nothing to
            // gather" (handing over would bring it back late, after the catch under way).
            if (!Gather.WaitingToRetry && LandNextWindow(closed: true) is { } opens && opens <= TimeSpan.FromMinutes(Settings.TimedLeadMinutes))
            {
                landWaitingSince = null;
                landIdleUntil = default;
                return true;
            }
            landWaitingSince ??= now;
            if (now - landWaitingSince < LandSettle) return LandWorkByTargets();
            // It finds nothing although the targets say otherwise (nodes given up on for a while): fish meanwhile,
            // and look again after a while, or as the next timed node opens if that comes first.
            if (LandWorkByTargets())
                landIdleUntil = now + (LandNextWindow(closed: true) is { } next && next < LandRecheck ? next : LandRecheck);
            return false;
        }
        return LandWorkByTargets() && now >= landIdleUntil;
    }

    /// <summary>Materia extraction or aetherial reduction is open (the gatherer's upkeep between nodes): not a moment to hand over.</summary>
    private static bool UpkeepOpen => Interact.IsOpen("Materialize") || Interact.IsOpen("MaterializeDialog")
        || Interact.IsOpen("PurifyItemSelector") || Interact.IsOpen("PurifyResult") || Interact.IsOpen("PurifyAutoDialog");

    /// <summary>A land target is up now or opens within the lead, going by the targets alone.</summary>
    private bool LandWorkByTargets()
    {
        var catalog = core.Plans.Catalog!;
        var now = DateTimeOffset.UtcNow;
        var lead = TimeSpan.FromMinutes(Settings.TimedLeadMinutes);
        foreach (var t in workTargets)
        {
            if (t.Supply == Supply.Fish || WorkLeft(t) <= 0 || Gather.Unreachable.Contains(t.ItemId)) continue;
            if (!Timed(t)) return true;
            var mask = catalog.TimedMask(t.ItemId);
            if (mask == 0 || Core.Logic.Timing.Eorzea.UntilOpen(mask, now) is { } w && w <= lead) return true;
        }
        return false;
    }

    /// <summary>
    /// The timed node still needed that opens soonest (zero when one is up), or null. With <paramref name="closed"/>,
    /// only nodes that aren't up yet count (one that is up may be one the gatherer can't use at this hour).
    /// </summary>
    private TimeSpan? LandNextWindow(bool closed = false)
    {
        var catalog = core.Plans.Catalog!;
        var now = DateTimeOffset.UtcNow;
        TimeSpan? best = null;
        foreach (var t in workTargets.Where(t => Timed(t) && WorkLeft(t) > 0 && !Gather.Unreachable.Contains(t.ItemId)))
            if (catalog.TimedMask(t.ItemId) is var mask and not 0 && Core.Logic.Timing.Eorzea.UntilOpen(mask, now) is { } w
                && (!closed || w > TimeSpan.Zero) && (best == null || w < best))
                best = w;
        return best;
    }

    /// <summary>
    /// Hands the gathering stage to the wanted worker once the current one is between nodes or catches:
    /// the fisher lands its catch and reels in first; the gatherer finishes the node it's on, and a short
    /// pause catches a node it had just pressed. True while a hand-over is under way.
    /// </summary>
    private bool TickSwitch(Worker? want, bool busy)
    {
        var next = want ?? switchingTo;
        if (next is not { } target || target == worker)
        {
            if (switchingTo != null) CancelSwitch();
            return false;
        }
        switchingTo = target;
        if (worker == Worker.Fish)
        {
            if (!FisherIn())
            {
                Headline = Fish.View is { Spear: true } ? L("Gathering after this spearfishing node") : L("Gathering after this catch");
                Detail = Fish.Status;
                return true;
            }
        }
        else if (busy)
        {
            // On a node (or one that opened as the gatherer was paused): it's gathered to the end first.
            if (handoverAt != default) { Gather.Resume(); handoverAt = default; }
            Headline = L("Fishing after this node");
            Detail = Gather.Status;
            return true;
        }
        else if (handoverAt == default)
        {
            CancelNodeTrip();
            Gather.Pause();
            handoverAt = DateTime.UtcNow + Handover;
            return true;
        }
        else if (DateTime.UtcNow < handoverAt) return true;

        string? why = null;
        if (target == Worker.Fish)
            why = DueFish() is { } due ? due.Wait > TimeSpan.Zero ? L($"{ItemName(due.ItemId)} bites in {Short(due.Wait)}; fishing first.") : L($"{ItemName(due.ItemId)} bites now; fishing first.")
                : !Targets.Any(t => t.Supply != Supply.Fish && Left(t) > 0) ? L("Gathering done; on to fishing.")
                : Fish.HasWorkNow ? L("Nothing to gather right now; fishing meanwhile.") : null;
        else if (LandWorkByTargets()) why = L("Back to gathering.");
        Activate(target, why);
        return false;
    }

    /// <summary>The hand-over isn't wanted any more: the current worker carries on.</summary>
    private void CancelSwitch()
    {
        if (worker == Worker.Fish) Fish.Resume(); // withdraws the pause request; the fishing goes on
        else if (handoverAt != default) ResumeGatherer();
        switchingTo = null;
        handoverAt = default;
        reelInSince = null;
        reelInHard = false;
    }

    /// <summary>Pauses the current worker and starts the other one (both may be paused, after crafting or a pause).</summary>
    private void Activate(Worker next, string? why = null)
    {
        switchingTo = null;
        handoverAt = default;
        reelInSince = null;
        reelInHard = false;
        strayNodeSince = null;
        if (next == Worker.Fish)
        {
            CancelNodeTrip();
            Gather.Pause();
            Fish.Resume();
        }
        else
        {
            Fish.Pause();
            ResumeGatherer();
        }
        worker = next;
        if (why != null) Add(why, false);
    }

    /// <summary>The gatherer carries on (a hand-over, a trip ahead that ended): its "nothing to gather" counts afresh once it has looked again.</summary>
    private void ResumeGatherer()
    {
        Gather.Resume();
        landWaitingSince = null;
        landActiveSince = DateTime.UtcNow;
    }

    /// <summary>The active worker runs: a "Keep going" before the catch was in, or a resume that came early, can leave it paused.</summary>
    private void KeepWorkerGoing()
    {
        if (switchingTo != null || tripSpot != null) return;
        if (worker == Worker.Fish) { if (Fish.IsPaused) Fish.Resume(); }
        else if (!Gather.Running) ResumeGatherer();
    }

    /// <summary>
    /// True once the rod is in and no catch or spearfishing node is under way. Until then the fisher is
    /// asked to finish the catch and reel in; after a long while it is told to let the bite go, then Quit
    /// is pressed here, and if even that fails the run stops (next check).
    /// </summary>
    private bool FisherIn()
    {
        if (!Fish.Busy && !Services.Condition[ConditionFlag.Fishing])
        {
            reelInSince = null;
            reelInHard = false;
            return true;
        }
        var now = DateTime.UtcNow;
        if (reelInSince is not { } since)
        {
            reelInSince = now;
            Fish.RequestPause();
            return false;
        }
        if (!reelInHard && now - since > ReelInPatience)
        {
            reelInHard = true;
            Fish.Pause();
            Add(L("The catch under way took too long; letting it go and reeling in."), true);
        }
        else if (reelInHard && now - since > ReelInPatience + TimeSpan.FromSeconds(20))
        {
            LastResortQuit();
            if (now - since > ReelInPatience + TimeSpan.FromMinutes(1)) fisherStuck = true;
        }
        return false;
    }

    /// <summary>
    /// A gathering window that opened as the fisher took over (the gatherer had just pressed the node):
    /// the gatherer works it to the end first. Spearfishing opens its own window, so this never mistakes it.
    /// </summary>
    private void WatchStrayNode()
    {
        if (worker != Worker.Fish || (!Interact.IsOpen("Gathering") && !Interact.IsOpen("GatheringMasterpiece")))
        {
            strayNodeSince = null;
            return;
        }
        strayNodeSince ??= DateTime.UtcNow;
        if (DateTime.UtcNow - strayNodeSince < TimeSpan.FromSeconds(2)) return;
        Activate(Worker.Land, L("A node opened just as fishing took over; gathering it first."));
    }
}
