using System;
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

    public bool ReelingIn { get; private set; }
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }

    public bool OwnsCatch(uint route) => route != 0 && session?.Route == route && OurRod &&
        gear.MayRelease(FishingGear.Rod) && SameWater(OceanDuty.Read());

    public void Tick(OceanDutySnapshot duty, OceanPreset preset)
    {
        var now = DateTime.UtcNow;
        if (Failure != null) return;
        if (!duty.Fishing || duty.Finished || duty.RouteId == 0 || duty.StopIndex is < 0 or > 2
            || duty.SpotId == 0 || duty.SpotId != preset.Stop.ZoneId || !CanAct())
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
        var step = OceanAngling.AtStop(duty.SecondsLeft, OurRod, session != key, phase);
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
        var hole = gather?.Spot(duty.Spectral ? preset.Stop.SpectralSpotId : preset.Stop.NormalSpotId);
        if (gather == null || hole == null || hole.TerritoryId != Services.ClientState.TerritoryType)
        {
            Failure = L("The fishing ground does not match the ship's current location.");
            return;
        }
        if (preset.Bait == 0 || GameState.BagCount(preset.Bait) == 0 || missingBait != 0 && GameState.BagCount(missingBait) == 0)
        {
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
            Strategy = new OceanAngling(preset.Collection, duty.Spectral, preset.ScoreTug, preset.Mission != null),
        };
        Rod.Begin(job);
        Status = Rod.Status;
        if (!Rod.Active) Failure = Rod.Failure ?? L("Could not start fishing at this stop.");
    }

    private void SessionEnded(DateTime now)
    {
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
            ResetStand();
            return true;
        }
        setupSince ??= now;
        var elapsed = now - setupSince.Value;
        if (elapsed >= OceanAngling.RailSetupLimit)
        {
            if (walking && Navigator.Failure is { } ended && ended.MapExpiredFor(walkRequest)) railMapReason = ended.Text;
            StopWalking();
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
            if (index < 0) { Failure = L("No place to cast is recorded for this ship. Move to the rail and start again."); return false; }
            stand = (points[index], stands[index].Facing);
        }
        var aim = stand.Value;
        if (!SpotStands.At(me.Position, aim.Point))
        {
            if (!Navigator.Available)
            {
                Failure = L("Navigation is unavailable. Stand at the ship's rail and start again.");
                return false;
            }
            Status = L("Walking to the ship's rail");
            var mapWait = OceanAngling.RailMapWait(elapsed, secondsToDeparture);
            if (walking && !Navigator.Busy)
            {
                var failure = Navigator.Failure;
                switch (OceanAngling.AfterRailWalk(walkRequest, failure, relocations, mapWait))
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
                }
            }
            if (!walking && Navigator.Ready)
            {
                walking = Navigator.MoveCloseTo(aim.Point, false, 0.45f, mayMount: false,
                    mapWaitSeconds: mapWait);
                walkRequest = walking ? Navigator.ActiveRequest : null;
            }
            else if (!walking) Status = L("Waiting for navigation to the ship's rail");
            return false;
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
            RejectStand();
            return false;
        }
        ResetStand();
        return true;
    }

    private void RejectStand()
    {
        rejectedStand = stand?.Point ?? Services.Objects.LocalPlayer?.Position;
        StopWalking();
        stand = null;
        if (++relocations > 2) Failure = L("Could not cast from the ship's rail. Move to a fishing spot and start again.");
        else Status = L("Trying another place at the rail");
    }

    public void Stop(bool now = false)
    {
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
        rejectedStand = null;
        noBaitSince = null;
        missingBait = 0;
        rejectedBaits = 0;
        relocations = 0;
        ReelingIn = false;
    }
}
