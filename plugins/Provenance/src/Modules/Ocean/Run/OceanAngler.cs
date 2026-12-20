using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Fishing;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Ocean.Game;
using Provenance.Modules.Ocean.Logic;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Ocean.Run;

/// <summary>Fishes one stop aboard the Endeavor using the shared rod. All reads and actions run on the framework thread.</summary>
internal sealed class OceanAngler(CoreContext core)
{
    private readonly FishingGearOwnership gear = new();
    private Angler Rod => core.Angler;
    private bool OurRod => Rod.Active && Rod.BelongsTo(gear);
    private (uint Route, int Stop, bool Spectral, uint Fish, uint Bait, bool Guide, uint Mission)? session;
    private DateTime reelBy, nextPress;
    private DateTime? setupSince, noBaitSince;
    private uint missingBait;
    private int rejectedBaits;
    private (Vector3 Point, float Facing)? stand;
    private Vector3? rejectedStand;
    private bool walking;
    private ulong? walkRequest;
    private string? railMapReason;
    private int relocations;
    private bool tryHere;
    private int standIndex = -1;
    private readonly Dictionary<string, string> traced = new();
    private OceanIdle? lastIdle;
    private OceanRodStep? lastStep;
    // The spectral current's clock (the game shows no timer for it): when it was seen starting (or joined), and ending.
    private (uint Route, int Stop)? currentStop;
    private bool lastSpectral, currentStartSeen;
    private DateTime currentFrom;
    private DateTime? currentEndedAt;
    private int stopSecondsLeft;

    public bool ReelingIn { get; private set; }
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }

    public bool OwnsCatch(uint route) => route != 0 && session?.Route == route && OurRod &&
        gear.MayRelease(FishingGear.Rod) && SameWater(OceanDuty.Read());

    public void Tick(OceanDutySnapshot duty, OceanPreset preset)
    {
        var now = DateTime.UtcNow;
        if (Failure != null) return;
        WatchCurrent(duty, now);
        var idle = IdleCode(duty, preset);
        if (idle != lastIdle)
        {
            lastIdle = idle;
            DebugLog.Write(OceanRun.Key, idle == OceanIdle.None ? "angler active" : $"angler idle: {IdleText(idle, duty, preset)}");
        }
        if (idle != OceanIdle.None)
        {
            Forget();
            return;
        }
        ObserveGear(now);
        if (gear.Foreign || Rod.Active && !OurRod)
        {
            Failure = L("Fishing was taken over. Put away your rod before starting again.");
            return;
        }

        var key = (duty.RouteId, duty.StopIndex, duty.Spectral, preset.Target?.ItemId ?? 0, preset.Bait,
            preset.Collection, preset.Mission?.Id ?? 0);
        var phase = RodGame.Phase(RodGame.Read().State);
        // The cast out as the current ended lands a current fish: let it resolve (bounded by OceanAngling.CastResolveLimit).
        double? endedAgo = session is { Spectral: true } old && old.Route == duty.RouteId && old.Stop == duty.StopIndex && !duty.Spectral
            && currentEndedAt is { } ended ? (now - ended).TotalSeconds : null;
        var step = OceanAngling.AtStop(duty.SecondsLeft, OurRod, session != key, phase, endedAgo);
        if (step != lastStep)
        {
            lastStep = step;
            DebugLog.Write(OceanRun.Key, $"rod step {step}: our rod {OurRod}, new preset {session != key}, rod {phase}, seconds left {duty.SecondsLeft} "
                + $"(clock {duty.ClockLeft:0.0}, offset {duty.ClockOffset})");
        }
        switch (step)
        {
            case OceanRodStep.Wait:
                StopWalking();
                if (OurRod && duty.SecondsLeft > 0) { Rod.Stop(); Rod.Tick(); }
                else if (OurRod) Rod.Stop(now: true);
                Status = L("Waiting for the ship to move on");
                return;
            case OceanRodStep.ReelIn:
                Rod.RequestStop();
                Rod.Tick();
                Status = L("Reeling in to change tackle");
                return;
            case OceanRodStep.Fish:
                Rod.Tick();
                Status = Rod.Status;
                if (!Rod.Active) SessionEnded(now);
                return;
        }

        // Between casts a new preset can take over without putting the rod away. Drop any old scheduled action.
        if (OurRod) Rod.Stop(now: true);
        if (session?.Route != duty.RouteId || session?.Stop != duty.StopIndex)
        {
            ResetStand();
            relocations = 0;
            rejectedStand = null;
        }
        if (session != key) { missingBait = 0; rejectedBaits = 0; noBaitSince = null; }
        session = key;
        ReelingIn = false;
        var gather = core.Plans.Catalog?.Gather;
        var hole = gather?.Spot(preset.Stop.Hole(duty.Spectral));
        if (gather == null || hole == null || hole.TerritoryId != Services.ClientState.TerritoryType)
        {
            Failure = L("The fishing ground does not match the ship's current location.");
            return;
        }
        if (preset.Bait == 0 || GameState.BagCount(preset.Bait) == 0 || missingBait != 0 && GameState.BagCount(missingBait) == 0)
        {
            Trace("start", $"not fishing: no bait (preset bait {preset.Bait}, held {GameState.BagCount(preset.Bait)}, missing {missingBait})");
            WaitForBait(now);
            return;
        }
        noBaitSince = null;
        if (!AtRail(gather, hole, preset.Bait, now, duty.SecondsLeft)) return;
        var target = preset.Fish ?? MissionCatch.AnyFishInfo(preset.Bait);
        var settings = core.Config.Fishing;
        var job = new AnglerJob(target, hole, Array.Empty<(uint, int)>(), preset.Bait, gather.Fish,
            () => 1, settings.UseBuffs, settings.UseCordials)
        {
            SpotFish = gather.FishAt(hole.Id),
            FallbackBait = 0,
            Ownership = gear,
            Strategy = new OceanAngling(preset.Collection, duty.Spectral, preset.ScoreTug, preset.Mission != null, preset.Score,
                CurrentLeft, line => Trace("score", line)),
        };
        if (preset.Score is { } score && !preset.Collection)
            Trace("plan", $"score plan: mode {score.Mode}, bait {score.Bait}, targets [{string.Join(", ", score.Targets.Select(t =>
                $"{t.ItemId} tug {t.Tug} share {t.Share:0.00} value {t.Value:0}{(t.Prize ? " prize" : "")}"))}], {score.Pool.Count} fish on the bait"
                + (duty.Spectral ? $", current left {CurrentLeft():0} s (start seen {currentStartSeen})" : ""), force: true);
        Rod.Begin(job);
        Status = Rod.Status;
        Trace("start", $"fishing started: stop {duty.StopIndex} hole {hole.Id} target {target.ItemId} bait {preset.Bait} spectral {duty.Spectral} "
            + $"collection {preset.Collection} mission {preset.Mission?.Id ?? 0} -> active {Rod.Active}", force: true);
        if (!Rod.Active) Failure = Rod.Failure ?? L("Could not start fishing at this stop.");
    }

    private void SessionEnded(DateTime now)
    {
        Trace("start", $"rod session ended: {Rod.Signal} after {Rod.Casts} cast(s), missing bait {Rod.MissingBait}, failure {Rod.Failure != null}", force: true);
        if (Rod.Failure != null) { Failure = Rod.Failure; return; }
        switch (Rod.Signal)
        {
            case AnglerSignal.NoBait:
                missingBait = Rod.MissingBait != 0 ? Rod.MissingBait : session?.Bait ?? 0;
                if (missingBait != 0 && GameState.BagCount(missingBait) > 0 && ++rejectedBaits >= 3)
                {
                    Failure = L("The game could not put this bait on the line. Select it before starting again.");
                    return;
                }
                WaitForBait(now);
                break;
            case AnglerSignal.CantCast or AnglerSignal.Wary or AnglerSignal.Amiss:
                RejectStand();
                break;
            case AnglerSignal.Stopped:
                if (gear.Foreign) Failure = L("Fishing was taken over.");
                break;
        }
    }

    private void WaitForBait(DateTime now)
    {
        noBaitSince ??= now;
        Status = L("Looking for another bait in your bags");
        if ((now - noBaitSince.Value).TotalSeconds >= 4) Failure = L("There is no usable bait for this fishing ground.");
    }

    private unsafe bool AtRail(GatherData data, FishingSpotInfo hole, uint bait, DateTime now, int secondsToDeparture)
    {
        var me = Services.Objects.LocalPlayer!;
        // An owned rod is already at a castable rail. Changing water or fish is no reason to move it.
        if (gear.MayRelease(FishingGear.Rod) || stand == null && rejectedStand == null && Angler.CanCastHere())
        {
            Trace("rail", gear.MayRelease(FishingGear.Rod) ? "casting: our rod is still out" : $"casting where standing at {Where(me.Position)}");
            ResetStand();
            return true;
        }
        setupSince ??= now;
        var elapsed = now - setupSince.Value;
        if (elapsed >= OceanAngling.RailSetupLimit)
        {
            if (walking && Navigator.Failure is { } ended && ended.MapExpiredFor(walkRequest)) railMapReason = ended.Text;
            StopWalking();
            Trace("rail", $"rail setup gave up after {elapsed.TotalSeconds:0} s: stand {standIndex}, navigation ready {Navigator.Ready}, map reason {railMapReason != null}", force: true);
            Failure = OceanAngling.RailSetupFailure(railMapReason, stand != null && !Navigator.Ready);
            return false;
        }
        if (now < nextPress || Scene.Busy) return false;
        nextPress = now.AddMilliseconds(450);
        // Cast can be grey when the line has no bait, even at a good stand.
        if (RodGame.Read().Bait != bait)
        {
            RodGame.ChangeBait(bait);
            Status = L("Putting bait on the line");
            return false;
        }
        if (stand == null)
        {
            var stands = data.StandsFor(hole.Id);
            // The new holes on the same Endeavor deck share the existing rail. Never borrow a stand across territories.
            if (stands.Count == 0 && data.Spot(238) is { } recorded && recorded.TerritoryId == hole.TerritoryId)
                stands = data.StandsFor(recorded.Id);
            var points = stands.Select(p => new Vector3(p.X, p.Y, p.Z)).ToArray();
            var index = rejectedStand is { } bad ? SpotStands.Relocate(points, bad, _ => false)
                : SpotStands.First(points, me.Position, _ => false);
            Trace("rail", $"cast status {RodGame.Status(FishingIds.Cast)} where standing at {Where(me.Position)}; stand {index} of {points.Length} for hole {hole.Id}"
                + (index >= 0 ? $" at {Where(points[index])} facing {stands[index].Facing:0.00}, {Vector3.Distance(me.Position, points[index]):0.0} y away" : "")
                + (rejectedStand is { } skipped ? $", moving on from {Where(skipped)} (relocation {relocations})" : ""), force: true);
            if (index < 0) { Failure = L("No place to cast is recorded for this ship. Move to the rail and start again."); return false; }
            stand = (points[index], stands[index].Facing);
            standIndex = index;
            tryHere = false;
        }
        var aim = stand.Value;
        if (!tryHere && !SpotStands.At(me.Position, aim.Point))
        {
            Status = L("Walking to the ship's rail");
            var mapWait = OceanAngling.RailMapWait(elapsed, secondsToDeparture);
            if (walking && !Navigator.Busy)
            {
                var failure = Navigator.Failure;
                var end = OceanAngling.AfterRailWalk(walkRequest, failure, relocations, mapWait,
                    failure == null ? Navigator.Short?.By ?? SpotStands.Across(me.Position, aim.Point) : 0);
                Trace("rail", $"rail walk {walkRequest} to stand {standIndex} ended: {(failure == null ? "arrived" : "failed")}"
                    + $" (retryable {failure?.Retryable == true}, map {failure?.MapRequest != null}, by player {failure?.ByPlayer == true}, no headway {failure?.NoHeadway == true})"
                    + $", short by {Navigator.Short?.By ?? 0:0.0} y, {SpotStands.Across(me.Position, aim.Point):0.0} y from the stand; {end}", force: true);
                switch (end)
                {
                    case RailWalkEnd.WaitUntilSetupEnds:
                        railMapReason = failure!.Text;
                        walking = false;
                        walkRequest = null;
                        nextPress = setupSince.Value + OceanAngling.RailSetupLimit;
                        Status = L("Waiting for the map to the ship's rail");
                        return false;
                    case RailWalkEnd.RetryStand:
                        walking = false;
                        walkRequest = null;
                        break;
                    case RailWalkEnd.StoppedByPlayer:
                        Failure = L("The walk to the rail was stopped by you.");
                        return false;
                    case RailWalkEnd.Unreachable:
                        Failure = L($"Navigation could not reach the ship's rail. {failure!.Text}");
                        return false;
                    case RailWalkEnd.RejectStand:
                        RejectStand();
                        return false;
                    case RailWalkEnd.TryHere:
                        walking = false;
                        walkRequest = null;
                        tryHere = true;
                        break;
                }
            }
            if (!tryHere)
            {
                if (!walking && Navigator.Ready)
                {
                    walking = Navigator.MoveCloseTo(aim.Point, false, 0.45f, mayMount: false,
                        mapWaitSeconds: mapWait);
                    walkRequest = walking ? Navigator.ActiveRequest : null;
                    Trace("rail", walking ? $"rail walk to stand {standIndex} started, request {walkRequest}, map wait {mapWait:0} s"
                        : $"rail walk to stand {standIndex} not started", force: walking);
                }
                else if (!walking)
                {
                    Status = L("Waiting for navigation to the ship's rail");
                    Trace("rail", "waiting for navigation to become ready");
                }
                return false;
            }
        }
        StopWalking();
        if (!SpotStands.Faces(me.Rotation, aim.Facing))
        {
            ((GameObjectStruct*)me.Address)->SetRotation(aim.Facing);
            Status = L("Facing the water");
            return false;
        }
        if (!Angler.CanCastHere())
        {
            Trace("rail", $"cast status {RodGame.Status(FishingIds.Cast)} at {Where(me.Position)} (stand {standIndex}{(tryHere ? ", where the walk stopped" : "")}): moving on", force: true);
            RejectStand();
            return false;
        }
        Trace("rail", $"casting from stand {standIndex}{(tryHere ? " where the walk stopped" : "")} at {Where(me.Position)}", force: true);
        ResetStand();
        return true;
    }

    private static string Where(Vector3 p) => $"{p.X:0.0},{p.Y:0.0},{p.Z:0.0}";

    /// <summary>Follows the spectral current flag: its start (or the moment the run joined it) and its end.</summary>
    private void WatchCurrent(OceanDutySnapshot duty, DateTime now)
    {
        stopSecondsLeft = duty.SecondsLeft;
        var stop = (duty.RouteId, duty.StopIndex);
        if (currentStop != stop)
        {
            currentStop = stop;
            lastSpectral = duty.Spectral;
            currentFrom = now;
            currentStartSeen = false;
            currentEndedAt = null;
            return;
        }
        if (duty.Spectral == lastSpectral) return;
        lastSpectral = duty.Spectral;
        if (duty.Spectral) { currentFrom = now; currentStartSeen = true; currentEndedAt = null; }
        else currentEndedAt = now;
        DebugLog.Write(OceanRun.Key, $"spectral current {(duty.Spectral ? "started" : "ended")} at stop {duty.StopIndex}, {duty.SecondsLeft} s left at the stop");
    }

    /// <summary>Seconds left in the current: from its start, or from when the run joined it (then assumed just begun).</summary>
    private double CurrentLeft() => OceanAngling.CurrentSecondsLeft((DateTime.UtcNow - currentFrom).TotalSeconds, stopSecondsLeft, lastSpectral);

    /// <summary>
    /// Debug log only (ids and numbers): writes a decision when it differs from the last one under <paramref name="key"/>,
    /// or always with <paramref name="force"/>.
    /// </summary>
    private void Trace(string key, string text, bool force = false)
    {
        if (!force && traced.TryGetValue(key, out var last) && last == text) return;
        traced[key] = text;
        DebugLog.Write(OceanRun.Key, text);
    }

    private void RejectStand()
    {
        rejectedStand = stand?.Point ?? Services.Objects.LocalPlayer?.Position;
        StopWalking();
        stand = null;
        tryHere = false;
        if (++relocations > 2) Failure = L("Could not cast from the ship's rail. Move to a fishing spot and start again.");
        else Status = L("Trying another place at the rail");
    }

    public void Stop(bool now = false)
    {
        lastIdle = null;
        // A restart can't know when a current already running began: it is joined, not seen starting.
        currentStop = null;
        lastStep = null;
        StopWalking();
        Failure = null;
        var at = DateTime.UtcNow;
        if (!now && CanAct() && SameWater(OceanDuty.Read()))
        {
            ObserveGear(at);
            if (gear.MayRelease(FishingGear.Rod) && (OurRod || !Rod.Active))
            {
                if (OurRod) Rod.Stop();
                if (!ReelingIn) { reelBy = at.AddSeconds(8); nextPress = default; }
                ReelingIn = true;
                return;
            }
        }
        Forget();
    }

    public void TickStopping()
    {
        if (!ReelingIn) return;
        var now = DateTime.UtcNow;
        if (now >= reelBy || !CanAct() || !SameWater(OceanDuty.Read())) { Forget(); return; }
        ObserveGear(now);
        if (gear.Foreign || Rod.Active && !OurRod || gear.Owned == FishingGear.None) { Forget(); return; }
        if (OurRod) { Rod.Tick(); return; }
        if (now < nextPress) return;
        var phase = RodGame.Phase(RodGame.Read().State);
        var action = phase is RodPhase.LineOut or RodPhase.Bite ? FishingIds.Rest : FishingIds.Quit;
        if (RodGame.Ready(action)) RodGame.Use(action);
        nextPress = now.AddSeconds(1);
    }

    private bool SameWater(OceanDutySnapshot? duty)
        => duty is { Fishing: true, Finished: false } && session?.Route == duty.RouteId && session?.Stop == duty.StopIndex;

    /// <summary>Why this frame can't fish.</summary>
    private enum OceanIdle
    {
        /// <summary>It can fish.</summary>
        None,
        ShipNotFishing,
        NoRouteOrStop,
        OtherSpot,
        CannotAct,
    }

    private static OceanIdle IdleCode(OceanDutySnapshot duty, OceanPreset preset)
    {
        if (!duty.Fishing || duty.Finished) return OceanIdle.ShipNotFishing;
        if (duty.RouteId == 0 || duty.StopIndex is < 0 or > 2) return OceanIdle.NoRouteOrStop;
        if (duty.SpotId == 0 || duty.SpotId != preset.Stop.ZoneId) return OceanIdle.OtherSpot;
        return CanAct() ? OceanIdle.None : OceanIdle.CannotAct;
    }

    /// <summary>The idle reason for the debug log (ids and flags only).</summary>
    private static string IdleText(OceanIdle idle, OceanDutySnapshot duty, OceanPreset preset)
    {
        if (idle == OceanIdle.ShipNotFishing) return $"ship not fishing (status {duty.Status})";
        if (idle == OceanIdle.NoRouteOrStop) return $"route {duty.RouteId} stop {duty.StopIndex}";
        if (idle == OceanIdle.OtherSpot) return $"ship's spot {duty.SpotId} is not the preset's {preset.Stop.ZoneId}";
        var c = Services.Condition;
        return $"can't act: job {GameState.CurrentJob}, dead {Services.Objects.LocalPlayer?.IsDead}, between areas {c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51]}, "
            + $"cutscene event {c[ConditionFlag.OccupiedInCutSceneEvent]}, cutscene {c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.WatchingCutscene78]}";
    }

    private static bool CanAct()
    {
        var c = Services.Condition;
        return GameState.CurrentJob == FishAccess.Fisher && Services.Objects.LocalPlayer is { IsDead: false }
            && !c[ConditionFlag.BetweenAreas] && !c[ConditionFlag.BetweenAreas51] && !c[ConditionFlag.OccupiedInCutSceneEvent]
            && !c[ConditionFlag.WatchingCutscene] && !c[ConditionFlag.WatchingCutscene78];
    }

    private void ObserveGear(DateTime now) =>
        gear.Observe(now, Rod.RodOut, false, Services.Condition[ConditionFlag.Gathering]);

    private void StopWalking()
    {
        if (walking) Navigator.Stop();
        walking = false;
        walkRequest = null;
    }

    private void ResetStand()
    {
        StopWalking();
        stand = null;
        tryHere = false;
        standIndex = -1;
        setupSince = null;
        railMapReason = null;
        nextPress = default;
    }

    private void Forget()
    {
        if (OurRod) Rod.Stop(now: true);
        ResetStand();
        gear.Clear();
        session = null;
        // The next stop logs its own decisions again (lastIdle stays: Forget runs every idle frame).
        lastStep = null;
        traced.Clear();
        rejectedStand = null;
        noBaitSince = null;
        missingBait = 0;
        rejectedBaits = 0;
        relocations = 0;
        ReelingIn = false;
    }
}
