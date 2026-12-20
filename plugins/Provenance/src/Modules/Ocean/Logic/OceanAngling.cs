using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Nav.Move;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Ocean.Logic;

public enum OceanRodStep { Wait, Begin, Fish, ReelIn }
internal enum RailWalkEnd { RetryStand, WaitUntilSetupEnds, RejectStand, StoppedByPlayer, Unreachable, TryHere }

/// <summary>One boat preset. The ship chooses the fishing ground and the game still decides what actually bit.</summary>
/// <param name="score">The targets worth a multi-hook and the fish that bite on the bait (the community table); null: the older
/// rule (the score tug inside the fish data's window).</param>
/// <param name="currentLeft">Seconds left in the spectral current (<see cref="CurrentSecondsLeft"/>); null: plenty.</param>
/// <param name="trace">Debug log lines (ids and numbers only), for target bites, refusals and combo steps.</param>
internal sealed class OceanAngling(bool collection, bool spectral, Tug scoreTug, bool mission = false, OceanScorePlan? score = null,
    Func<double>? currentLeft = null, Action<string>? trace = null) : ICatchStrategy
{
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
    public static int Reserve(OceanScoreMode mode, double secondsLeft)
    {
        var cost = mode == OceanScoreMode.Prize ? PrizeGp : mode == OceanScoreMode.Combo ? ComboGp : 0;
        return (int)Math.Round(cost * Math.Clamp((secondsLeft - 40) / 50, 0, 1));
    }

    private IReadOnlySet<uint> learned = new HashSet<uint>();
    private bool useCordials, useBuffs;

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
        learned = request.Learned;
        useCordials = request.UseCordials;
        useBuffs = request.UseBuffs;
        var plan = CatchPlanner.Plan(request, atSea: true);
        bool Has(uint action) => request.Learned.Contains(action);
        var hookBudget = !request.UseBuffs || collection ? 0
            : Has(FishingIds.TripleHook) ? FishingIds.TripleHookGp
            : Has(FishingIds.DoubleHook) ? FishingIds.DoubleHookGp : 0;
        // Ruby keeps Prize Catch and its Triple Hook topped up. The Indigo combo stays at Triple Hook's 700: a higher target
        // would drink the cordial right after the Double Hook and lose part of it to the GP cap, leaving Prize Catch short.
        if (hookBudget > 0 && ScoreCurrent && score!.Targets.Count > 0 && score.Mode == OceanScoreMode.Prize
            && Has(FishingIds.PrizeCatch) && Has(FishingIds.TripleHook))
            hookBudget = PrizeGp;
        // Nothing at the spot can be told apart: no multi-hook will be paid for, so no GP is raised for one.
        if ((ScoreCurrent || mission) && score is { Targets.Count: 0 }) hookBudget = 0;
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
            if (PatienceCurrent(request) is { } patience)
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

    /// <summary>Fishing a current for points with the community table.</summary>
    private bool ScoreCurrent => spectral && !mission && !collection && score != null;

    private bool ComboLearned => learned.Contains(FishingIds.DoubleHook) && learned.Contains(FishingIds.IdenticalCast)
        && learned.Contains(FishingIds.PrizeCatch) && learned.Contains(FishingIds.TripleHook);

    /// <summary>The Patience a current without Double Hook uses: Patience II from 700 maximum GP, else Patience when it and its hookset fit; or null.</summary>
    private uint? PatienceCurrent(CatchRequest request)
    {
        if (!ScoreCurrent || !request.UseBuffs || request.Learned.Contains(FishingIds.DoubleHook)) return null;
        if (request.Learned.Contains(FishingIds.PatienceII) && request.MaxGp >= PatienceMaxGp) return FishingIds.PatienceII;
        if (request.Learned.Contains(FishingIds.Patience) && request.MaxGp >= FishingIds.PatienceGp + FishingIds.HooksetGp) return FishingIds.Patience;
        return null;
    }

    public RodMove Next(CatchPlan plan, RodSnapshot rod)
    {
        var move = CatchDecider.Next(plan, rod);
        if (collection || rod.Ending != CatchEnd.None || rod.Left <= 0) return move;
        // With the fishing buffs off, nothing is spent: the older path then hooks every bite plainly.
        if (ScoreCurrent && useBuffs) return ScoreNext(plan, rod, move);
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
            var read = Read(rod);
            var identical = rod.Cast?.IdenticalFish == plan.Target.ItemId && TugFits(scoreTug, rod.Tug);
            if (read.Fish != plan.Target.ItemId && !identical)
            {
                Trace($"mission bite {rod.Tug} at {rod.SinceCast:0.0} s on bait {score.Bait}: {Refusal(read)} -> Hook");
                return new RodMove(RodMoveKind.Hook, FishingIds.Hook, read.Fish);
            }
            move = move with { Fish = plan.Target.ItemId };
        }
        else if (rod.Tug != scoreTug || move.Fish != plan.Target.ItemId) return move;
        if (rod.Gp >= FishingIds.TripleHookGp && rod.Ready(FishingIds.TripleHook)) return move with { Id = FishingIds.TripleHook };
        if (rod.Gp >= FishingIds.DoubleHookGp && rod.Ready(FishingIds.DoubleHook)) return move with { Id = FishingIds.DoubleHook };
        return move;
    }

    // ------------------------------------------------------------------ a spectral current for points (F1, F3-F6)

    private RodMove ScoreNext(CatchPlan plan, RodSnapshot rod, RodMove move)
    {
        var left = currentLeft?.Invoke() ?? double.PositiveInfinity;
        switch (rod.Phase)
        {
            case RodPhase.Bite:
                return ScoreBite(rod, left);
            case RodPhase.LineOut when move.Kind == RodMoveKind.Rest:
                // Every bite is decided at the bite: the line stays out. The stop's end and the count reached returned earlier
                // (Ending, Left); the Rests dropped here are "the target's window is past" and "nothing wanted is left", and in
                // a current every fish at the spot still scores, so reeling in would only cost the Rest and a new cast.
                return RodMove.Idle();
            case RodPhase.Ready or RodPhase.Idle when move.Kind == RodMoveKind.Cast:
                return BeforeCast(rod, left) ?? move;
            default:
                return move;
        }
    }

    /// <summary>The bite read on the windows of the plan's bait; refused when the cast went out with another bait or a fish.</summary>
    private OceanBiteRead Read(RodSnapshot rod)
    {
        if (rod.Cast is { Context.Mooch: true } || rod.Bait != 0 && rod.Bait != score!.Bait) return new OceanBiteRead(0, OceanBiteRefusal.OtherBait, []);
        return OceanBites.Identify(score!.Pool, score.Bait, rod.Tug, rod.SinceCast, rod.Intuition);
    }

    /// <summary>An Identical Cast bite is the fish it was used on unless a read tug says otherwise (no tug read: trust it).</summary>
    private static bool TugFits(Tug expected, Tug read) => read == Tug.Unknown || expected == Tug.Unknown || read == expected;

    private static string Refusal(OceanBiteRead read)
        => read.Refusal == OceanBiteRefusal.None ? $"fish {read.Fish} is no target" : $"{read.Refusal} [{string.Join(",", read.Candidates)}]";

    /// <summary>GP this tick can raise without waiting: GP, Thaliak's Favor for every 3 Angler's Art, a cordial that can be drunk now.</summary>
    private int Reach(RodSnapshot rod)
    {
        var thaliak = useBuffs && learned.Contains(FishingIds.ThaliaksFavor) ? FishingIds.ThaliaksFavorGp * (rod.Stacks(FishingIds.AnglersArt) / FishingIds.ThaliaksFavorArt) : 0;
        var cordial = useCordials && rod.Cordials.Count > 0 ? rod.Cordials.Max(c => c.Gp) : 0;
        return rod.Gp + thaliak + cordial;
    }

    private RodMove ScoreBite(RodSnapshot rod, double left)
    {
        var s = score!;
        // Identical Cast brings the fish it was used on; a bite with another tug is read as usual.
        var identical = rod.Cast is { IdenticalFish: var ic and not 0 } && s.RankOf(ic) is var r and >= 0 && TugFits(s.Targets[r].Tug, rod.Tug) ? ic : 0u;
        var read = identical != 0 ? new OceanBiteRead(identical, OceanBiteRefusal.None, [identical]) : Read(rod);
        var rank = s.RankOf(read.Fish);
        var where = $"bite {rod.Tug} at {rod.SinceCast:0.0} s on bait {s.Bait}";

        // Without Double Hook (Patience II on), or under Patience anyway (multi-hooks fail then): the hookset of the fish it can be (F5).
        if (!learned.Contains(FishingIds.DoubleHook) || rod.Has(FishingIds.AnglersFortune))
        {
            var hookset = HooksetOf(read, rod.Tug, rod.Intuition);
            var id = CatchDecider.HooksetFor(hookset, rod);
            Trace($"{where}: {(read.Fish != 0 ? $"fish {read.Fish}" : Refusal(read))}, hookset {hookset} -> {id}");
            return new RodMove(RodMoveKind.Hook, id, read.Fish);
        }

        var prizeUp = rod.Has(FishingIds.PrizeCatchStatus);
        var target = rank >= 0 ? s.Targets[rank] : null;
        // The Ruby method: Prize Catch is kept for a target; another bite is let go while a new cast can still go out.
        if (s.Mode == OceanScoreMode.Prize && prizeUp && target is not { Prize: true } && left > PrizeCatchSeconds)
        {
            Trace($"{where}: {(target != null ? $"backup {target.ItemId} not worth Prize Catch" : Refusal(read))} -> Rest, Prize Catch kept");
            return RodMove.RestBite();
        }
        if (target == null)
        {
            Trace($"{where}: {Refusal(read)} -> Hook");
            return new RodMove(RodMoveKind.Hook, FishingIds.Hook, read.Fish);
        }

        var reach = Reach(rod);
        // The Indigo combo: Double Hook the first target when the whole DH-IC-PC-TH can be paid for (F4).
        if (s.Mode == OceanScoreMode.Combo && rank == 0 && identical == 0 && !prizeUp && ComboLearned && reach >= ComboGp
            && rod.Gp >= FishingIds.DoubleHookGp && rod.Ready(FishingIds.DoubleHook) && left >= ComboSeconds)
        {
            Trace($"{where}: target {target.ItemId} -> Double Hook, combo starts (gp {rod.Gp}, reach {reach}, left {left:0})");
            return new RodMove(RodMoveKind.Hook, FishingIds.DoubleHook, target.ItemId);
        }
        var reserve = rank == 0 || identical != 0 || prizeUp && target.Prize || !MethodLearned(s.Mode) ? 0 : Reserve(s.Mode, left);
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
        var candidates = score!.Pool.Where(f => read.Candidates.Contains(f.ItemId)).ToList();
        if (candidates.Count == 0) candidates = score.Pool.Where(f => f.Tug == tug && (intuition || !f.NeedsConditions)).ToList();
        var byTug = candidates.GroupBy(f => f.HookSet).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault();
        return byTug?.Key ?? (tug == Tug.Weak ? HookSet.Precise : HookSet.Powerful);
    }

    /// <summary>Identical Cast after the first target, then Prize Catch (Indigo); Prize Catch before a cast (Ruby). Only if the cast still goes out in the current.</summary>
    private RodMove? BeforeCast(RodSnapshot rod, double left)
    {
        var s = score!;
        if (!learned.Contains(FishingIds.DoubleHook) || s.Targets.Count == 0 || rod.Has(FishingIds.AnglersFortune)) return null;
        var reach = Reach(rod);
        var prizeFits = learned.Contains(FishingIds.TripleHook) && !rod.Has(FishingIds.PrizeCatchStatus) && rod.Gp >= FishingIds.PrizeCatchGp && rod.Ready(FishingIds.PrizeCatch)
            && reach - FishingIds.PrizeCatchGp >= FishingIds.TripleHookGp && left >= PrizeCatchSeconds;
        if (s.Mode == OceanScoreMode.Combo)
        {
            if (rod.Has(FishingIds.IdenticalCastStatus))
            {
                if (!prizeFits) return null;
                Trace($"combo: Prize Catch (gp {rod.Gp}, reach {reach}, left {left:0})");
                return RodMove.Use(FishingIds.PrizeCatch);
            }
            var first = s.Targets[0].ItemId;
            if (rod.JustCaught && rod.LastCatch == first && rod.CanIdenticalCast && rod.Ready(FishingIds.IdenticalCast)
                && rod.Gp >= FishingIds.IdenticalCastGp && reach >= FishingIds.IdenticalCastGp + FishingIds.DoubleHookGp && left >= IdenticalCastSeconds)
            {
                Trace($"combo: Identical Cast on {first} (gp {rod.Gp}, reach {reach}, left {left:0})");
                return RodMove.Use(FishingIds.IdenticalCast, first);
            }
            return null;
        }
        if (s.Mode == OceanScoreMode.Prize && prizeFits)
        {
            Trace($"prize: Prize Catch for {s.Targets[0].ItemId} (gp {rod.Gp}, reach {reach}, left {left:0})");
            return RodMove.Use(FishingIds.PrizeCatch);
        }
        return null;
    }

    /// <summary>The mode's method can run: the combo's four actions, or Prize Catch with Triple Hook.</summary>
    private bool MethodLearned(OceanScoreMode mode) => mode switch
    {
        OceanScoreMode.Combo => ComboLearned,
        OceanScoreMode.Prize => learned.Contains(FishingIds.PrizeCatch) && learned.Contains(FishingIds.TripleHook),
        _ => false,
    };

    private void Trace(string line) => trace?.Invoke(line);
}
