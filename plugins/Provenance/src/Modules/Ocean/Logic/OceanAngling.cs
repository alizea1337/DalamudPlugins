using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Nav.Move;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Ocean.Logic;

public enum OceanRodStep { Wait, Begin, Fish, ReelIn }
internal enum RailWalkEnd { RetryStand, WaitUntilSetupEnds, RejectStand, StoppedByPlayer, Unreachable, TryHere }

/// <summary>
/// One boat preset. The ship chooses the fishing ground and the game still decides what actually bit. Three ways to fish:
/// a Fish Guide target (<paramref name="collection"/>: the shared catch rules alone); a spectral current for points with the
/// community table and the fishing buffs on (<see cref="OceanScoreAngling"/>); otherwise every bite is caught and the score
/// tug (or a mission's fish told apart on its bait) gets a multi-hook.
/// </summary>
/// <param name="score">The targets worth a multi-hook and the fish that bite on the bait (the community table); null: the older
/// rule (the score tug inside the fish data's window).</param>
/// <param name="currentLeft">Seconds left in the spectral current (<see cref="CurrentSecondsLeft"/>); null: plenty.</param>
/// <param name="trace">Debug log lines (ids and numbers only), for target bites, refusals and combo steps.</param>
internal sealed class OceanAngling(bool collection, bool spectral, Tug scoreTug, bool mission = false, OceanScorePlan? score = null,
    Func<double>? currentLeft = null, Action<string>? trace = null) : ICatchStrategy
{
    /// <summary>Fishing a current for points with the community table; null otherwise.</summary>
    private readonly OceanScoreAngling? current = spectral && !mission && !collection && score != null
        ? new OceanScoreAngling(score, currentLeft, trace) : null;

    /// <summary>A spectral current lasts two minutes, three when extended (seen only as the flag staying on), and ends with the stop's last 30 s.</summary>
    public const double CurrentSeconds = 120, ExtendedCurrentSeconds = 180;

    /// <summary>How long the cast out when a current ends may take to resolve before it is reeled in.</summary>
    public const double CastResolveLimit = 40;

    /// <summary>Double Hook, Identical Cast, Prize Catch and Triple Hook (the guide's DH-IC-PC-TH).</summary>
    public const int ComboGp = FishingIds.DoubleHookGp + FishingIds.IdenticalCastGp + FishingIds.PrizeCatchGp + FishingIds.TripleHookGp;

    /// <summary>Prize Catch and the Triple Hook it is kept for (the Ruby method).</summary>
    public const int PrizeGp = FishingIds.PrizeCatchGp + FishingIds.TripleHookGp;

    /// <summary>Seconds the combo needs: Double Hook, landing four, Identical Cast, Prize Catch and the cast (the research's 25 s).</summary>
    public const double ComboSeconds = 25;

    /// <summary>Identical Cast, Prize Catch and the cast must all go out before the current ends.</summary>
    public const double IdenticalCastSeconds = 8;

    /// <summary>Prize Catch and the cast (also: a bite let go can still be followed by a cast).</summary>
    public const double PrizeCatchSeconds = 5;

    /// <summary>Patience II pays only from this maximum GP (the research: +36% at 700 GP, a loss at 600).</summary>
    public const int PatienceMaxGp = 700;

    /// <summary>
    /// Seconds left in the current: two minutes from its start (unknown when joined part-way: assumed just begun), three once
    /// it is still on <see cref="ExtendedMarginSeconds"/> after two (none inside that margin, where the flag may lag a normal
    /// current's end), at most the stop's time to its last 30 s; none once the flag is off.
    /// </summary>
    public static double CurrentSecondsLeft(double? sinceStart, int stopSecondsLeft, bool spectralNow = true)
    {
        if (!spectralNow) return 0;
        var since = sinceStart ?? 0;
        if (since >= CurrentSeconds && since < CurrentSeconds + ExtendedMarginSeconds) return 0;
        var length = since < CurrentSeconds ? CurrentSeconds : ExtendedCurrentSeconds;
        return Math.Max(0, Math.Min(length - since, stopSecondsLeft - CastClosesBeforeDeparture));
    }

    /// <summary>A current still on this long after two minutes is an extended one, not a late off-edge.</summary>
    public const double ExtendedMarginSeconds = 2;

    /// <summary>GP a backup's multi-hook leaves for the target's method: all of it with 90 s or more left, none in the last 40 s.</summary>
    public static int Reserve(OceanScoreMode mode, double secondsLeft) => OceanScoreMethod.For(mode).Reserve(secondsLeft);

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

    /// <summary>
    /// The ship closes new casts 30 seconds before departure. A line already out can still land. A new preset reels a line in,
    /// except the cast out as a current ended (<paramref name="currentEndedAgo"/> seconds ago): its bite was settled when it went
    /// out, so it lands a current fish; it may take <see cref="CastResolveLimit"/> seconds.
    /// </summary>
    public static OceanRodStep AtStop(int secondsLeft, bool active, bool newPreset, RodPhase phase, double? currentEndedAgo = null)
    {
        var between = phase is RodPhase.Idle or RodPhase.Ready;
        if (secondsLeft <= CastClosesBeforeDeparture) return secondsLeft > 0 && active && !between ? OceanRodStep.Fish : OceanRodStep.Wait;
        if (!active) return OceanRodStep.Begin;
        if (!newPreset || phase is RodPhase.Bite or RodPhase.Busy) return OceanRodStep.Fish;
        if (!between && currentEndedAgo is >= 0 and < CastResolveLimit) return OceanRodStep.Fish;
        return between ? OceanRodStep.Begin : OceanRodStep.ReelIn;
    }

    public CatchPlan Plan(CatchRequest request)
    {
        var plan = CatchPlanner.Plan(request, atSea: true);
        bool Has(uint action) => request.Learned.Contains(action);
        var hookBudget = !request.UseBuffs || collection ? 0
            : Has(FishingIds.TripleHook) ? FishingIds.TripleHookGp
            : Has(FishingIds.DoubleHook) ? FishingIds.DoubleHookGp : 0;
        // Ruby keeps Prize Catch and its Triple Hook topped up (OceanScoreMethod.RaisesGpTarget).
        if (current != null) hookBudget = current.HookBudget(hookBudget, request.Learned);
        // Nothing at the spot can be told apart: no multi-hook will be paid for, so no GP is raised for one.
        if ((current != null || mission) && score is { Targets.Count: 0 }) hookBudget = 0;
        var buffs = plan.Buffs;
        if (!collection)
        {
            var budget = Math.Min(request.MaxGp, Math.Max(hookBudget, plan.TargetRoute.Mooches ? buffs.GpTarget : 0));
            buffs = buffs with
            {
                IdenticalCastTarget = false, Chum = false, SlapFish = 0, GpTarget = budget,
                ThaliaksFavor = request.UseBuffs && Has(FishingIds.ThaliaksFavor) && budget > 0,
                Cordials = request.UseCordials && budget > 0,
            };
            // Without Double Hook: Patience II on every cast in the current (plain Patience below 700 maximum GP, the guide's
            // fallback), each bite with its own hookset (F5).
            if (current?.Patience(request) is { } patience)
            {
                var gp = (patience == FishingIds.PatienceII ? FishingIds.PatienceIIGp : FishingIds.PatienceGp) + FishingIds.HooksetGp;
                buffs = buffs with
                {
                    Patience = [patience], PatienceOnTackle = true, GpTarget = gp, Cordials = request.UseCordials,
                    ThaliaksFavor = request.UseBuffs && Has(FishingIds.ThaliaksFavor),
                };
            }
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
        // With the fishing buffs off, nothing is spent: the older path then hooks every bite plainly.
        if (current != null && plan.Settings.UseBuffs) return current.Next(plan, rod, move);
        var multiple = (spectral || mission) && (score != null ? score.Targets.Count > 0 : scoreTug != Tug.Unknown)
                       && plan.Buffs.GpTarget >= FishingIds.DoubleHookGp;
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
        if (!multiple || rod.Phase != RodPhase.Bite || move.Kind != RodMoveKind.Hook || rod.Has(FishingIds.AnglersFortune)) return move;
        if (score != null)
        {
            // A mission's fish with the community table: only a bite that can be told apart on this bait (F1).
            var read = score.Read(rod);
            var identical = rod.Cast?.IdenticalFish == plan.Target.ItemId && OceanScoreAngling.TugFits(scoreTug, rod.Tug);
            if (read.Fish != plan.Target.ItemId && !identical)
            {
                Trace($"mission bite {rod.Tug} at {rod.SinceCast:0.0} s on bait {score.Bait}: {OceanScoreAngling.Refusal(read)} -> Hook");
                return new RodMove(RodMoveKind.Hook, FishingIds.Hook, read.Fish);
            }
            move = move with { Fish = plan.Target.ItemId };
        }
        else if (rod.Tug != scoreTug || move.Fish != plan.Target.ItemId) return move;
        if (rod.Gp >= FishingIds.TripleHookGp && rod.Ready(FishingIds.TripleHook)) return move with { Id = FishingIds.TripleHook };
        if (rod.Gp >= FishingIds.DoubleHookGp && rod.Ready(FishingIds.DoubleHook)) return move with { Id = FishingIds.DoubleHook };
        return move;
    }

    private void Trace(string line) => trace?.Invoke(line);
}
