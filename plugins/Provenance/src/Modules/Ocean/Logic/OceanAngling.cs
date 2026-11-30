using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Fishing;

namespace Provenance.Modules.Ocean.Logic;

public enum OceanRodStep { Wait, Begin, Fish, ReelIn }

/// <summary>One boat preset. The ship chooses the fishing ground and the game still decides what actually bit.</summary>
internal sealed class OceanAngling(bool collection, bool spectral, Tug scoreTug, bool mission = false) : ICatchStrategy
{
    /// <summary>The ship closes new casts 30 seconds before departure. A line already out can still land.</summary>
    public static OceanRodStep AtStop(int secondsLeft, bool active, bool newPreset, RodPhase phase)
    {
        var between = phase is RodPhase.Idle or RodPhase.Ready;
        if (secondsLeft <= 30) return secondsLeft > 0 && active && !between ? OceanRodStep.Fish : OceanRodStep.Wait;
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
