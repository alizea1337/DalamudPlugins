using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Workers.Combat;
using Provenance.Core.Logic.Combat;
using Provenance.Core.Logic.Nav.Links;
using Step = Provenance.Core.Logic.Combat.HuntStep;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>A monster drop to farm: how many, where monsters that drop it spawn, and how often those places are searched.</summary>
internal sealed record HuntOrder(uint ItemId, HuntGoal Goal, IReadOnlyList<MobSpot> Spots, int Rounds = HuntSpots.Rounds);

/// <summary>
/// Farms monster drops with the chosen combat job: its best gearset, the chocobo if wanted, travel to
/// a spawn area, then one monster at a time — never one someone else is fighting, but always whatever
/// attacks us — with the job's basic combo, a heal or defensive action on low health, until the bags
/// hold enough. Knock-outs are handled by the run (it raises and calls this again). Framework thread.
/// </summary>
internal sealed unsafe class Hunter
{
    private enum FailureKind { Ordinary, CalmTimeout, CannotDefend, Ticket, Steering }
    private FailureKind failureKind;

    private static readonly TimeSpan SearchFor = TimeSpan.FromSeconds(25);
    /// <summary>After the last fight: out of combat this long before the run changes jobs (at most a minute).</summary>
    private readonly CombatCalm calm = new(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60));

    private readonly CoreContext core;
    private readonly Action<string, bool> log;
    // A spawn area the map has no way to is left for the next one at once (0.37.0 report: the unsticking walked to and fro).
    private readonly Travel travel = new() { GiveUpOnMapAnswer = true, AllowRecoveryTeleport = false };
    private readonly HuntRouteFailures failedRoutes = new();
    private readonly Queue<HuntOrder> orders = new();
    private readonly HashSet<ulong> givenUp = new();
    private readonly Func<uint, int> count;
    // The Hunting Log also checks the live enemy's level, zone and FATE before pulling it.
    private readonly Func<IBattleNpc, HuntEnemy>? logEnemy;
    private HuntAttempts companion = new(), dismount = new();
    /// <summary>In combat on another job: no gearset change until that's over, for as long as one fight may take.</summary>
    private readonly HuntHold gearHold = new(HuntEngagement.Limit);
    private HuntRest rest = new();
    private readonly HuntEngagement engagement = new();
    private bool struck;
    private Step step = Step.Idle;
    private uint classJob;
    private BasicCombo.Kit? kit;
    /// <summary>Which spawn area of the current order is next, and on which ground.</summary>
    private HuntSpots spots = new(1);
    private DateTime stepSince;
    private DateTime waitUntil;
    private DateTime nextMove;
    /// <summary>Walking closer because the target was out of sight or range from where the character stood.</summary>
    private bool closingIn;
    /// <summary>Actions refused in a row for where the character stands (<see cref="ComboChain.OnRefusal"/>).</summary>
    private int refusedHere;
    /// <summary>This approach mounts up (<see cref="ComboChain.MountToHunt"/>), and how long it may take (<see cref="ComboChain.ApproachLimit"/>).</summary>
    private bool mountUp;
    /// <summary>How far away the enemy was as this approach began.</summary>
    private float approachFrom;
    private TimeSpan approachFor = ComboChain.ApproachLeast;
    /// <summary>
    /// Where the mounted approach's trip was last sent. It is sent again only once the enemy has moved
    /// <see cref="MountedReaimFrom"/> from there (or the trip ended): a new goal during a take-off or landing would start it over.
    /// </summary>
    private Vector3? approachGoal;
    private const float MountedReaimFrom = 10f;
    private bool stanceSet;
    private bool pauseRequested;
    /// <summary>On the way with something attacking: the trip goes on past it for now (<see cref="HuntEngagement.RidesOn"/>).</summary>
    private bool ridingOn;
    private int kills;

    public Hunter(CoreContext core, Action<string, bool> log, Func<uint, int>? count = null,
        Func<IBattleNpc, HuntEnemy>? logEnemy = null)
    {
        this.core = core;
        this.log = log;
        this.count = count ?? GameState.BagCount;
        this.logEnemy = logEnemy;
    }

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    /// <summary>Only check for missing credit after the game has had time to publish a kill.</summary>
    public int? SettledFights => step == Step.Loot ? null : kills;
    public bool EngagedLogTarget => engagement.LogTarget;

    public void ResumeAfterStun(TimeSpan duration) => calm.ResumeAfterStun(duration);

    public void SuspendMovement()
    {
        // The navigator ticks independently. Leave the travel destination intact for the next walk.
        if (!HuntEngagement.MovingWhenStunned(step)) return;
        Navigator.Stop();
        nextMove = default;
        closingIn = false;
        refusedHere = 0;
    }

    public void ResumeAfterInterruption(DateTime start, DateTime now)
    {
        if (step == Step.Travel) travel.ResumeAfterScene(start, now);
        if (now <= start || step is Step.Idle or Step.Calm || Finished) return;
        // Every short step limit (search, respawn wait, gearset, loot) pauses too, not only the fight's.
        if (step is Step.Approach or Step.Fight) engagement.Resume(start, now);
        stepSince += now - start;
        if (waitUntil > start) waitUntil += now - start;
    }

    /// <summary>The drop the failure belongs to (its monster couldn't be found); empty when it is the whole hunt's.</summary>
    public IReadOnlyCollection<uint> FailedItems { get; private set; } = [];
    public string UnconfirmedReason => calm.UnconfirmedReason;
    public bool UnsafeToContinue => failureKind != FailureKind.Ordinary;
    public bool PostDrop => calm.Active || IsPaused && orders.Count == 0;
    public bool Finished => step is Step.NoOrders or Step.Done or Step.Failed;
    public bool IsPaused { get; private set; }

    /// <summary>
    /// A fight under way against something attacking us or our chocobo: the engaged target is one, or an attacker is about
    /// (one the hunter takes on at its next tick). A host stopping the hunter waits for this to end. Never while knocked out
    /// or between areas (no character). Framework thread.
    /// </summary>
    public bool Defending => !Finished && !IsPaused && step != Step.Idle && Services.Objects.LocalPlayer is { } me
        && engagement.UnderWay(!me.IsDead, () => AttackerAbout(me));

    /// <summary>Paused by the fight limit while the monster it left was still attacking.</summary>
    public bool PausedUnderAttack { get; private set; }

    /// <summary>A host waited for a fight that didn't end in time: the same terminal outcome as the hunter's own fight limit.</summary>
    public void GiveUpDefence()
    {
        if (!Finished) Fail(L("Could not fight off the monsters attacking you in time."), FailureKind.CannotDefend);
    }

    public void Begin(IEnumerable<HuntOrder> hunts, uint combatJob)
    {
        orders.Clear();
        foreach (var h in hunts.Where(h => h.Spots.Count > 0)) orders.Enqueue(h);
        classJob = combatJob;
        kit = BasicCombo.For(combatJob);
        Failure = null;
        FailedItems = [];
        IsPaused = false;
        PausedUnderAttack = false;
        pauseRequested = false;
        givenUp.Clear();
        kills = 0;
        calm.Reset();
        failureKind = FailureKind.Ordinary;
        companion = new();
        rest = new();
        stanceSet = false;
        LeaveTarget();
        waitUntil = default;
        spots = orders.Count > 0 ? new(Current.Spots.Count, Current.Rounds) : new(1);
        Go(HuntGoal.FirstStep(orders.Count));
        if (step == Step.NoOrders) Status = L("All monster drops in");
    }

    public void RequestPause() => pauseRequested = true;

    public void Resume()
    {
        pauseRequested = false;
        if (!IsPaused) return;
        IsPaused = PausedUnderAttack = false;
        // Paused after the last drop was in: nothing left to farm.
        if (orders.Count == 0) { calm.Begin(DateTime.UtcNow); Go(Step.Calm); return; }
        Go(Step.Gear);
    }

    public void Cancel()
    {
        if (!Finished && step != Step.Idle && !IsPaused)
        {
            travel.Cancel();
            Navigator.Stop();
        }
        step = Step.Idle;
        IsPaused = PausedUnderAttack = false;
        calm.Reset();
    }

    private HuntOrder Current => orders.Peek();
    private MobSpot Spot => Current.Spots[spots.Spot % Current.Spots.Count];
    private int Got(HuntOrder order) => count(order.ItemId) - order.Goal.Start;
    private bool Satisfied(HuntOrder order) => order.Goal.Met(count(order.ItemId));

    // Callers can observe the last drop even when a scene prevents the worker from acting.
    public bool ObserveDrops()
    {
        if (!IsPaused && orders.Count > 0 && step is not (Step.Idle or Step.Failed or Step.Calm or Step.Done))
        {
            var satisfied = orders.All(Satisfied);
            // An unloaded bag can read as empty. Only revoke a previous observation when the bags are readable.
            if (satisfied || !calm.Active || Stock.InBags() != null)
                calm.ObserveDrops(satisfied, DateTime.UtcNow);
        }
        return PostDrop;
    }

    private static CalmInterruption? BlockedObservation()
    {
        if (Services.Objects.LocalPlayer is { IsDead: true }) return CalmInterruption.Knockout;
        if (GameState.InDuty) return CalmInterruption.Duty;
        if (Services.Objects.LocalPlayer == null || Services.Condition[ConditionFlag.BetweenAreas] ||
            Services.Condition[ConditionFlag.BetweenAreas51]) return CalmInterruption.Unobserved;
        return null;
    }

    public void InterruptQuiet(CalmInterruption why = CalmInterruption.Unobserved)
    {
        calm.Interrupted(DateTime.UtcNow, why);
        if (step == Step.Done) Go(Step.Calm);
    }

    /// <summary>Checks the post-drop deadline once per frame; <paramref name="reported"/> is what the caller knows (a busy scene, a knock-out, a duty).</summary>
    public bool CheckDeadline(CalmInterruption? reported = null)
        => CheckObservedDeadline(CombatCalm.Classify(BlockedObservation(), reported));

    private bool CheckObservedDeadline(CalmInterruption? blocked)
    {
        if (UnsafeToContinue) return true;
        if (!calm.Active) return false;
        var now = DateTime.UtcNow;
        if (blocked is { } why) InterruptQuiet(why);
        else calm.Observe(Services.Condition[ConditionFlag.InCombat], now);
        if (!calm.Expired(now)) return false;
        Fail(calm.TimeoutReason, FailureKind.CalmTimeout);
        return true;
    }

    private void LeaveTarget()
    {
        engagement.Clear();
        struck = closingIn = false;
        refusedHere = 0;
    }

    private void PauseHere()
    {
        IsPaused = true;
        pauseRequested = false;
        Status = L("Paused");
    }

    private string Name(uint item) => logEnemy != null ? L("kills") : core.Plans.Catalog?.ItemName(item) ?? L($"item {item}");

    public void Tick()
    {
        if (IsPaused || step is Step.Idle or Step.NoOrders or Step.Failed) return;
        ObserveDrops();
        var blocked = BlockedObservation();
        if (CheckObservedDeadline(blocked) || blocked.HasValue) return;
        var me = Services.Objects.LocalPlayer!;

        // Even a published success can be revoked until its caller dispatches the next stage.
        if (step == Step.Done) Go(Step.Calm);
        // A job change during a trip or engagement invalidates its movement and combo as well.
        var currentJob = GameState.CurrentJob;
        if (step is (Step.Travel or Step.Search or Step.Approach or Step.Fight) && currentJob != classJob)
        {
            travel.Cancel();
            Navigator.Stop();
            LeaveTarget();
            Go(orders.Count == 0 ? Step.Calm : Step.Gear);
        }
        // The game changes no gearset in combat: the time for the change starts once that's over. Before the attacker check, which
        // waits on the wrong job.
        switch (gearHold.Check(step == Step.Gear && currentJob != classJob && Services.Condition[ConditionFlag.InCombat], DateTime.UtcNow))
        {
            case HuntWait.Waiting:
                stepSince = DateTime.UtcNow;
                Status = L("Waiting for the fight to be over");
                break;
            case HuntWait.Over: GiveUpDefence(); return;
        }
        var active = step is Step.Approach or Step.Fight;
        var target = active ? Target() : null;
        // Let Fight observe a dead mark before switching, so another attacker can't hide a kill.
        var attacker = engagement.LookForAttacker(step, logEnemy != null, PostDrop) &&
            (logEnemy == null || !active || target is { IsDead: false, CurrentHp: > 0 }) ? Attacker(me) : null;
        var wasRidingOn = ridingOn;
        ridingOn = engagement.RidesOn(step, travel.Current == Travel.State.Walking && travel.TransportEvent == LinkEventState.None,
            Services.Condition[ConditionFlag.Mounted], attacker != null,
            step == Step.Travel && attacker != null && WantedAttacks(me), pauseRequested, DateTime.UtcNow);
        if (ridingOn && !wasRidingOn) DebugLog.Write("hunt", $"attacked on the way by {attacker!.Name}: riding on");
        if (attacker != null && !ridingOn)
        {
            if (!calm.ObserveAttacker(currentJob, classJob, kit != null, DateTime.UtcNow) ||
                Engage(attacker, defend: true)) return;
        }

        var limit = engagement.CheckLimit(DateTime.UtcNow, pauseRequested, PostDrop);
        if (limit != HuntLimit.Continue && target is { IsDead: false, CurrentHp: > 0 } stuck)
        {
            GiveUp(stuck, me, L("the fight took too long"));
            if (limit == HuntLimit.Pause && !IsPaused && !Finished) PauseHere();
            return;
        }

        if (orders.Count > 0) spots.Counted(count(Current.ItemId));
        if (orders.Count > 0 && Satisfied(Current) && !(active && (engagement.Defending || struck)) && step != Step.Loot)
        {
            travel.Cancel();
            Navigator.Stop();
            Complete();
            return;
        }
        if (DateTime.UtcNow < waitUntil && step != Step.Calm) return;
        if (pauseRequested && !PostDrop && step is Step.Search or Step.Gear or Step.Travel)
        {
            travel.Cancel();
            PauseHere();
            return;
        }

        // Wait for a confirmed attacker or the end of combat before pulling another mark or preparing a trip.
        // The Hunting Log's trip deadline still applies even when no eligible enemy appears.
        if (logEnemy != null && step is Step.Gear or Step.Search && Services.Condition[ConditionFlag.InCombat])
        {
            Status = L("Waiting for the fight to be over");
            return;
        }

        switch (step)
        {
            case Step.Calm:
                Status = L("Waiting for the fight to be over");
                switch (calm.Check(Services.Condition[ConditionFlag.InCombat], DateTime.UtcNow, pauseRequested))
                {
                    case CalmState.Paused:
                        PauseHere();
                        return;
                    case CalmState.Quiet:
                        step = Step.Done;
                        Status = logEnemy != null ? L("This target is complete.") : L("All monster drops in");
                        return;
                    case CalmState.TimedOut:
                        CheckDeadline();
                        return;
                }
                return;
            case Step.Gear: Gear(); return;
            case Step.Travel:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed)
                {
                    if (travel.TicketFailure is { } ticket) { Fail(ticket, FailureKind.Ticket); return; }
                    // Something else steers the character: no trip to another area against it, the player decides.
                    if (travel.SteeringConflict) { Fail(travel.Failure!, FailureKind.Steering); return; }
                    // The fight can be what ended the trip (a door isn't taken in one): the attacker first, then the trip again.
                    if (ridingOn && Engage(attacker!, defend: true)) return;
                    log(L($"Couldn't get to {Spot.Name} in {Spot.PlaceName}: {travel.Failure}"), true);
                    // Only a failure that belongs to the area (no way there, stuck all the way) leaves it out; a refused teleport, a
                    // timeout or the player's stop is passed over as before, so a monster of one area isn't lost to it.
                    if (!travel.SpotOutOfReach || travel.StoppedByPlayer) { NextSpot(me); return; }
                    var above = OtherGroundAbove(Spot, me);
                    if (spots.FromAbove || above <= 0) failedRoutes.Record(Spot.TerritoryId, Spot.Position, DateTime.UtcNow);
                    if (!spots.TravelFailed(above > 0)) { NoSpotLeft(); return; }
                    if (spots.FromAbove) DebugLog.Write("hunt", $"{Spot.Name}: trying the same spawn area again on the ground above its centre ({above:0.0} yalms up from the floor at the character's height)");
                    StartTravel();
                    return;
                }
                if (travel.Current == Travel.State.Arrived) Go(Step.Search);
                return;
            case Step.Search: Search(me); return;
            case Step.Approach:
            case Step.Fight:
                if ((target == null || target.IsDead || target.CurrentHp == 0) &&
                    engagement.WaitForLoot(step, struck, deathSeen: target != null))
                {
                    if (logEnemy != null && (closingIn || step == Step.Approach)) Navigator.Stop();
                    if (logEnemy == null || engagement.CountLogFight(struck, deathSeen: target != null)) kills++;
                    Go(Step.Loot);
                    return;
                }
                if (target == null) { Navigator.Stop(); AfterFight(); return; }
                if (!ContinueEngagement(target, me)) return;
                if (step == Step.Approach) Approach(me, target);
                else Fight(me, target);
                return;
            case Step.Loot:
                // Solo kills drop straight into the bags; give the game a moment.
                if (DateTime.UtcNow - stepSince < TimeSpan.FromSeconds(1.5)) return;
                AfterKill();
                return;
        }
    }

    private void Gear()
    {
        if (kit == null) { Fail(L("Provenance has no combo for that job.")); return; }
        Status = L("Getting ready to fight");
        if (GameState.CurrentJob != classJob)
        {
            var set = GameState.BestGearset(classJob);
            if (set < 0) { Fail(L($"No gearset saved for {Logic.Character.ClassJobs.Abbreviation(classJob)}.")); return; }
            if (DateTime.UtcNow - stepSince > TimeSpan.FromSeconds(8)) { Fail(L("Couldn't change into the combat gearset.")); return; }
            if (Services.Condition[ConditionFlag.InCombat]) Status = L("Waiting for the fight to be over");
            else GameState.EquipGearset(set);
            Wait(1.5);
            return;
        }
        if (Chocobos()) return;
        StartTravel();
    }

    /// <summary>Summons the chocobo and sets its stance. True while that is still going on.</summary>
    private bool Chocobos()
    {
        var c = core.Config.Combat;
        if (!c.Chocobo) return false;
        var summoned = Chocobo.Out;
        if (!summoned) stanceSet = false;
        switch (companion.Companion(summoned, !summoned && Chocobo.CanSummon, stanceSet))
        {
            case CompanionAction.Summon:
                Status = L("Calling your chocobo");
                Chocobo.Summon();
                Wait(2.5);
                return true;
            case CompanionAction.Stance:
                stanceSet = Chocobo.SetStance(c.ChocoboStance);
                Wait(1);
                return true;
            default: return false;
        }
    }

    private void StartTravel()
    {
        var now = DateTime.UtcNow;
        bool RecentlyFailed(int index)
        {
            var candidate = Current.Spots[index];
            if (!failedRoutes.Avoid(candidate.TerritoryId, candidate.Position, now)) return false;
            DebugLog.Write("hunt", $"skipping recently unreachable spawn area in zone {candidate.TerritoryId} at {candidate.Position}");
            return true;
        }

        if (spots.NextTrip(RecentlyFailed) is not { } trip) { NoSpotLeft(); return; }
        var spot = Current.Spots[trip.Spot];
        travel.AllowInZoneTeleport = trip.AllowShortcut;
        var height = spot.Height ?? (spots.FromAbove && Services.ClientState.TerritoryType == spot.TerritoryId ? TopGround(spot.Position)?.Y : null);
        travel.GoTo(L($"{spot.Name} in {spot.PlaceName}"), spot.TerritoryId, spot.Position,
            Math.Clamp(spot.Radius * 0.5f, 10f, 40f), null, height, useSavedLanding: logEnemy == null);
        Go(Step.Travel);
    }

    /// <summary>
    /// The highest walkable ground at a spawn area's centre: what a monster flying over it is above, and what a flight there lands
    /// on. The areas are known by X and Z only; a trip otherwise aims at the floor nearest the character's height.
    /// </summary>
    private static Vector3? TopGround(Vector2 xz) => Navigator.NearestPoint(new Vector3(xz.X, TopSearchY, xz.Y), 5f, TopSearchY * 2);

    /// <summary>Searched down from this high (zones lie well within a thousand yalms of zero).</summary>
    private const float TopSearchY = 2000f;

    /// <summary>
    /// How far the ground above a spawn area's centre lies above the floor a trip from the character's height aims at, when
    /// that's other ground (more than a few yalms up) in the area's zone; 0 when there's none.
    /// </summary>
    private static float OtherGroundAbove(MobSpot spot, IGameObject me)
    {
        if (spot.Height != null || Services.ClientState.TerritoryType != spot.TerritoryId || TopGround(spot.Position) is not { } top) return 0;
        var usual = Travel.FloorNear(new Vector3(spot.Position.X, me.Position.Y, spot.Position.Y));
        var up = top.Y - usual.Y;
        return up > OtherGround ? up : 0;
    }

    /// <summary>Ground this much higher than the floor already tried counts as other ground.</summary>
    private const float OtherGround = 3f;

    private void Search(IBattleChara me)
    {
        var spot = Spot;
        Status = L($"Looking for {spot.Name} ({Got(Current)}/{Current.Goal.Amount} {Name(Current.ItemId)})");
        if (Services.ClientState.TerritoryType != spot.TerritoryId) { StartTravel(); return; }
        if (Chocobos()) return;
        // Prefer monsters near the saved area or the character, but don't discard an eligible matching monster
        // already loaded by the game just because its saved spawn area was inaccurate. The Hunting Log judges the level itself.
        var kind = MobPick.OfKind(Services.Objects.OfType<IBattleNpc>(), spot.NameId, n => n.NameId,
            n => new MobSeen(OffensiveTarget(n), n.StatusFlags.HasFlag(StatusFlags.InCombat), givenUp.Contains(n.GameObjectId),
                Vector2.Distance(new Vector2(n.Position.X, n.Position.Z), spot.Position), Vector3.Distance(n.Position, me.Position), InFate(n),
                TooHigh: logEnemy == null && !MobPick.LevelAllows(n.Level, me.Level)));
        var mob = MobPick.Ranked(kind, spot.Radius).FirstOrDefault();
        var now = DateTime.UtcNow;
        if (mob != null)
        {
            if (!foundNoted)
                DebugLog.Write("hunt", $"search ended: {spot.Name} found after {(now - searchSince).TotalSeconds:0.0} s, {spots.OthersLeft} other area(s) left");
            foundNoted = true;
            // Ready for a fight of the hunter's own choosing first (Tick fights back whatever the health). Nothing is searched for
            // meanwhile, so the rest doesn't use up the search's time.
            var health = me.MaxHp > 0 ? (int)(me.CurrentHp * 100 / me.MaxHp) : 100;
            switch (rest.Check(health, me.StatusList.Select(s => s.StatusId), now, Logic.Quests.StepRules.Outmatched(me.Level, mob.Level)))
            {
                case HuntPause.Weak: Status = L("Waiting for the weakness after a knock-out to wear off"); break;
                case HuntPause.Health: Status = L($"Getting your health back before the next fight ({health}%)"); break;
                default: Engage(mob, defend: false); return;
            }
            stepSince = now;
            return;
        }
        if (now - stepSince > SearchFor)
        {
            if (spots.WaitForRespawn(now))
            {
                Status = L($"Waiting for {spot.Name} to respawn");
                Wait(0.25);
                return;
            }
            DebugLog.Write("hunt", $"search ended: nothing after {(now - searchSince).TotalSeconds:0.0} s, {spots.OthersLeft} other area(s) left; "
                + $"no {spot.Name} to fight near the spawn area in zone {spot.TerritoryId}"
                + (kind.Count == 0 ? " (none in sight)" : $": {MobPick.Why(kind.Select(k => k.Seen).ToList())}") + "; trying the next spot");
            NextSpot(me);
        }
    }

    private bool Engage(IBattleNpc mob, bool defend)
    {
        var enemy = logEnemy?.Invoke(mob);
        if (enemy == HuntEnemy.Excluded || !engagement.Select(mob.GameObjectId, defend, DateTime.UtcNow,
            enemy == HuntEnemy.Mark, interrupted: defend ? step : null)) return false;
        if (defend) travel.Cancel();
        if (defend && logEnemy != null)
        {
            Navigator.Stop();
            waitUntil = default;
        }
        dismount = new();
        rest = new();
        struck = closingIn = false;
        refusedHere = 0;
        Services.Targets.Target = mob;
        StartApproach(mob, defend);
        return true;
    }

    private float Range(IGameObject mob) => kit!.Reach + mob.HitboxRadius;

    private bool ContinueEngagement(IBattleNpc mob, IGameObject me)
    {
        if (logEnemy != null)
        {
            var contact = engagement.Contact(Combatant(mob).Live ? logEnemy(mob) : HuntEnemy.Excluded,
                fighting: mob.StatusFlags.HasFlag(StatusFlags.InCombat),
                attackingUs: AttackingParty(mob, me.GameObjectId, CompanionId),
                noTarget: HuntEngagement.NoTarget(mob.TargetObjectId), struck, DateTime.UtcNow);
            if (contact == HuntContact.Fight && (engagement.Defending || struck ||
                orders.Count > 0 && !Satisfied(Current) && OffensiveTarget(mob))) return true;
            Navigator.Stop();
            if (contact != HuntContact.Wait) AfterFight();
            return false;
        }
        if (struck) return true;
        // A previously defensive target can switch to somebody else during the walk.
        var defending = engagement.Defending = AttackingParty(mob, me.GameObjectId, CompanionId);
        if (HuntEngagement.MayStrike(orders.Count > 0 && !Satisfied(Current),
                mob.StatusFlags.HasFlag(StatusFlags.InCombat), defending) && (defending || OffensiveTarget(mob) && !InFate(mob))) return true;
        Navigator.Stop();
        AfterFight();
        return false;
    }

    /// <summary>
    /// On the way to the enemy: mounted (riding or flying) when it is far and nothing attacks, decided once so the trip's mode
    /// stays the same while it follows the enemy, with a limit that grows with the way.
    /// </summary>
    /// <param name="mount">Mounted whatever the distance: the way on foot led nowhere.</param>
    private void StartApproach(IBattleNpc mob, bool defend, bool mount = false)
    {
        var distance = Services.Objects.LocalPlayer is { } me ? Vector3.Distance(me.Position, mob.Position) : 0f;
        // Already riding is its own case: the roulette is not usable while mounted.
        mountUp = mount || ComboChain.MountToHunt(distance, Range(mob), Services.Condition[ConditionFlag.Mounted], Travel.CanMountNow, defend || engagement.Defending, Services.Condition[ConditionFlag.InCombat]);
        var times = Navigator.TimesIn(Services.ClientState.TerritoryType);
        approachFrom = distance;
        approachFor = ComboChain.ApproachLimit(distance, mountUp, times.MountSeconds, times.RideSpeed);
        // Each mounted approach ends with its own dismount.
        if (mountUp) dismount = new();
        approachGoal = null;
        DebugLog.Write("hunt", $"approach to {mob.NameId}: {distance:0} yalms, {(mountUp ? "mounted" : "on foot")}, limit {approachFor.TotalSeconds:0} s");
        Go(Step.Approach);
    }

    private void Approach(IGameObject me, IBattleNpc mob)
    {
        Status = L($"Going for {mob.Name}");
        var distance = Vector3.Distance(me.Position, mob.Position);
        if (!(PostDrop && engagement.Defending) && DateTime.UtcNow - stepSince > approachFor) { GiveUp(mob, me, L("couldn't reach it")); return; }
        var c = Services.Condition;
        // A mount cast under way finishes first: Fight has no dismount.
        if (c[ConditionFlag.Mounting] || c[ConditionFlag.Mounting71] || c[ConditionFlag.MountOrOrnamentTransition]) return;
        // A flight in reach goes on until the trip has landed beside the enemy.
        if (distance <= Range(mob) && !(c[ConditionFlag.InFlight] && Navigator.Busy))
        {
            Navigator.Stop();
            switch (dismount.Mount(Services.Condition[ConditionFlag.Mounted]))
            {
                case MountAction.GiveUp: GiveUp(mob, me, L("couldn't dismount")); return;
                case MountAction.Dismount:
                    ActionManager.Instance()->UseAction(ActionType.Mount, 0);
                    Wait(1);
                    return;
            }
            // Facing it from the start: the game refuses an action on a target behind the character as "not in range".
            QuestSteps.Face(mob.Position);
            Go(Step.Fight);
            return;
        }
        if (HandedOver(asked: nextMove != default)) return;
        if (!mountUp && ComboChain.MountAfterAll(distance, approachFrom, noWay: nextMove != default && !Navigator.Busy && Navigator.Failure is { Retryable: false, ByPlayer: false },
                DateTime.UtcNow - stepSince, Travel.CanMountNow, engagement.Defending, c[ConditionFlag.InCombat]))
        {
            StartApproach(mob, false, mount: true);
            return;
        }
        // Provenance's own navigation couldn't make the walk it was given: that is the answer, not another walk. For an attacker,
        // whose leaving ends the hunt, the walk is asked for again a while first.
        if (nextMove != default && !Navigator.Busy && Navigator.Failure is { Retryable: false } navWhy
            && HuntEngagement.NoWayEnds(navWhy.ByPlayer, AttackingParty(mob, me.GameObjectId, CompanionId), DateTime.UtcNow - stepSince)) { GiveUp(mob, me, L($"couldn't reach it ({navWhy.Text.TrimEnd('.')})")); return; }
        if (DateTime.UtcNow >= nextMove)
        {
            if (!mountUp || !Navigator.Busy || approachGoal is not { } sent || Vector3.Distance(sent, mob.Position) > MountedReaimFrom)
            {
                Navigator.MoveCloseTo(mob.Position, mountUp, ComboChain.WalkWithin(Range(mob), me.Position, mob.Position), mayMount: mountUp);
                approachGoal = mob.Position;
            }
            nextMove = DateTime.UtcNow.AddSeconds(1);
        }
    }

    private void Fight(IGameObject me, IBattleNpc mob)
    {
        Status = L($"Fighting {mob.Name} ({mob.CurrentHp * 100 / Math.Max(1, mob.MaxHp)}%)");
        var distance = Vector3.Distance(me.Position, mob.Position);
        if (distance > Range(mob) + 2) { refusedHere = 0; StartApproach(mob, false); return; }
        if (Services.Targets.Target?.GameObjectId != mob.GameObjectId) Services.Targets.Target = mob;
        if (Services.Condition[ConditionFlag.Casting]) return;

        // Low on health: the job's heal or defensive action first.
        var c = core.Config.Combat;
        if (me is IBattleChara self && self.MaxHp > 0 && self.CurrentHp * 100 / self.MaxHp < c.HealBelow && kit!.Heal != 0
            && BasicCombo.Learned(kit.Heal, GameState.JobLevel(GameState.CurrentJob)))
        {
            var healTarget = me.GameObjectId;
            if (BasicCombo.Ready(kit.Heal, healTarget) is var heal && heal != 0 && BasicCombo.Use(heal, healTarget)) { Wait(0.3); return; }
        }
        var next = BasicCombo.Next(kit!, mob.GameObjectId);
        // A range refusal can leave no ready action to check, even inside the two-yalm movement tolerance.
        var placement = next != 0 ? BasicCombo.Placement(next, me, mob)
            : logEnemy != null ? BasicCombo.Refusal(kit, me, mob) : 0;
        var move = HuntEngagement.Movement(next, placement, closingIn, logEnemy != null);
        if (move == HuntMove.Closer)
        {
            // Refused for where the character stands: inside the kit's reach it turns to the enemy first, a ranged job walks
            // only to its reach (or closer only if the refusals go on), and right beside it with nothing nearer left, the
            // fight is given up (as the quest fighter does).
            var (how, to) = ComboChain.OnRefusal(placement, distance, Range(mob), 2f + mob.HitboxRadius, kit!.Melee, ++refusedHere);
            if (how == RefusalMove.Wait) { Wait(0.2); return; }
            // Refusals during the walk in don't count towards giving up: only those beside it, each after a turn to face it.
            if (how == RefusalMove.Walk) refusedHere = Math.Min(refusedHere, ComboChain.RefusalsAfterWalk);
            // One that attacks is fought on to the fight's time limit (giving it up fails the hunt); the others are left for the next.
            if (how == RefusalMove.GiveUp && !AttackingParty(mob, me.GameObjectId, CompanionId)) { GiveUp(mob, me, L("your actions are refused even right beside it")); return; }
            if (refusedHere == ComboChain.CloseInAfter) DebugLog.Write("hunt", $"actions on {mob.Name} ({mob.NameId}) refused {refusedHere} times from {distance:0.0} yalms away, status {placement}; "
                                                                               + (how == RefusalMove.Walk ? $"turning to it and walking to {to:0.0} yalms" : "turning to it"));
            // Not while the navigator steers: a turn would fight its heading.
            if (!(closingIn && Navigator.Busy)) QuestSteps.Face(mob.Position);
            if (how == RefusalMove.Walk && DateTime.UtcNow >= nextMove)
            {
                if (HandedOver(asked: closingIn && nextMove != default)) return;
                Navigator.MoveCloseTo(mob.Position, false, to, mayMount: false);
                nextMove = DateTime.UtcNow.AddSeconds(1);
                closingIn = true;
            }
            Wait(0.5);
            return;
        }
        // In sight and range again: the walk in stops first (a cast doesn't start on the move).
        if (move == HuntMove.Stop)
        {
            closingIn = false;
            Navigator.Stop();
            Wait(0.2);
            return;
        }
        if (next != 0 && BasicCombo.Use(next, mob.GameObjectId)) { struck = true; refusedHere = 0; Wait(0.3); }
        else Wait(0.1);
    }

    /// <summary>Another plugin took over the walk to the enemy: the hunt ends with that, as a trip does, and the player decides.</summary>
    private bool HandedOver(bool asked)
    {
        if (HuntEngagement.SteeredAway(asked, Navigator.Busy, Navigator.Failure) is not { } why) return false;
        // The run was paused for it already.
        if (pauseRequested) { LeaveTarget(); PauseHere(); return true; }
        Fail(why, FailureKind.Steering);
        return true;
    }

    private void AfterKill()
    {
        // A fight while waiting for calm after the last drop (something attacked): back to waiting, the quiet time anew.
        if (orders.Count == 0) { AfterFight(); return; }
        if (Satisfied(Current)) { Complete(); return; }
        if (pauseRequested) { LeaveTarget(); PauseHere(); return; }
        AfterFight();
    }

    /// <summary>
    /// The drop in hand is done: the next drop, or once all are in, a calm stretch out of combat first so the run's
    /// change of job isn't refused for being in a fight.
    /// </summary>
    private void Complete()
    {
        LeaveTarget();
        do
        {
            var order = orders.Dequeue();
            if (logEnemy != null) log(L("This target is complete."), false);
            else log(kills == 1 ? L($"Got {Got(order)} {Name(order.ItemId)} from {kills} fight.") : L($"Got {Got(order)} {Name(order.ItemId)} from {kills} fights."), false);
            kills = 0;
        } while (orders.Count > 0 && Satisfied(Current));
        spots = orders.Count > 0 ? new(Current.Spots.Count, Current.Rounds) : new(1);
        switch (HuntGoal.AfterCredit(orders.Count, pauseRequested, step == Step.Gear))
        {
            case AfterHuntDrop.Calm:
                calm.Begin(DateTime.UtcNow);
                Go(Step.Calm);
                Status = L("Waiting for the fight to be over");
                break;
            case AfterHuntDrop.Pause: PauseHere(); break;
            case AfterHuntDrop.Travel: StartTravel(); break;
            // Keep the original gear timeout when already preparing the combat job.
            case AfterHuntDrop.Gear: break;
        }
    }

    /// <summary>A fight is over or left: searching again, or after the last drop back to waiting for calm.</summary>
    private void AfterFight()
    {
        var next = engagement.AfterFight;
        LeaveTarget();
        if (orders.Count > 0) { Go(next); return; }
        calm.Interrupted(DateTime.UtcNow);
        Go(Step.Calm);
    }

    private void NextSpot(IGameObject me)
    {
        if (!spots.NotFound()) { NoSpotLeft(); return; }
        StartTravel();
    }

    /// <summary>Every spawn area searched its rounds, or none of them could be reached: the drop is left to the player.</summary>
    private void NoSpotLeft()
    {
        FailedItems = [Current.ItemId];
        if (logEnemy != null) { Fail(L($"Could not reach or find {Spot.Name}.")); return; }
        Fail(spots.NoneReached
            ? L($"Couldn't get to any place {Current.Spots[0].Name} is found for {Name(Current.ItemId)}; get the rest yourself.")
            : L($"Couldn't find {Current.Spots[0].Name} for {Name(Current.ItemId)}; get the rest yourself."));
    }

    private void GiveUp(IBattleNpc mob, IGameObject me, string why)
    {
        if (AttackingParty(mob, me.GameObjectId, CompanionId))
        {
            if (pauseRequested && !PostDrop)
            {
                Navigator.Stop();
                AfterFight();
                PauseHere();
                PausedUnderAttack = true;
            }
            else Fail(L($"Could not fight off {mob.Name}: {why}."), FailureKind.CannotDefend);
            return;
        }
        givenUp.Add(mob.GameObjectId);
        Navigator.Stop();
        log(L($"Left {mob.Name} alone: {why}."), true);
        AfterFight();
    }

    private bool AttackerAbout(IGameObject me)
    {
        var buddy = CompanionId;
        return Services.Objects.OfType<IBattleNpc>().Any(n => AttackingParty(n, me.GameObjectId, buddy) &&
            logEnemy?.Invoke(n) != HuntEnemy.Excluded);
    }

    /// <summary>An enemy fighting us or our chocobo. Only Hunting Log trips prioritise additional attackers.</summary>
    private IBattleNpc? Attacker(IGameObject me)
    {
        var buddy = CompanionId;
        IBattleNpc? best = null;
        var bestRank = int.MaxValue;
        var nearest = float.MaxValue;
        foreach (var obj in Services.Objects)
        {
            if (obj is not IBattleNpc mob || !AttackingParty(mob, me.GameObjectId, buddy)) continue;
            var priority = logEnemy == null ? 0 : engagement.DefenceRank(mob.GameObjectId, logEnemy(mob));
            if (priority is not { } rank || rank > bestRank) continue;
            var distance = Vector3.DistanceSquared(mob.Position, me.Position);
            if (rank == bestRank && distance >= nearest) continue;
            best = mob;
            bestRank = rank;
            nearest = distance;
        }
        return best;
    }

    /// <summary>On the trip to a spawn area: one of its own monsters is among the attackers (never a FATE's).</summary>
    private bool WantedAttacks(IGameObject me)
        => Services.Objects.Any(o => o is IBattleNpc n && n.NameId == Spot.NameId && !InFate(n) && AttackingParty(n, me.GameObjectId, CompanionId));

    private static ulong CompanionId => Services.Buddies.CompanionBuddy?.GameObject?.GameObjectId ?? 0;
    private bool AttackingParty(IBattleNpc mob, ulong player, ulong buddy)
    {
        var live = Combatant(mob).Live;
        var fighting = live && mob.StatusFlags.HasFlag(StatusFlags.InCombat);
        var target = fighting ? mob.TargetObjectId : 0;
        var cast = fighting && logEnemy != null && HuntEngagement.NoTarget(target) && mob.IsCasting ? mob.CastTargetObjectId : 0;
        return HuntEngagement.Defends(live, fighting, target, player, buddy, cast);
    }

    private static HuntCombatant Combatant(IBattleNpc n)
        => new(n.BattleNpcKind == BattleNpcSubKind.Combatant, !n.IsDead && n.CurrentHp > 0, n.IsTargetable);

    private bool OffensiveTarget(IBattleNpc n)
        => Combatant(n).Farm(n.Address != 0 && kit != null && (logEnemy == null || logEnemy(n) == HuntEnemy.Mark) && ActionManager.CanUseActionOnTarget(kit.Combo[0],
            (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)n.Address));

    /// <summary>A FATE's monster: fought off when it attacks, never picked.</summary>
    private static bool InFate(IBattleNpc n) => ((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)n.Address)->FateId != 0;

    private IBattleNpc? Target() => Services.Objects.SearchById(engagement.Target) as IBattleNpc;

    /// <summary>When the search under way began (a rest before the fight doesn't move it), and whether its end was written down.</summary>
    private DateTime searchSince;
    private bool foundNoted;

    private void Go(Step next)
    {
        step = next;
        searchSince = DateTime.UtcNow;
        foundNoted = false;
        stepSince = DateTime.UtcNow;
        nextMove = default;
        gearHold.Clear();
    }

    private void Fail(string message, FailureKind kind = FailureKind.Ordinary)
    {
        failureKind = kind;
        Failure = message;
        Status = message;
        step = Step.Failed;
        travel.Cancel();
        Navigator.Stop();
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);
}
