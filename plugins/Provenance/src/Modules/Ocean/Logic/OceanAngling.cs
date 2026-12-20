using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Nav.Move;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Ocean.Logic;

public enum OceanRodStep { Wait, Begin, Fish, ReelIn }
internal enum RailWalkEnd { RetryStand, WaitUntilSetupEnds, RejectStand, StoppedByPlayer, Unreachable, TryHere }

/// <summary>One boat preset. The ship chooses the fishing ground and the game still decides what actually bit.</summary>
internal sealed class OceanAngling(bool collection, bool spectral, Tug scoreTug, bool mission = false) : ICatchStrategy
{
    public static readonly TimeSpan RailSetupLimit = TimeSpan.FromSeconds(30);
    private const int CastClosesBeforeDeparture = 30;

    /// <summary>Time left for the rail tiles after allowing one ground query and eight seconds to walk, turn and cast.</summary>
    public static double RailMapWait(TimeSpan setupElapsed, int secondsToDeparture)
    {
        var left = Math.Min((RailSetupLimit - setupElapsed).TotalSeconds, secondsToDeparture - CastClosesBeforeDeparture);
        return Math.Max(0, left - NavTripMaps.WalkWait.TotalSeconds - 8);
    }

    /// <summary>How far from a stand a walk may end and still try a cast where it stopped.</summary>
    public const float RailReach = 4f;

    /// <param name="gap">Where a walk without a failure ended: this far from the stand (0: unknown).</param>
    public static RailWalkEnd AfterRailWalk(ulong? request, NavFailure? failure, int relocations, double mapWaitSeconds, float gap = 0)
    {
        if (failure?.ByPlayer == true) return RailWalkEnd.StoppedByPlayer;
        if (failure?.MapExpiredFor(request) == true)
            return mapWaitSeconds > 0 ? RailWalkEnd.RetryStand : RailWalkEnd.WaitUntilSetupEnds;
        // The trip arrived as close as the map gets, or near the stand but not on it (a recorded stand can lie past the deck's
        // walkable edge, or above or below it): the cast check where it stopped decides, before the stand is given up.
        if (failure == null && gap is > 0 and <= RailReach) return RailWalkEnd.TryHere;
        return failure != null && relocations >= 2 ? RailWalkEnd.Unreachable : RailWalkEnd.RejectStand;
    }

    public static string RailSetupFailure(string? mapReason, bool waitingForNavigation)
    {
        if (mapReason != null) return L($"Navigation to the ship's rail could not check its map in time: {mapReason}");
        return waitingForNavigation ? L("Navigation to the ship's rail did not become ready. Walk to the rail and start again.")
            : L("Could not reach a place to cast. Stand at the ship's rail and start again.");
    }

    /// <summary>
    /// Seconds left at this stop. The director's clock (ContentTimeLeft − TimeOffset) can still read the last stop's offset right
    /// after a stop change (ClientStructs: "after changing zones, seems to tick down independent of the UI and then jump up").
    /// When the run saw this stop open, a director reading more than a minute below the stop's own clock during the stop's first
    /// <paramref name="stopSeconds"/> − 60 s can't be right: the stop's own clock is used instead.
    /// </summary>
    public static int StopSecondsLeft(int director, double sinceOpened, bool sawOpen, uint stopSeconds)
    {
        if (!sawOpen || stopSeconds is < 120 or > 900 || sinceOpened < 0 || sinceOpened >= stopSeconds - 60.0) return director;
        var own = (int)(stopSeconds - sinceOpened);
        return director + 60 < own ? own : director;
    }

    /// <summary>The ship closes new casts 30 seconds before departure. A line already out can still land.</summary>
    public static OceanRodStep AtStop(int secondsLeft, bool active, bool newPreset, RodPhase phase)
    {
        var between = phase is RodPhase.Idle or RodPhase.Ready;
        if (secondsLeft <= CastClosesBeforeDeparture) return secondsLeft > 0 && active && !between ? OceanRodStep.Fish : OceanRodStep.Wait;
        if (!active) return OceanRodStep.Begin;
        if (!newPreset || phase is RodPhase.Bite or RodPhase.Busy) return OceanRodStep.Fish;
        return between ? OceanRodStep.Begin : OceanRodStep.ReelIn;
    }

    public CatchPlan Plan(CatchRequest request)
    {
        var plan = CatchPlanner.Plan(request, atSea: true);
        var hookBudget = !request.UseBuffs || collection ? 0
            : request.Learned.Contains(FishingIds.TripleHook) ? FishingIds.TripleHookGp
            : request.Learned.Contains(FishingIds.DoubleHook) ? FishingIds.DoubleHookGp : 0;
        var buffs = plan.Buffs;
        if (!collection)
        {
            var budget = Math.Min(request.MaxGp, Math.Max(hookBudget, plan.TargetRoute.Mooches ? buffs.GpTarget : 0));
            buffs = buffs with
            {
                IdenticalCastTarget = false, Chum = false, SlapFish = 0, GpTarget = budget,
                ThaliaksFavor = request.UseBuffs && request.Learned.Contains(FishingIds.ThaliaksFavor),
                Cordials = request.UseCordials && budget > 0,
            };
        }
        // The duty sets the time and weather for this stop. A forecast for the open world would keep the rod idle.
        return plan with
        {
            Window = new CatchWindow(MissionCatch.AnyFishInfo(0), Array.Empty<(uint, int)>()),
            PredatorWindows = new Dictionary<uint, CatchWindow>(),
            Buffs = buffs,
        };
    }

    public RodMove Next(CatchPlan plan, RodSnapshot rod)
    {
        var move = CatchDecider.Next(plan, rod);
        if (collection || rod.Ending != CatchEnd.None || rod.Left <= 0) return move;
        var multiple = (spectral || mission) && scoreTug != Tug.Unknown && plan.Buffs.GpTarget >= FishingIds.DoubleHookGp;
        if (move.Kind == RodMoveKind.Cast)
        {
            if (multiple && !plan.TargetRoute.Mooches && !rod.Has(FishingIds.AnglersFortune))
            {
                if (rod.Has(FishingIds.IdenticalCastStatus))
                {
                    var keep = plan.Buffs.GpTarget >= FishingIds.TripleHookGp && rod.Gp >= FishingIds.TripleHookGp
                        ? FishingIds.TripleHookGp : FishingIds.DoubleHookGp;
                    if (!rod.Has(FishingIds.PrizeCatchStatus) && rod.Gp >= keep + FishingIds.PrizeCatchGp && rod.Ready(FishingIds.PrizeCatch))
                        return RodMove.Use(FishingIds.PrizeCatch);
                }
                else if (rod.JustCaught && rod.LastCatch == plan.Target.ItemId && rod.CanIdenticalCast
                    && rod.Gp >= FishingIds.IdenticalCastGp + FishingIds.DoubleHookGp && rod.Ready(FishingIds.IdenticalCast))
                    return RodMove.Use(FishingIds.IdenticalCast, rod.LastCatch);
            }
            if (!spectral && !mission && plan.Buffs.GpTarget > 0 && rod.Gp >= rod.MaxGp
                && rod.Gp >= FishingIds.ChumGp + Math.Min(plan.Buffs.GpTarget, FishingIds.DoubleHookGp)
                && !rod.Has(FishingIds.ChumStatus) && rod.Ready(FishingIds.Chum))
                return RodMove.Use(FishingIds.Chum);
        }
        if (move.Kind == RodMoveKind.Rest && rod.Phase == RodPhase.LineOut) return RodMove.Idle();
        if (move.Kind == RodMoveKind.Rest && rod.Phase == RodPhase.Bite)
        {
            var hookset = rod.Tug == Tug.Weak ? HookSet.Precise : HookSet.Powerful;
            return new RodMove(RodMoveKind.Hook, CatchDecider.HooksetFor(hookset, rod));
        }
        if (!multiple || rod.Tug != scoreTug
            || move.Kind != RodMoveKind.Hook || move.Fish != plan.Target.ItemId || rod.Has(FishingIds.AnglersFortune))
            return move;
        if (rod.Gp >= FishingIds.TripleHookGp && rod.Ready(FishingIds.TripleHook)) return move with { Id = FishingIds.TripleHook };
        if (rod.Gp >= FishingIds.DoubleHookGp && rod.Ready(FishingIds.DoubleHook)) return move with { Id = FishingIds.DoubleHook };
        return move;
    }
}
