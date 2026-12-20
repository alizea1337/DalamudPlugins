using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Fishing;

namespace Provenance.Modules.Ocean.Logic;

/// <summary>A bite in a scored current, read and weighed by <see cref="OceanScoreAngling"/> before the method has its say.</summary>
/// <param name="Target">The target the bite is (null: none); <paramref name="Rank"/> its place (0 the first, -1 none).</param>
/// <param name="Identical">The fish an Identical Cast bite is (0: not one).</param>
/// <param name="Reach">GP this tick can raise without waiting.</param>
/// <param name="Where">The bite for the debug log.</param>
internal readonly record struct OceanScoreBite(RodSnapshot Rod, double Left, OceanBiteRead Read, OceanScoreTarget? Target, int Rank,
    uint Identical, bool PrizeUp, int Reach, IReadOnlySet<uint> Learned, string Where, Action<string> Trace);

/// <summary>A cast about to go out in a scored current with targets, Double Hook learnt and no Patience up.</summary>
/// <param name="PrizeFits">Prize Catch can go up now and still leave Triple Hook paid for, with the cast still in the current.</param>
internal readonly record struct OceanScoreCast(RodSnapshot Rod, double Left, OceanScoreTarget First, int Reach, bool PrizeFits,
    IReadOnlySet<uint> Learned, Action<string> Trace);

/// <summary>
/// How a spectral current is fished for points (<see cref="OceanScoreMode"/>), in one place: what the method costs, which
/// actions it needs, whether the GP target is raised for it, and what it does at a bite and before a cast. Pure.
/// </summary>
internal abstract class OceanScoreMethod
{
    private static readonly OceanScoreMethod Combo = new ComboMethod(), Prize = new PrizeMethod(), None = new NoMethod();

    /// <summary>The method of a mode. A mission's fish and a plan with nothing to tell apart have none.</summary>
    public static OceanScoreMethod For(OceanScoreMode mode) => mode switch
    {
        OceanScoreMode.Combo => Combo,
        OceanScoreMode.Prize => Prize,
        _ => None,
    };

    /// <summary>GP the method spends on the target once it starts (what a backup's multi-hook leaves for it).</summary>
    public abstract int Gp { get; }

    /// <summary>The method can run with these actions.</summary>
    public abstract bool Learned(IReadOnlySet<uint> learned);

    /// <summary>The GP target is raised to <see cref="Gp"/> (else it stays at the best multi-hook's).</summary>
    public virtual bool RaisesGpTarget => false;

    /// <summary>GP a backup's multi-hook leaves for the target's method: all of it with 90 s or more left, none in the last 40 s.</summary>
    public int Reserve(double secondsLeft) => (int)Math.Round(Gp * Math.Clamp((secondsLeft - 40) / 50, 0, 1));

    /// <summary>The method's own move at a bite, before the best affordable hook; null: none.</summary>
    public virtual RodMove? AtBite(in OceanScoreBite bite) => null;

    /// <summary>The method's own move before a cast; null: cast.</summary>
    public virtual RodMove? BeforeCast(in OceanScoreCast cast) => null;

    /// <summary>Indigo: catch everything; Double Hook the first target, then Identical Cast, Prize Catch and Triple Hook (F4).</summary>
    private sealed class ComboMethod : OceanScoreMethod
    {
        public override int Gp => OceanAngling.ComboGp;

        public override bool Learned(IReadOnlySet<uint> learned) => learned.Contains(FishingIds.DoubleHook) && learned.Contains(FishingIds.IdenticalCast)
            && learned.Contains(FishingIds.PrizeCatch) && learned.Contains(FishingIds.TripleHook);

        // The GP target stays at Triple Hook's 700 (RaisesGpTarget false): a higher target would drink the cordial right
        // after the Double Hook and lose part of it to the GP cap, leaving Prize Catch short.

        public override RodMove? AtBite(in OceanScoreBite b)
        {
            var rod = b.Rod;
            // Double Hook the first target when the whole DH-IC-PC-TH can be paid for.
            if (!(b.Rank == 0 && b.Identical == 0 && !b.PrizeUp && Learned(b.Learned) && b.Reach >= Gp
                  && rod.Gp >= FishingIds.DoubleHookGp && rod.Ready(FishingIds.DoubleHook) && b.Left >= OceanAngling.ComboSeconds)) return null;
            b.Trace($"{b.Where}: target {b.Target!.ItemId} -> Double Hook, combo starts (gp {rod.Gp}, reach {b.Reach}, left {b.Left:0})");
            return new RodMove(RodMoveKind.Hook, FishingIds.DoubleHook, b.Target.ItemId);
        }

        public override RodMove? BeforeCast(in OceanScoreCast c)
        {
            var rod = c.Rod;
            if (rod.Has(FishingIds.IdenticalCastStatus))
            {
                if (!c.PrizeFits) return null;
                c.Trace($"combo: Prize Catch (gp {rod.Gp}, reach {c.Reach}, left {c.Left:0})");
                return RodMove.Use(FishingIds.PrizeCatch);
            }
            var first = c.First.ItemId;
            if (rod.JustCaught && rod.LastCatch == first && rod.CanIdenticalCast && rod.Ready(FishingIds.IdenticalCast)
                && rod.Gp >= FishingIds.IdenticalCastGp && c.Reach >= FishingIds.IdenticalCastGp + FishingIds.DoubleHookGp
                && c.Left >= OceanAngling.IdenticalCastSeconds)
            {
                c.Trace($"combo: Identical Cast on {first} (gp {rod.Gp}, reach {c.Reach}, left {c.Left:0})");
                return RodMove.Use(FishingIds.IdenticalCast, first);
            }
            return null;
        }
    }

    /// <summary>Ruby: Prize Catch before a cast, let every other bite go while a new cast can still go out, Triple Hook the target.</summary>
    private sealed class PrizeMethod : OceanScoreMethod
    {
        public override int Gp => OceanAngling.PrizeGp;

        public override bool Learned(IReadOnlySet<uint> learned) => learned.Contains(FishingIds.PrizeCatch) && learned.Contains(FishingIds.TripleHook);

        /// <summary>Ruby keeps Prize Catch and its Triple Hook topped up.</summary>
        public override bool RaisesGpTarget => true;

        public override RodMove? AtBite(in OceanScoreBite b)
        {
            // Prize Catch is kept for a target worth it; another bite is let go while a new cast can still go out.
            if (!(b.PrizeUp && b.Target is not { Prize: true } && b.Left > OceanAngling.PrizeCatchSeconds)) return null;
            b.Trace($"{b.Where}: {(b.Target != null ? $"backup {b.Target.ItemId} not worth Prize Catch" : OceanScoreAngling.Refusal(b.Read))} -> Rest, Prize Catch kept");
            return RodMove.RestBite();
        }

        public override RodMove? BeforeCast(in OceanScoreCast c)
        {
            if (!c.PrizeFits) return null;
            c.Trace($"prize: Prize Catch for {c.First.ItemId} (gp {c.Rod.Gp}, reach {c.Reach}, left {c.Left:0})");
            return RodMove.Use(FishingIds.PrizeCatch);
        }
    }

    /// <summary>No method: a mission's fish, or nothing to tell apart. Each target bite gets the best affordable multi-hook.</summary>
    private sealed class NoMethod : OceanScoreMethod
    {
        public override int Gp => 0;

        public override bool Learned(IReadOnlySet<uint> learned) => false;
    }
}
