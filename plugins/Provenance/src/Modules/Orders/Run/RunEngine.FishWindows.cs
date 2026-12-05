using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Planning;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

// The order run: when the fish bite, and reeling in after fishing stops.
internal sealed partial class RunEngine
{
    /// <summary>
    /// Real time until a fish target bites at its best spot, as last checked: zero when it bites now,
    /// <see cref="TimeSpan.MaxValue"/> when not within the forecast; null without a window (or when done).
    /// </summary>
    public TimeSpan? FishWait(uint itemId) => fishWaits.GetValueOrDefault(itemId);

    /// <summary>The fish target with a window that bites soonest (zero: now), or null when none bites within the forecast.</summary>
    private (uint ItemId, TimeSpan Wait)? SoonestFishWindow()
    {
        (uint ItemId, TimeSpan Wait)? best = null;
        foreach (var (id, wait) in fishWaits)
            if (wait is { } w && w != TimeSpan.MaxValue && !Fish.Unreachable.Contains(id) && (best is not { } b || w < b.Wait))
                best = (id, w);
        return best;
    }

    /// <summary>A fish with a window that bites now, or soon enough that the fisher should take over (<see cref="FishLead"/>).</summary>
    private (uint ItemId, TimeSpan Wait)? DueFish()
    {
        (uint ItemId, TimeSpan Wait)? best = null;
        foreach (var (id, wait) in fishWaits)
            if (wait is { } w && w != TimeSpan.MaxValue && w <= FishLead(id) && !Fish.Unreachable.Contains(id) && (best is not { } b || w < b.Wait))
                best = (id, w);
        return best;
    }

    /// <summary>
    /// How early the fisher takes over for a fish with a window: its own lead (the minutes to be at the spot
    /// before it opens, and catching the fish for Fisher's Intuition first, as early as the angler starts on them;
    /// <see cref="Core.Workers.Fishing.Fisher.LeadFor"/>) and the trip there.
    /// </summary>
    private TimeSpan FishLead(uint itemId) => Fish.LeadFor(itemId) + FishTrip;

    /// <summary>Asks the fisher when each fish still needed bites, and when the last of them can be in.</summary>
    private void UpdateFishWaits()
    {
        fishWaits.Clear();
        var perMinute = Math.Max(0.05, core.Config.Timings.FishPerMinute);
        var end = TimeSpan.Zero;
        foreach (var t in workTargets)
        {
            if (t.Supply != Supply.Fish) continue;
            var left = WorkLeft(t);
            if (left <= 0) continue;
            // Collectables waiting to be reduced: that's work now, whatever the fish's window.
            var wait = GathererLeft(t) <= 0 ? TimeSpan.Zero : Fish.WaitFor(t.ItemId);
            fishWaits[t.ItemId] = wait;
            if (wait is { } w && w != TimeSpan.MaxValue && w + TimeSpan.FromMinutes(left / perMinute) is var done && done > end) end = done;
        }
        fishWindowsEnd = end > TimeSpan.Zero ? DateTime.UtcNow + end : default;
    }

    // ------------------------------------------------------------------ fishing: stopping, by-catch, headlines

    /// <summary>
    /// Ends fishing. With the rod still out (or a catch or spearfishing window under way), the fisher keeps
    /// its ticks for a while after this until it has reeled in: <see cref="TickFishWindDown"/>.
    /// </summary>
    private void StopFisher(bool now = false)
    {
        if (!fishBegun && !ReelingIn) return;
        if (now)
        {
            Fish.Stop(now: true);
            fishWindDownUntil = default;
            return;
        }
        var gone = !Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer is not { IsDead: false };
        var rodOut = Fish.Busy || Services.Condition[ConditionFlag.Fishing];
        Fish.Stop(now: gone);
        if ((hosted ? Fish.Idle : !rodOut) || gone) return;
        fishWindDownUntil = DateTime.UtcNow + WindDown;
        windDownTickFailed = false;
    }

    /// <summary>The fisher's tick threw during the wind-down: only Quit is pressed from then on.</summary>
    private bool windDownTickFailed;
    private bool windDownNeedsReview;
    private static string CheckFishingGear => L("Put the rod away or close the spearfishing window before continuing.");

    /// <summary>
    /// Fishing stopped with something still out (the run ended, or went on past gathering): the fisher keeps its
    /// ticks while it is busy, as it reels in, lets the bite go and closes a spearfishing window; Quit is pressed
    /// here too in the last seconds. A gathering stage ticks the fisher itself.
    /// </summary>
    private void TickFishWindDown(bool ownsTick = false)
    {
        if (hosted ? Fish.Idle : !Fish.Busy && !Services.Condition[ConditionFlag.Fishing])
        {
            fishWindDownUntil = default;
            return;
        }
        if (!ownsTick && Active && Stage == RunStage.Gather) return;
        var now = DateTime.UtcNow;
        if (now > fishWindDownUntil)
        {
            fishWindDownUntil = default;
            Fish.EndWindDown();
            if (hosted && Fish.GearOut)
            {
                windDownNeedsReview = true;
                if (Active) Stop(CheckFishingGear, true, now: true);
            }
            if (Services.Condition[ConditionFlag.Fishing]) Add(L("The fishing rod is still out; use Quit to put it away."), true);
            return;
        }
        if (Services.Objects.LocalPlayer is not { IsDead: false } || Services.Condition[ConditionFlag.BetweenAreas]) return;
        if (!windDownTickFailed)
        {
            try { Fish.Tick(); }
            catch (Exception e)
            {
                Services.Log.Error(e, "The fisher's tick failed while reeling in");
                windDownTickFailed = true;
                if (fishWindDownUntil - now > TimeSpan.FromSeconds(10)) fishWindDownUntil = now + TimeSpan.FromSeconds(10);
            }
        }
        // The fisher should have reeled in by now: Quit as a last resort.
        if (fishWindDownUntil - now < TimeSpan.FromSeconds(10)) LastResortQuit();
    }

    public bool ReelingIn => fishWindDownUntil != default;

    /// <summary>The fisher didn't reel in: Quit, at most every 3 s, never while dead, zoning or in a cutscene.</summary>
    private void LastResortQuit()
    {
        var c = Services.Condition;
        if (!c[ConditionFlag.Fishing] || DateTime.UtcNow < nextQuitPress || !Fish.MayQuitRod) return;
        if (Services.Objects.LocalPlayer is not { IsDead: false } || c[ConditionFlag.BetweenAreas]
            || c[ConditionFlag.OccupiedInCutSceneEvent] || c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.WatchingCutscene78]) return;
        nextQuitPress = DateTime.UtcNow.AddSeconds(3);
        const FFXIVClientStructs.FFXIV.Client.Game.ActionType action = FFXIVClientStructs.FFXIV.Client.Game.ActionType.Action;
        if (GameState.CanUse(action, FishAccess.Quit)) GameState.Use(action, FishAccess.Quit);
    }
}
