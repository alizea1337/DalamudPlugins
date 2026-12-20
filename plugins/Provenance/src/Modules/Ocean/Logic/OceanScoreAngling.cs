using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;

namespace Provenance.Modules.Ocean.Logic;

/// <summary>
/// A spectral current fished for points with the community table (findings F1, F3-F6), with the fishing buffs on: every bite
/// is read on the bait's windows, targets get the best multi-hook the GP allows, and the mode's method
/// (<see cref="OceanScoreMethod"/>) adds its own moves. <see cref="OceanAngling"/> hands the ticks over. Pure.
/// </summary>
/// <param name="currentLeft">Seconds left in the spectral current; null: plenty.</param>
/// <param name="trace">Debug log lines (ids and numbers only).</param>
internal sealed class OceanScoreAngling(OceanScorePlan score, Func<double>? currentLeft, Action<string>? trace)
{
    private readonly OceanScoreMethod method = OceanScoreMethod.For(score.Mode);

    /// <summary>The GP the plan raises for multi-hooks: the method's cost when it raises the target and can run, else <paramref name="hookBudget"/>.</summary>
    public int HookBudget(int hookBudget, IReadOnlySet<uint> learned)
        => hookBudget > 0 && score.Targets.Count > 0 && method.RaisesGpTarget && method.Learned(learned) ? method.Gp : hookBudget;

    /// <summary>The Patience a current without Double Hook uses: Patience II from 700 maximum GP, else Patience when it and its hookset fit; or null.</summary>
    public uint? Patience(CatchRequest request)
    {
        if (!request.UseBuffs || request.Learned.Contains(FishingIds.DoubleHook)) return null;
        if (request.Learned.Contains(FishingIds.PatienceII) && request.MaxGp >= OceanAngling.PatienceMaxGp) return FishingIds.PatienceII;
        if (request.Learned.Contains(FishingIds.Patience) && request.MaxGp >= FishingIds.PatienceGp + FishingIds.HooksetGp) return FishingIds.Patience;
        return null;
    }

    public RodMove Next(CatchPlan plan, RodSnapshot rod, RodMove move)
    {
        var left = currentLeft?.Invoke() ?? double.PositiveInfinity;
        switch (rod.Phase)
        {
            case RodPhase.Bite:
                return Bite(plan.Settings, rod, left);
            case RodPhase.LineOut when move.Kind == RodMoveKind.Rest:
                // Every bite is decided at the bite: the line stays out. The stop's end and the count reached returned earlier
                // (Ending, Left); the Rests dropped here are "the target's window is past" and "nothing wanted is left", and in
                // a current every fish at the spot still scores, so reeling in would only cost the Rest and a new cast.
                return RodMove.Idle();
            case RodPhase.Ready or RodPhase.Idle when move.Kind == RodMoveKind.Cast:
                return BeforeCast(plan.Settings, rod, left) ?? move;
            default:
                return move;
        }
    }

    /// <summary>An Identical Cast bite is the fish it was used on unless a read tug says otherwise (no tug read: trust it).</summary>
    public static bool TugFits(Tug expected, Tug read) => read == Tug.Unknown || expected == Tug.Unknown || read == expected;

    public static string Refusal(OceanBiteRead read)
        => read.Refusal == OceanBiteRefusal.None ? $"fish {read.Fish} is no target" : $"{read.Refusal} [{string.Join(",", read.Candidates)}]";

    /// <summary>GP this tick can raise without waiting: GP, Thaliak's Favor for every 3 Angler's Art, a cordial that can be drunk now.</summary>
    private static int Reach(CatchSettings settings, RodSnapshot rod)
    {
        var thaliak = settings.UseBuffs && settings.Learned.Contains(FishingIds.ThaliaksFavor)
            ? FishingIds.ThaliaksFavorGp * (rod.Stacks(FishingIds.AnglersArt) / FishingIds.ThaliaksFavorArt) : 0;
        var cordial = settings.UseCordials && rod.Cordials.Count > 0 ? rod.Cordials.Max(c => c.Gp) : 0;
        return rod.Gp + thaliak + cordial;
    }

    private RodMove Bite(CatchSettings settings, RodSnapshot rod, double left)
    {
        // Identical Cast brings the fish it was used on; a bite with another tug is read as usual.
        var identical = rod.Cast is { IdenticalFish: var ic and not 0 } && score.RankOf(ic) is var r and >= 0 && TugFits(score.Targets[r].Tug, rod.Tug) ? ic : 0u;
        var read = identical != 0 ? new OceanBiteRead(identical, OceanBiteRefusal.None, [identical]) : score.Read(rod);
        var rank = score.RankOf(read.Fish);
        var where = $"bite {rod.Tug} at {rod.SinceCast:0.0} s on bait {score.Bait}";

        // Without Double Hook (Patience II on), or under Patience anyway (multi-hooks fail then): the hookset of the fish it can be (F5).
        if (!settings.Learned.Contains(FishingIds.DoubleHook) || rod.Has(FishingIds.AnglersFortune))
        {
            var hookset = HooksetOf(read, rod.Tug, rod.Intuition);
            var id = CatchDecider.HooksetFor(hookset, rod);
            Trace($"{where}: {(read.Fish != 0 ? $"fish {read.Fish}" : Refusal(read))}, hookset {hookset} -> {id}");
            return new RodMove(RodMoveKind.Hook, id, read.Fish);
        }

        var prizeUp = rod.Has(FishingIds.PrizeCatchStatus);
        var target = rank >= 0 ? score.Targets[rank] : null;
        var reach = Reach(settings, rod);
        if (method.AtBite(new OceanScoreBite(rod, left, read, target, rank, identical, prizeUp, reach, settings.Learned, where, Trace)) is { } own)
            return own;
        if (target == null)
        {
            Trace($"{where}: {Refusal(read)} -> Hook");
            return new RodMove(RodMoveKind.Hook, FishingIds.Hook, read.Fish);
        }

        var reserve = rank == 0 || identical != 0 || prizeUp && target.Prize || !method.Learned(settings.Learned) ? 0 : method.Reserve(left);
        var hook = rod.Gp >= FishingIds.TripleHookGp && reach - reserve >= FishingIds.TripleHookGp && rod.Ready(FishingIds.TripleHook) ? FishingIds.TripleHook
            : rod.Gp >= FishingIds.DoubleHookGp && reach - reserve >= FishingIds.DoubleHookGp && rod.Ready(FishingIds.DoubleHook) ? FishingIds.DoubleHook
            : FishingIds.Hook;
        Trace($"{where}: {(rank == 0 ? "target" : $"backup {rank}")} {target.ItemId}{(identical != 0 ? " (Identical Cast)" : "")} -> {hook} "
            + $"(gp {rod.Gp}, reach {reach}, reserve {reserve}, left {left:0})");
        return new RodMove(RodMoveKind.Hook, hook, target.ItemId);
    }

    /// <summary>The hookset every fish the bite can be shares; else the one most of those fish (or, with none, of the fish with this tug that can bite) use.</summary>
    private HookSet HooksetOf(OceanBiteRead read, Tug tug, bool intuition)
    {
        var candidates = score.Pool.Where(f => read.Candidates.Contains(f.ItemId)).ToList();
        if (candidates.Count == 0) candidates = score.Pool.Where(f => f.Tug == tug && (intuition || !f.NeedsIntuition)).ToList();
        var byTug = candidates.GroupBy(f => f.HookSet).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault();
        return byTug?.Key ?? (tug == Tug.Weak ? HookSet.Precise : HookSet.Powerful);
    }

    /// <summary>The method's move before a cast (Identical Cast and Prize Catch), only if the cast still goes out in the current.</summary>
    private RodMove? BeforeCast(CatchSettings settings, RodSnapshot rod, double left)
    {
        if (!settings.Learned.Contains(FishingIds.DoubleHook) || score.Targets.Count == 0 || rod.Has(FishingIds.AnglersFortune)) return null;
        var reach = Reach(settings, rod);
        var prizeFits = settings.Learned.Contains(FishingIds.TripleHook) && !rod.Has(FishingIds.PrizeCatchStatus) && rod.Gp >= FishingIds.PrizeCatchGp
            && rod.Ready(FishingIds.PrizeCatch) && reach - FishingIds.PrizeCatchGp >= FishingIds.TripleHookGp && left >= OceanAngling.PrizeCatchSeconds;
        return method.BeforeCast(new OceanScoreCast(rod, left, score.Targets[0], reach, prizeFits, settings.Learned, Trace));
    }

    private void Trace(string line) => trace?.Invoke(line);
}
