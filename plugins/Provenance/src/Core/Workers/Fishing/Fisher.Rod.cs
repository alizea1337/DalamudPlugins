using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Fishing;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Run;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers.Fishing;

// Rod fishing: the bait (own bait, else Versatile Lure; bought mid-run when out), the place to stand
// (recorded stands, the player's learned ones first), getting there and onto it (land, walk the last bit,
// a height check), facing the water, checking that a cast works (a step forward up to three times, then the
// next stand), the angler's session and what it ends with (wary: another stand 10+ yalms away; amiss:
// another fishing hole, or leave the area and come back). Follows GatherBuddy Reborn's fishing approach
// (AutoGather.cs DoFishMovement, FishRecorder; Apache-2.0).
internal sealed unsafe partial class Fisher
{
    /// <summary>What to cast with, what to buy first, or why there's no bait for this fish.</summary>
    /// <param name="Restock">Bait to buy more of at a scrip exchange first (the run does that); 0 when none.</param>
    private sealed record BaitPlan(uint Use, List<Purchase> Buy, string? Problem, uint Restock = 0);

    // The place to stand.
    private Vector3 standPos;
    private float standFacing;
    /// <summary>The recorded stand in use (spot, rounded X and Z), kept when a step forward moves <see cref="standPos"/>.</summary>
    private (uint Spot, int X, int Z)? standKey;
    private readonly HashSet<(uint Spot, int X, int Z)> failedStands = new();
    private int standWalks, landPresses, faceTries, jiggles;
    private WorkerLanding landing;
    private DateTime lastJiggle;
    private DateTime nextCheck;
    /// <summary>The trip under way goes straight to the stand (<see cref="StandTrips.Straight"/>).</summary>
    private bool straightTrip;
    /// <summary>The hole a straight trip couldn't reach: its stands get ordinary trips from then on.</summary>
    private uint ordinaryHole;
    private bool standLearned;
    /// <summary>Asked the angler to stop after this catch for a fish whose window needs the fisher now.</summary>
    private bool switching;
    /// <summary>Times in a row the fisher left the area after the fish sensed something amiss (a catch resets it).</summary>
    private int amissLeaves;
    /// <summary>Sessions in a row for one fish that ended for want of the same bait while the bags held it.</summary>
    private (uint Fish, uint Bait, int Times) noBaitStreak;
    private Teleporter.Destination? leaveTo;
    private DateTime lingerUntil;
    private List<Purchase> buying = new();
    /// <summary>Bait that can't be bought this run, with why: not tried again.</summary>
    private readonly Dictionary<uint, string> unbuyable = new();
    /// <summary>Failed trips per bait this run (a fight, a stuck path or an NPC that didn't answer can pass).</summary>
    private readonly Dictionary<uint, int> buyFails = new();
    /// <summary>Failed trips after which a bait counts as unbuyable for the run (at once when the gil is short).</summary>
    private const int BuyTries = 2;
    /// <summary>The wait before trying a failed bait trip again.</summary>
    private static readonly TimeSpan BuyRetryAfter = TimeSpan.FromSeconds(30);
    private readonly HashSet<uint> lureNoted = new();

    private void ResetRod()
    {
        LimitStandTravel(false);
        ordinaryHole = 0;
        failedStands.Clear();
        unbuyable.Clear();
        buyFails.Clear();
        shopper.ForgetTurnedAway();
        lureNoted.Clear();
        standKey = null;
        amissLeaves = 0;
        noBaitStreak = default;
        switching = false;
        standLearned = false;
        leaveTo = null;
        buying = new List<Purchase>();
    }

    private static (uint Spot, int X, int Z) Key(uint spotId, Vector3 p) => (spotId, (int)MathF.Round(p.X), (int)MathF.Round(p.Z));

    // ------------------------------------------------------------------ bait

    /// <summary>
    /// The bait for a fish: its own (a mooched fish's chain starts with it) when in the main bags; else bought
    /// from a gil vendor when buying is on; else Versatile Lure when that fallback is on (in the bags, or
    /// bought). The fish caught first for Fisher's Intuition need their bait too. <paramref name="catches"/>
    /// sizes the purchase.
    /// </summary>
    private BaitPlan PlanBait(FishInfo f, int catches, Func<uint, bool>? canRestock = null)
    {
        canRestock ??= restockable;
        var s = Settings;
        var buy = new List<Purchase>();
        uint restock = 0;
        bool Available(uint id) => GameState.BagCount(id) > 0 || restock == id || buy.Any(b => b.ItemId == id);
        VendorOffer? Shop(uint id) => DutyGround == null && s.BuyBait && !unbuyable.ContainsKey(id) ? baitShop.Offer(id) : null;

        var target = Need(f, catches);
        if (target.Supply == BaitSupply.Missing) return new BaitPlan(0, [], NoBait(f.Bait));

        foreach (var (id, count) in f.Predators)
        {
            if (Data.Fish(id) is not { Spear: false, Bait: not 0 } p) continue;
            if (Need(p, Math.Max(1, count) * Math.Max(1, catches)).Supply == BaitSupply.Missing)
                return new BaitPlan(0, [], L($"{NoBait(p.Bait)} (for {Name(id)}, caught first for Fisher's Intuition)"));
        }
        return new BaitPlan(target.Item, buy, null, restock);

        (uint Item, BaitSupply Supply) Need(FishInfo fish, int number)
        {
            var choice = BaitChoice.Find(fish.Bait, CanSubstituteBait ? FishAccess.VersatileLure : 0,
                Available, b => Shop(b) != null, b => DutyGround == null && s.BuyBait && canRestock(b));
            if (choice.Supply == BaitSupply.Vendor && Shop(choice.Item) is { } offer)
                buy.Add(new Purchase(choice.Item, SpotChoice.BaitToBuy(fish, number, s.SpareBait), offer));
            if (choice.Supply == BaitSupply.Exchange && restock == 0) restock = choice.Item;
            return choice;
        }
    }

    private string NoBait(uint baitId)
    {
        var name = baitId == 0 ? L("bait") : Name(baitId);
        if (DutyGround != null) return L($"bring {name} to the fishing ground");
        var why = unbuyable.TryGetValue(baitId, out var failed) ? L($"no {name} in your bags, and buying it failed ({failed.TrimEnd('.')})")
            : !Settings.BuyBait ? L($"no {name} in your bags, and buying bait is off in Settings")
            : core.Config.Buying.VendorMaxPrice > 0 ? L($"no {name} in your bags, and no vendor you can reach sells it for gil under your price cap") : L($"no {name} in your bags, and no vendor you can reach sells it for gil");
        return CanSubstituteBait && baitId != FishAccess.VersatileLure ? L($"{why}; no Versatile Lure either") : why;
    }

    private void BaitStep()
    {
        if (current is not { } t || fish == null || left(t) <= 0) { Go(Step.Choose); return; }
        var plan = PlanBait(fish, Math.Max(1, left(t)));
        if (plan.Problem != null)
        {
            NoteUnreachable(t.ItemId, plan.Problem);
            ranked = null;
            Go(Step.Choose);
            return;
        }
        if (plan.Restock != 0)
        {
            // The run sees this and goes to the exchange (earning the scrips first when short); fishing starts again after.
            RestockBait = plan.Restock;
            log(L($"Out of {Name(plan.Restock)}; it's sold for scrips, so the run goes and buys more."), false);
            Status = L($"Out of {Name(plan.Restock)}; buying more at a scrip exchange");
            Go(Step.Restock);
            return;
        }
        if (plan.Buy.Count > 0)
        {
            // In a fight the trip would fail (no teleport, no talking to the vendor): buy after it.
            if (Services.Condition[ConditionFlag.InCombat])
            {
                Status = L("In combat; buying bait after the fight");
                Wait(1);
                return;
            }
            // The rod is in (Choose and every signal reel in first): off to the vendor, then back.
            buying = plan.Buy;
            log(L($"Buying bait: {string.Join(", ", plan.Buy.Select(p => L($"{p.Amount}× {Name(p.ItemId)} from {p.Offer.NpcName}")))}."), false);
            shopper.Begin(plan.Buy);
            Go(Step.Shop);
            return;
        }
        bait = plan.Use;
        if (bait == FishAccess.VersatileLure && fish.Bait != bait && lureNoted.Add(fish.ItemId))
            log(L($"Fishing for {Name(fish.ItemId)} with Versatile Lure: there's no {Name(fish.Bait)} to be had."), false);
        Go(Step.Stand);
    }

    private void ShopTick()
    {
        if (!Settings.BuyBait)
        {
            if (!shopper.MustLeaveFirst)
            {
                shopper.Cancel();
                if (pausing) PauseOnceIn();
                else Go(Step.Choose);
                return;
            }
            // A purchase already sent still arrives, and the shop's windows are left.
            shopper.RequestPause(beforeNextPurchase: true);
        }
        shopper.Tick();
        Status = shopper.Status;
        if (shopper.Failure is { } why)
        {
            // It may still arrive, or a window is in the way: buying again would pay twice, or fail the same way.
            if (shopper.NeedsReview) { Fail(why, review: true); return; }
            // A trip that failed for a passing reason (a fight, a stuck path, an NPC that didn't answer) is tried
            // again after a while. A bait that keeps failing, or that the gil left can't pay for, isn't tried again
            // this run: the next choice falls back to Versatile Lure or says why it can't.
            var missing = buying.Where(p => GameState.BagCount(p.ItemId) == 0).ToList();
            foreach (var p in missing)
            {
                var fails = buyFails[p.ItemId] = buyFails.GetValueOrDefault(p.ItemId) + 1;
                if (fails >= BuyTries || !CanAfford(p.Offer)) unbuyable.TryAdd(p.ItemId, why);
            }
            var retry = missing.Any(p => !unbuyable.ContainsKey(p.ItemId));
            log(retry ? L($"Couldn't buy bait: {why.TrimEnd('.')}. Trying again in {BuyRetryAfter.TotalSeconds:0} seconds.") : L($"Couldn't buy bait: {why}"), true);
            ranked = null;
            baitShop.Clear(); // the vendor remembered may have turned the shopper away
            if (pausing) { PauseOnceIn(); return; }
            if (retry) Status = L($"Couldn't buy bait; trying again in {BuyRetryAfter.TotalSeconds:0} seconds");
            Go(Step.Choose, retry ? BuyRetryAfter.TotalSeconds : 1);
            return;
        }
        if (!shopper.Finished && !shopper.IsPaused) return;
        ranked = null;
        baitShop.Clear();
        if (pausing) { PauseOnceIn(); return; }
        if (!shopper.Finished) return; // paused, then resumed: carries on
        foreach (var p in buying) buyFails.Remove(p.ItemId);
        Go(Step.Choose, 0.5);
    }

    /// <summary>The gil in the bags (within the run's gil limit) pays for at least one of the offer.</summary>
    private bool CanAfford(VendorOffer offer)
    {
        long gil = GameState.BagCount(1);
        if (gilBudget() is { } budget) gil = Math.Min(gil, budget);
        return gil >= Math.Max(1, offer.Price);
    }

    // ------------------------------------------------------------------ the place to stand

    private bool CanReuseStand(uint spotId)
        => standKey is { } key && key.Spot == spotId && !failedStands.Contains(key);

    /// <summary>Picks a place to stand at the spot (the one in use when it still works) and travels there.</summary>
    private void StartStand(IGameObject me)
    {
        if (spot is not { } s || fish == null) { Go(Step.Choose); return; }
        if (SharedTrip)
        {
            // Gear, bait, a failed stand or a wary relocation can all change the cheaper choice.
            if (GameState.BagCount(bait) <= 0) { Go(Step.Bait); return; }
            var pick = Ranked(fresh: true, departing: true).FirstOrDefault();
            if (pick == null || pick.Target.ItemId != current?.ItemId) { Go(Step.Choose); return; }
            SetTarget(pick, keepBait: true);
            s = pick.Spot;
        }
        if (CanReuseStand(s.Id)) { TravelToStand(s); return; }
        var stands = Data.StandsFor(s.Id);
        var positions = stands.Select(x => new Vector3(x.X, x.Y, x.Z)).ToList();
        // In the zone: the nearest stand. From elsewhere: the one nearest the aetheryte the teleport lands at
        // (an aetheryte known only from the map has no height: count it at the stands' height).
        Vector3? from = Services.ClientState.TerritoryType == s.TerritoryId ? me.Position
            : positions.Count > 0 && Teleporter.NearestTo(s.TerritoryId, positions[0]) is { } d && Teleporter.Position(d.AetheryteId) is { } a
                ? new Vector3(a.X, positions[0].Y, a.Z) : null;
        var i = SpotStands.First(positions, from, j => failedStands.Contains(Key(s.Id, positions[j])));
        if (i < 0)
        {
            // Every stand failed: give them another chance later and leave the spot alone for a while.
            failedStands.RemoveWhere(x => x.Spot == s.Id);
            var broken = Rest(s, L("no place to stand there worked"), broken: true);
            log(L($"No place to stand at {SpotLabel(s)} worked; {AfterRest(broken)}."), true);
            Go(Step.Choose);
            return;
        }
        UseStand(s, stands[i]);
        TravelToStand(s);
    }

    private void UseStand(FishingSpotInfo s, (float X, float Y, float Z, float Facing) stand)
    {
        standPos = new Vector3(stand.X, stand.Y, stand.Z);
        standFacing = stand.Facing;
        standKey = Key(s.Id, standPos);
    }

    private void LimitStandTravel(bool straight)
    {
        straightTrip = straight;
        travel.AllowInZoneTeleport = !straight;
        travel.NoPaidLinks = straight;
    }

    private void TravelToStand(FishingSpotInfo s)
    {
        standWalks = faceTries = jiggles = 0;
        landing = default;
        lastJiggle = default;
        var target = standPos;
        LimitStandTravel(StandTrips.Straight(SharedTrip, s.TerritoryId == Services.ClientState.TerritoryType, ordinaryHole == s.Id));
        // The exact point: the stand's height decides between a pier and the beach under it.
        travel.GoTo(SpotName(s), s.TerritoryId, Xz(target), SpotStands.StandRange, () => target,
            useAethernet: !straightTrip);
        nextCheck = DateTime.UtcNow.AddSeconds(5);
        Go(Step.Travel);
    }

    private void TravelTick(IGameObject me)
    {
        travel.Tick();
        Status = travel.Status;
        if (travel.Current == Travel.State.Failed)
        {
            if (travel.TicketFailure is { } ticket) { Fail(ticket); return; }
            var why = travel.Failure ?? L("the way there failed");
            var sameZone = Services.ClientState.TerritoryType == spot!.TerritoryId;
            if (!sameZone && straightTrip)
            {
                // It set off inside the zone and ran out of it over a zone line: choose again from here, the hole isn't to blame.
                log(L($"Couldn't get to {SpotLabel(spot)}: {why} Choosing again."), false);
                travel.Cancel();
                Navigator.Stop();
                standKey = null;
                Go(Step.Choose);
                return;
            }
            if (!sameZone)
            {
                // Not even in the zone (the teleport failed): another stand won't help.
                var broken = Rest(spot, L("couldn't get there"), broken: true);
                log(L($"Couldn't get to {SpotLabel(spot)}: {why.TrimEnd('.')}; {AfterRest(broken)}."), true);
                Go(Step.Choose, 2);
                return;
            }
            if (StandTrips.TryOrdinary(straightTrip, sameZone))
            {
                log(L($"No direct way to {SpotName(spot)}: {why.TrimEnd('.')}. Trying again, teleports and ferries allowed."), false);
                ordinaryHole = spot.Id;
                travel.Cancel();
                Navigator.Stop();
                TravelToStand(spot);
                return;
            }
            StandFailed(L($"Couldn't get to the place to stand at {SpotName(spot)}: {why}"));
            return;
        }
        if (travel.Current != Travel.State.Arrived)
        {
            if (DateTime.UtcNow >= nextCheck)
            {
                nextCheck = DateTime.UtcNow.AddSeconds(5);
                // The window closed on the way, or another fish's window needs the fisher first.
                if (!StillWorkable() || MoreUrgent() != null)
                {
                    travel.Cancel();
                    Navigator.Stop();
                    Go(Step.Choose);
                }
            }
            return;
        }
        landing = default;
        standWalks = 0;
        Go(Step.Land);
    }

    /// <summary>This stand doesn't work (no way there, no landing, no cast): note it and take the next one.</summary>
    private void StandFailed(string why)
    {
        travel.Cancel();
        Navigator.Stop();
        if (standKey is { } k) failedStands.Add(k);
        standKey = null;
        log(L($"{why.TrimEnd('.')}. Trying another place to stand."), false);
        Settle(Step.Stand, 0.5);
    }

    /// <summary>On the mount: land and get off. On foot: walk onto the stand itself (a landing can slide off it).</summary>
    private void LandTick(IGameObject me)
    {
        var c = Services.Condition;
        if (c[ConditionFlag.InFlight] || c[ConditionFlag.Mounted]) { Land(); return; }
        var inWater = c[ConditionFlag.Swimming] || c[ConditionFlag.Diving];
        if (!SpotStands.At(me.Position, standPos, inWater))
        {
            if (Navigator.Busy) { Status = L("Walking onto the place to stand"); return; }
            Navigator.Stop();
            if (standWalks > 0 && Navigator.Failure is { Retryable: false } navWhy) { StandFailed(L($"Couldn't step onto the place to stand at {SpotName(spot!)}: {navWhy.Text.TrimEnd('.')}")); return; }
            if (++standWalks > 3)
            {
                StandFailed(inWater ? L($"The place to stand at {SpotName(spot!)} is in the water")
                    : L($"Couldn't step onto the place to stand at {SpotName(spot!)}"));
                return;
            }
            Status = L("Walking onto the place to stand");
            if (inWater) Navigator.MoveCloseTo(standPos, c[ConditionFlag.Diving], 0.5f, mayMount: false);
            else Navigator.MoveTo(standPos, false, mayMount: false);
            Wait(0.5);
            return;
        }
        Navigator.Stop();
        faceTries = 0;
        Go(Step.Face);
    }

    /// <summary>After a refused landing, use the same stand the character will cast from.</summary>
    private void Land()
    {
        if (Navigator.Busy) { Status = L("Flying down to the ground"); return; }
        var inFlight = Services.Condition[ConditionFlag.InFlight];
        var alternate = landing.CanTryFloor(inFlight, Navigator.Failure)
            ? Navigator.OpenGroundNear(standPos) : null;
        switch (landing.Next(inFlight, floorAvailable: alternate.HasValue))
        {
            case LandingStep.Press:
                Status = inFlight ? L("Landing") : L("Dismounting");
                var am = ActionManager.Instance();
                if (am != null) am->UseAction(ActionType.GeneralAction, LandOrDismount);
                Wait(1.2);
                return;
            case LandingStep.RouteToStand:
                DebugLog.Write("fish", "landing fallback: routing to the fishing stand");
                Status = L("Flying down to the ground");
                Navigator.MoveTo(standPos, true, mayMount: false);
                Wait(0.5);
                return;
            case LandingStep.RouteToFloor:
                DebugLog.Write("fish", "landing fallback: trying open ground joined to the stand");
                Status = L("Flying down to the ground");
                Navigator.MoveCloseTo(alternate!.Value, true, 1f, mayMount: false, exactLanding: true);
                Wait(0.5);
                return;
            case LandingStep.Fail:
                StandFailed(inFlight ? L($"Couldn't land at {SpotName(spot!)}")
                    : L($"Couldn't get off the mount at {SpotName(spot!)}"));
                return;
        }
    }

    /// <summary>Turns to the facing the stand was cast with (client side, as GBR does), then lets it settle a second.</summary>
    private void FaceTick(IGameObject me)
    {
        if (SpotStands.Faces(me.Rotation, standFacing) || ++faceTries > 5)
        {
            if (faceTries > 5) Services.Log.Debug("Fisher: facing stayed at {Rotation} instead of {Facing}", me.Rotation, standFacing);
            Status = L("Checking the cast");
            Go(Step.CastCheck, 1.0);
            return;
        }
        Status = L("Facing the water");
        ((GameObjectStruct*)me.Address)->SetRotation(standFacing);
        Wait(0.2);
    }

    /// <summary>
    /// The cast works from here: fish. Otherwise step a yalm forward (onto the mesh) and check again, three
    /// times five seconds apart, then take the next stand (GBR's jiggle).
    /// </summary>
    private void CastCheckTick(IGameObject me)
    {
        if (current is not { } t || left(t) <= 0) { Go(Step.Choose); return; }
        var c = Services.Condition;
        if (c[ConditionFlag.InCombat]) { Status = L("In combat; fishing after the fight"); Wait(1); return; }
        if (c[ConditionFlag.InFlight] || c[ConditionFlag.Mounted]) { landing = default; Go(Step.Land); return; }
        if (GameState.CurrentJob != FishAccess.Fisher) { Go(Step.Gear); return; }
        if (SetCollect(t.ItemId)) return;
        if (GameState.BagCount(bait) <= 0) { Go(Step.Bait); return; }
        if (Angler.CanCastHere())
        {
            StartSession();
            return;
        }
        if (jiggles >= 3) { StandFailed(L($"The line can't be cast from this place at {SpotName(spot!)}")); return; }
        var since = DateTime.UtcNow - lastJiggle;
        if (since < TimeSpan.FromSeconds(5))
        {
            Status = L("Can't cast here; trying a step forward");
            Wait(5 - since.TotalSeconds);
            return;
        }
        jiggles++;
        lastJiggle = DateTime.UtcNow;
        // No mesh a yalm ahead counts as a try too.
        if (Navigator.NearestPoint(SpotStands.Ahead(me.Position, me.Rotation), 0.5f, 1f) is not { } ahead) { Wait(0.5); return; }
        standPos = ahead;
        Status = L("Stepping forward to cast");
        Navigator.MoveTo(ahead, false, mayMount: false);
        Go(Step.Jiggle, 0.3);
    }

    private void JiggleTick()
    {
        if (Navigator.Busy) return;
        Navigator.Stop();
        faceTries = 0;
        Go(Step.Face);
    }

    // ------------------------------------------------------------------ the session

    private void StartSession()
    {
        var t = current!.Value;
        var s = spot!;
        CountSession();
        WatchPlainCatches(t.ItemId);
        angler.Begin(new AnglerJob(fish!, s, WeatherAt(s), bait, Data.Fish, () => left(t), Settings.UseBuffs, Settings.UseCordials)
        {
            // The fish living here let the angler tell a missing predator apart and hook a tug only the target has.
            SpotFish = Data.FishAt(s.Id),
            Strategy = rodCompanions?.At(fish!, s.Id, bait),
            // A predator whose own bait isn't in the bags may be fished with Versatile Lure only when the setting allows it.
            FallbackBait = CanSubstituteBait ? FishAccess.VersatileLure : 0,
            Ownership = ProtectManualGear ? gear : null,
            MinimumCollectability = MinimumAt(s),
            // Turned on above for a fish wanted as a collectable: the angler keeps it on.
            KeepCollect = collect(t.ItemId),
        });
        sessionCounted = false;
        // Fishing with its own bait: learn how much of it a catch really takes (see LearnBait).
        sessionStart = bait != 0 && fish!.Bait == bait ? (fish.ItemId, bait, GameState.BagCount(bait), caught.GetValueOrDefault(fish.ItemId)) : null;
        standLearned = false;
        switching = false;
        nextCheck = DateTime.UtcNow.AddSeconds(3);
        Status = L($"Fishing for {Name(t.ItemId)}");
        Go(Step.Fish);
    }

    /// <summary>Every frame while the angler fishes; once its session ends (the rod is in), acts on why it ended.</summary>
    private void FishTick(IGameObject me)
    {
        if (angler.Failure is { } failure)
        {
            if (angler.UnknownQuestion) Fail(failure, review: true);
            // The rod doesn't work at all: what is caught with a gig still can be.
            else GiveUp(angler.FishOnly ? [current!.Value.ItemId] : targets.Select(t => t.ItemId).Where(id => Data.Fish(id) is not { Spear: true }), failure);
            return;
        }
        if (angler.Active)
        {
            if (angler.Status.Length > 0) Status = angler.Status;
            // The cast worked from here: remember the stand (this PC only).
            if (!standLearned && angler.Casts > 0) LearnStand(me);
            if (!pausing && !switching && DateTime.UtcNow >= nextCheck)
            {
                nextCheck = DateTime.UtcNow.AddSeconds(3);
                if (MoreUrgent() is { } why)
                {
                    switching = true;
                    log(why, false);
                    angler.RequestStop();
                }
            }
            return;
        }
        var signal = angler.Signal;
        if (signal == AnglerSignal.None)
        {
            // Not started yet; a session that never starts is something a retry won't fix.
            if (DateTime.UtcNow - stepSince > TimeSpan.FromSeconds(5)) Fail(L("The fishing didn't start; cast once by hand, then start again."));
            return;
        }
        CountSession();
        switching = false;
        if (signal != AnglerSignal.NoBait) noBaitStreak = default;
        if (pausing) { PauseOnceIn(); return; }
        switch (signal)
        {
            case AnglerSignal.Wary:
                Wary();
                return;
            case AnglerSignal.Amiss:
                Amiss();
                return;
            case AnglerSignal.NoBait:
                // The bait that ran out can be a predator's (caught first for Fisher's Intuition), not the target's.
                var missing = angler.MissingBait != 0 ? angler.MissingBait : bait;
                // The game says there's no bait while the bags hold it (it can't be selected): retrying won't help.
                var target = current!.Value.ItemId;
                if (GameState.BagCount(missing) > 0)
                {
                    noBaitStreak = (target, missing, noBaitStreak.Fish == target && noBaitStreak.Bait == missing ? noBaitStreak.Times + 1 : 1);
                }
                if (noBaitStreak.Times >= 3)
                {
                    GiveUp([target], L($"The game keeps saying there's no bait, though {Name(missing)} is in your bags. Select it once by hand, then start again."));
                    return;
                }
                // Reel in, then buy more (or fall back to Versatile Lure), then come back.
                Settle(Step.Bait);
                return;
            case AnglerSignal.CantCast:
                StandFailed(L($"The line can't be cast from this place at {SpotName(spot!)}"));
                return;
            default:
                // Done, the window closed, or stopped for another fish: choose again.
                Settle(Step.Choose);
                return;
        }
    }

    private void LearnStand(IGameObject me)
    {
        standLearned = true;
        if (Data.LearnStand(spot!.Id, me.Position, me.Rotation)) Data.SaveLearnedStands();
    }

    /// <summary>
    /// "The fish have become wary": cast from a stand at least 10 yalms away (the nearest such; the farthest
    /// when none is that far). With no other stand that works, the hole is treated as amiss (they won't bite here).
    /// </summary>
    private void Wary()
    {
        var s = spot!;
        var stands = Data.StandsFor(s.Id);
        var positions = stands.Select(x => new Vector3(x.X, x.Y, x.Z)).ToList();
        var i = SpotStands.Relocate(positions, standPos, j => failedStands.Contains(Key(s.Id, positions[j])));
        jiggles = faceTries = 0;
        lastJiggle = default;
        if (i < 0)
        {
            log(L($"The fish at {SpotName(s)} turned wary, and there's no other place to stand there."), false);
            Amiss();
            return;
        }
        log(L($"The fish turned wary; moving to another place to stand {Vector3.Distance(positions[i], standPos):0} yalms away."), false);
        UseStand(s, stands[i]);
        Settle(Step.Stand);
    }

    /// <summary>
    /// "The fish sense something amiss": try another fishing hole for this fish that works now (this one is left
    /// alone for a while); with none, leave the area for a moment and come back (twice in a row at most, then
    /// this hole rests too).
    /// </summary>
    private void Amiss()
    {
        var s = spot!;
        var t = current!.Value;
        var now = GameState.ScheduleNow;
        var here = Services.ClientState.TerritoryType;
        var lead = Lead(fish!);
        var other = Places(t.ItemId).Spots.Any(p => p.Spot.Id != s.Id && SpotChoice.Workable(Candidate(t.ItemId, fish!, p, now, here), lead));
        if (other || amissLeaves >= 2 || DutyGround != null)
        {
            Rest(s, L("the fish sensed something amiss"));
            log(other
                ? L($"The fish at {SpotLabel(s)} sense something amiss; trying another fishing hole.")
                : L($"The fish at {SpotLabel(s)} keep sensing something amiss; trying it again in {RestFor.TotalMinutes:0} minutes."), false);
            Settle(Step.Choose);
            return;
        }
        amissLeaves++;
        leaveTo = null;
        log(L($"The fish at {SpotLabel(s)} sense something amiss; leaving the area for a moment."), false);
        Settle(Step.Leave);
    }

    /// <summary>Teleports to another area (the cheapest aetheryte elsewhere), then lingers there a moment.</summary>
    private void LeaveTick()
    {
        if (leaveTo == null)
        {
            var here = Services.ClientState.TerritoryType;
            leaveTo = Teleporter.Unlocked().Where(d => d.TerritoryId != here && d.Estate == null).OrderBy(d => d.GilCost).FirstOrDefault();
            if (leaveTo == null)
            {
                // Nowhere to go: give the fish a longer moment right here instead (GBR pauses 30 seconds).
                lingerUntil = DateTime.UtcNow.AddSeconds(30);
                Go(Step.Linger);
                return;
            }
            var at = Teleporter.Position(leaveTo.AetheryteId) ?? Vector3.Zero;
            LimitStandTravel(false);
            travel.GoTo(leaveTo.Name, leaveTo.TerritoryId, Xz(at), 1000f, null);
        }
        travel.Tick();
        Status = travel.Status;
        if (travel.TicketFailure is { } ticket) { Fail(ticket); return; }
        var arrived = Services.ClientState.TerritoryType == leaveTo.TerritoryId && travel.Current is not (Travel.State.Teleporting or Travel.State.Arriving);
        if (!arrived && travel.Current != Travel.State.Failed) return;
        if (!arrived) log(L($"Couldn't leave the area ({travel.Failure?.TrimEnd('.')}); waiting here a moment instead."), false);
        travel.Cancel();
        leaveTo = null;
        lingerUntil = DateTime.UtcNow.AddSeconds(arrived ? 10 : 30);
        Go(Step.Linger);
    }

    private void LingerTick()
    {
        var wait = lingerUntil - DateTime.UtcNow;
        if (wait > TimeSpan.Zero)
        {
            Status = L($"Letting the fish settle ({Math.Ceiling(wait.TotalSeconds):0} s)");
            Wait(1);
            return;
        }
        Go(Step.Choose);
    }
}
