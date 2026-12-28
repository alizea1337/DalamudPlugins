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
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers.Fishing;

// Spearfishing: the spot's nodes are gathering points (the GatheringPoint rows of its PointBase), up at one
// point at a time. Go to the nearest one in view (never back to the last two points emptied), otherwise look
// at the known positions one by one; get within reach (3.5 yalms across, 3 up or down), off the mount, open
// it (once a wanted fish bites), and let the SpearGame gig the wanted fish until the window closes and the last
// catch is counted. A node is left when none of its wanted fish can come by any more, or after a long while
// without a gig. A fish behind swimming shadows needs its first predator gigged at that predator's own spot
// first (the shadows' parent spot), inside the predator's window. Follows GatherBuddy Reborn's spearfishing
// movement (AutoGather.cs DoNodeMovement, AutoGather.Spearfishing.cs; Apache-2.0).
internal sealed unsafe partial class Fisher
{
    /// <summary>Closing a node's window (and answering the game's question) never takes longer.</summary>
    private static readonly TimeSpan LeaveLimit = TimeSpan.FromSeconds(30);
    /// <summary>
    /// No gig at all for this long: no wanted fish is coming (one that can't be told by size and speed, say), so the
    /// node is left. Long on purpose: leaving makes the node vanish, and a swimming-shadows node costs its
    /// predators again.
    /// </summary>
    private static readonly TimeSpan NoGigLimit = TimeSpan.FromMinutes(5);

    /// <summary>The spot whose nodes are worked now: the target's own, or the parent spot of its swimming shadows.</summary>
    private FishingSpotInfo? pool;
    /// <summary>The fish to gig at <see cref="pool"/>.</summary>
    private List<FishInfo> wanted = new();
    /// <summary>Points emptied lately, per spot (newest last).</summary>
    private readonly Dictionary<uint, List<uint>> recentPoints = new();
    /// <summary>Known positions looked at this round without a node there.</summary>
    private readonly HashSet<(uint Spot, int X, int Z)> seen = new();
    /// <summary>Nodes (game object ids) that wouldn't open or couldn't be reached.</summary>
    private readonly HashSet<ulong> skipNodes = new();
    private ulong nodeObject;
    private uint nodePoint;
    /// <summary>The trip goes to a node in view (not to a known position to look at).</summary>
    private bool toNode;
    private Vector3 exploreAt;
    private int exploreRounds, openTries, approachWalks;
    /// <summary>Clicks that opening a node may take, and how long it may take with the steps after a refused one.</summary>
    private const int OpenClicks = 4;
    private static readonly TimeSpan OpenFor = TimeSpan.FromSeconds(30);
    /// <summary>Since when the node is being opened (a fight or a wait for the fish starts it over).</summary>
    private DateTime? openingSince;
    private DateTime nextScan;
    /// <summary>Swimming shadows: the first predator to gig at its own spot, how many, and the count caught when this round began.</summary>
    private (uint Predator, int Need, int Start)? shadowPrep;
    private DateTime? shadowSearchUntil;
    private static readonly Dictionary<uint, bool> ShadowSpots = new();
    /// <summary>Leaving the open spearfishing node (or a window nobody works on) since then.</summary>
    private DateTime? leaveSince;
    /// <summary>Gigs seen at this node, and when the last one went out (or the node opened).</summary>
    private int nodeGigs;
    private DateTime lastGigAt;

    private void ResetSpear()
    {
        recentPoints.Clear();
        leaveSince = null;
        ResetSpearSpot();
    }

    private void ResetSpearSpot()
    {
        pool = null;
        wanted = new List<FishInfo>();
        seen.Clear();
        skipNodes.Clear();
        nodeObject = 0;
        nodePoint = 0;
        exploreRounds = 0;
        shadowPrep = null;
        shadowSearchUntil = null;
    }

    private List<uint> Recent(uint spotId) => recentPoints.TryGetValue(spotId, out var l) ? l : recentPoints[spotId] = new List<uint>();

    /// <summary>A swimming-shadows spot (SpearfishingNotebook.IsShadowNode): its node only shows after predators were gigged.</summary>
    private static bool IsShadow(FishingSpotInfo s)
    {
        if (!s.Spear) return false;
        if (ShadowSpots.TryGetValue(s.Id, out var known)) return known;
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.SpearfishingNotebook>().GetRowOrDefault(s.Id - FishingSpotInfo.SpearOffset);
        return ShadowSpots[s.Id] = row?.IsShadowNode == true;
    }

    /// <summary>The fish to gig at a spot: these first, then any other spearfish the order still needs that lives there.</summary>
    private List<FishInfo> WantedAt(FishingSpotInfo s, IEnumerable<FishInfo> first)
    {
        var list = first.ToList();
        foreach (var t in targets)
            if (left(t) > 0 && Data.Fish(t.ItemId) is { Spear: true } f && f.Spots.Contains(s.Id) && list.All(x => x.ItemId != f.ItemId))
                list.Add(f);
        return list;
    }

    /// <summary>
    /// Which spot's nodes to work and what to gig there. Normally the target's spot. For a fish behind swimming
    /// shadows (GBR's ParentNode rule): the shadows' spot while its node is in view (gig the other predators and
    /// the fish), otherwise the first predator's own spot until enough of it is gigged, then a look around the
    /// shadows' spot for two minutes (and back to the predator when they don't show). False when that predator
    /// only bites at some hours or in some weather and doesn't within the lead: choosing again then waits for its
    /// window (the shadows' spot counts it, see <see cref="ShadowPredator"/>).
    /// </summary>
    private bool ChoosePool()
    {
        var s = spot!;
        var f = fish!;
        pool = s;
        wanted = WantedAt(s, new[] { f });
        if (f.Predators.Count == 0 || !IsShadow(s)) return true;

        var others = f.Predators.Skip(1).Select(p => Data.Fish(p.ItemId)).OfType<FishInfo>().Append(f).ToList();
        if (Services.ClientState.TerritoryType == s.TerritoryId && SpearGame.NearestNode(Data.PointsOfBase(s.PointBase), skipNodes) != null)
        {
            wanted = WantedAt(s, others);
            return true;
        }
        var (predator, need) = f.Predators[0];
        shadowPrep ??= (predator, need, caught.GetValueOrDefault(predator));
        if (caught.GetValueOrDefault(predator) - shadowPrep.Value.Start >= need)
        {
            // Enough gigged: the shadows should be up at their spot now; look for them a while.
            shadowSearchUntil ??= DateTime.UtcNow.AddMinutes(2);
            if (DateTime.UtcNow < shadowSearchUntil)
            {
                wanted = WantedAt(s, others);
                return true;
            }
            log(L($"No swimming shadows showed up at {SpotName(s)}; gigging more {Name(predator)} first."), false);
            shadowPrep = (predator, need, caught.GetValueOrDefault(predator));
            shadowSearchUntil = null;
        }
        if (ParentSpot(predator, s) is not { } parent)
        {
            // Nowhere to gig the predator: look at the shadows' spot anyway (they may be up already).
            wanted = WantedAt(s, others);
            return true;
        }
        // The predator is gigged inside its own window, judged at its spot (not as if the shadows were worked).
        pool = null;
        if (!PredatorDue(f, s))
        {
            ranked = null;
            log(L($"{Name(predator)} doesn't bite at {SpotName(parent)} yet; waiting for it before gigging it for the swimming shadows."), false);
            return false;
        }
        pool = parent;
        wanted = WantedAt(parent, Data.Fish(predator) is { } p ? new[] { p } : Array.Empty<FishInfo>());
        return true;
    }

    /// <summary>The predator's own spot (not a shadows' one), the shadows' zone first.</summary>
    private FishingSpotInfo? ParentSpot(uint predator, FishingSpotInfo shadow)
        => Data.Fish(predator) is { Spear: true } p
            ? FishAccess.UsableSpots(Data, p, PlanService.JobLevel(FishAccess.Fisher)).Where(x => !IsShadow(x))
                .OrderByDescending(x => x.TerritoryId == shadow.TerritoryId).FirstOrDefault()
            : null;

    /// <summary>
    /// For a fish behind swimming shadows whose first predator only bites at some hours or in some weather: that
    /// predator and its own spot, where it's gigged first. The predator's window there bounds the shadows' spot
    /// (GBR's IntersectPredatorUptime). Null for every other fish and spot.
    /// </summary>
    private (FishInfo Fish, FishingSpotInfo Parent)? ShadowPredator(FishInfo f, FishingSpotInfo s)
    {
        if (!f.Spear || f.Predators.Count == 0 || !IsShadow(s)) return null;
        var id = f.Predators[0].ItemId;
        return Data.Fish(id) is { Restricted: true } p && ParentSpot(id, s) is { } parent ? (p, parent) : null;
    }

    /// <summary>The predator a shadows' spot waits for bites within the lead (judged as if there, like a trip under way).</summary>
    private bool PredatorDue(FishInfo f, FishingSpotInfo s)
    {
        if (Places(f.ItemId).Spots.FirstOrDefault(x => x.Spot.Id == s.Id) is not { Predator: not 0 } place) return true;
        var c = Candidate(f.ItemId, f, place, GameState.ScheduleNow, s.TerritoryId) with { Resting = false };
        return SpotChoice.Workable(c, Lead(f) + TimeSpan.FromMinutes(1));
    }

    /// <summary>The points of the pool a node may be up at now.</summary>
    private List<uint> AllowedPoints(FishingSpotInfo p) => SpotNodes.Allowed(Data.PointsOfBase(p.PointBase), Recent(p.Id));

    private void SpearFind(IGameObject me)
    {
        if (current is not { } t || fish == null || spot == null || left(t) <= 0) { Go(Step.Choose); return; }
        var due = ChoosePool();
        if (SpearGame.WindowOpen) { StartSpear(); return; }
        if (!due) { Go(Step.Choose); return; }
        var p = pool!;
        var here = Services.ClientState.TerritoryType == p.TerritoryId;
        var allowed = AllowedPoints(p);
        if (here && SpearGame.NearestNode(allowed, skipNodes) is { } live) { GoToNode(live); return; }

        // No node in view: look at the known positions one by one, nearest first. When the points the node may be
        // at have none on record, look around the spot's other positions (the points are close together).
        var positions = allowed.SelectMany(point => Data.Positions(point)).ToList();
        if (positions.Count == 0) positions = Data.PointsOfBase(p.PointBase).SelectMany(point => Data.Positions(point)).ToList();
        var i = SpotNodes.NextToExplore(positions, here ? me.Position : null, j => seen.Contains(Key(p.Id, positions[j])));
        if (i < 0)
        {
            seen.RemoveWhere(k => k.Spot == p.Id);
            skipNodes.Clear();
            if (positions.Count == 0 || ++exploreRounds > 3)
            {
                exploreRounds = 0;
                var broken = Rest(spot, L("no spearfishing node showed up"), broken: true);
                log(L($"No spearfishing node showed up at {SpotLabel(p)}; {AfterRest(broken)}."), true);
                Go(Step.Choose);
                return;
            }
            Status = L($"No node up at {SpotName(p)} right now; looking again");
            Wait(5);
            return;
        }
        exploreAt = positions[i];
        toNode = false;
        var at = exploreAt;
        travel.GoTo(SpotName(p), p.TerritoryId, Xz(at), SpotNodes.SeenFrom / 2, () => at);
        nextCheck = DateTime.UtcNow.AddSeconds(5);
        Go(Step.SpearTravel);
    }

    private void GoToNode(IGameObject live)
    {
        nodeObject = live.GameObjectId;
        nodePoint = live.BaseId;
        toNode = true;
        openTries = approachWalks = landPresses = 0;
        openingSince = null;
        travel.GoTo(L($"the {Name(fish!.ItemId)} node"), pool!.TerritoryId, Xz(live.Position), 2.5f, () => LiveNode()?.Position, variedEnd: true);
        nextCheck = DateTime.UtcNow.AddSeconds(5);
        Go(Step.SpearTravel);
    }

    /// <summary>The node being gone to, while it's still there and can be opened.</summary>
    private IGameObject? LiveNode()
    {
        if (nodeObject == 0) return null;
        foreach (var o in Services.Objects)
            if (o.GameObjectId == nodeObject) return SpearGame.Usable(o) ? o : null;
        return null;
    }

    private void SpearTravelTick(IGameObject me)
    {
        travel.Tick();
        Status = travel.Status;
        if (travel.TicketFailure is { } ticket) { Fail(ticket); return; }
        var p = pool!;
        var here = Services.ClientState.TerritoryType == p.TerritoryId;
        if (here && DateTime.UtcNow >= nextScan)
        {
            nextScan = DateTime.UtcNow.AddSeconds(0.5);
            if (toNode && LiveNode() == null)
            {
                // Someone else took it, or it ran out: look again.
                travel.Cancel();
                Go(Step.SpearFind, 0.5);
                return;
            }
            if (!toNode && SpearGame.NearestNode(AllowedPoints(p), skipNodes) is { } live)
            {
                // A node came into view on the way: go to it instead.
                travel.Cancel();
                GoToNode(live);
                return;
            }
        }
        if (travel.Current == Travel.State.Failed)
        {
            var why = travel.Failure ?? L("the way there failed");
            if (!here)
            {
                var broken = Rest(spot!, L("couldn't get there"), broken: true);
                log(L($"Couldn't get to {SpotLabel(p)}: {why.TrimEnd('.')}; {AfterRest(broken)}."), true);
                Go(Step.Choose, 2);
                return;
            }
            log(toNode ? L($"Couldn't get to the node at {SpotName(p)}: {why.TrimEnd('.')}. Trying another.") : L($"Couldn't get to the spot at {SpotName(p)}: {why.TrimEnd('.')}. Trying another."), false);
            if (toNode) skipNodes.Add(nodeObject);
            else seen.Add(Key(p.Id, exploreAt));
            Go(Step.SpearFind, 1);
            return;
        }
        if (travel.Current != Travel.State.Arrived)
        {
            if (DateTime.UtcNow >= nextCheck)
            {
                nextCheck = DateTime.UtcNow.AddSeconds(5);
                if (!StillWorkable() || MoreUrgent() != null)
                {
                    travel.Cancel();
                    Navigator.Stop();
                    Go(Step.Choose);
                }
            }
            return;
        }
        if (toNode) { Go(Step.SpearApproach); return; }
        // Looked here and no node in view: every known position this close has been seen.
        foreach (var point in Data.PointsOfBase(p.PointBase))
            foreach (var pos in Data.Positions(point))
                if (SpotStands.Across(pos, me.Position) <= SpotNodes.SeenFrom) seen.Add(Key(p.Id, pos));
        seen.Add(Key(p.Id, exploreAt));
        Go(Step.SpearFind, 1);
    }

    private bool ContinueToNode()
    {
        var open = SpearGame.WindowOpen;
        var entry = SpotNodes.Entry(current is { } t ? left(t) : 0, open, openTries);
        if (entry == SpearEntry.Approach) return true;
        Navigator.Stop();
        if (entry == SpearEntry.Fish) StartSpear();
        else if (entry == SpearEntry.Settle) Settle(Step.Choose, open ? 0 : 2);
        else Go(Step.Choose);
        return false;
    }

    /// <summary>Within reach (3.5 yalms across, 3 up or down) and off the mount; underwater, swim straight to it.</summary>
    private void SpearApproachTick(IGameObject me)
    {
        if (!ContinueToNode()) return;
        if (LiveNode() is not { } live) { Navigator.Stop(); Go(Step.SpearFind, 0.5); return; }
        var c = Services.Condition;
        var mounted = c[ConditionFlag.InFlight] || c[ConditionFlag.Mounted];
        if (SpotNodes.InReach(live.Position, me.Position, c[ConditionFlag.Diving]))
        {
            Navigator.Stop();
            if (mounted) { GetOff(); return; }
            if (HoldForBite()) return;
            Go(Step.SpearOpen);
            return;
        }
        if (Navigator.Busy) return;
        Navigator.Stop();
        if (approachWalks >= 3)
        {
            // As close as it gets: try opening from here, on foot (opening sends a mounted character back here).
            if (mounted) { GetOff(); return; }
            if (HoldForBite()) return;
            Go(Step.SpearOpen);
            return;
        }
        approachWalks++;
        var swim = c[ConditionFlag.Diving] || c[ConditionFlag.InFlight];
        var goal = swim ? live.Position : Navigator.NearestPoint(live.Position, 3f, 4f) ?? live.Position;
        Navigator.MoveCloseTo(goal, swim, 1.5f, mayMount: false);
        Status = L("Moving up to the node");
        Wait(0.5);

        void GetOff()
        {
            if (++landPresses > 8) { GiveUpNode(live, L("Couldn't get off the mount next to the spearfishing node")); return; }
            Status = c[ConditionFlag.InFlight] ? L("Landing") : L("Dismounting");
            var am = ActionManager.Instance();
            if (am != null) am->UseAction(ActionType.GeneralAction, LandOrDismount);
            Wait(1.2);
        }
    }

    private void SpearOpenTick(IGameObject me)
    {
        if (!ContinueToNode()) return;
        if (LiveNode() is not { } live) { Go(Step.SpearFind, 0.5); return; }
        var c = Services.Condition;
        if (c[ConditionFlag.InCombat]) { openingSince = null; Status = L("In combat; spearfishing after the fight"); Wait(1); return; }
        if (c[ConditionFlag.InFlight] || c[ConditionFlag.Mounted]) { Go(Step.SpearApproach); return; }
        if (!SpotNodes.InReach(live.Position, me.Position, c[ConditionFlag.Diving]) && approachWalks < 3) { Go(Step.SpearApproach); return; }
        if (GameState.CurrentJob != FishAccess.Fisher) { Go(Step.Gear); return; }
        // A pause asked for before this node was opened: it isn't opened at all.
        if (pausing && openTries == 0) { PauseOnceIn(); return; }
        if (current is { } ct && SetCollect(ct.ItemId)) return;
        // The game kept refusing, from every spot the steps after a refusal reached: given up, with why.
        if (Interact.Refusal(live) is { } refused) { GiveUpNode(live, L($"Couldn't open the spearfishing node: {refused}")); return; }
        openingSince ??= DateTime.UtcNow;
        if (openTries >= OpenClicks || DateTime.UtcNow - openingSince > OpenFor) { GiveUpNode(live, L("Couldn't open the spearfishing node")); return; }
        Status = L("Opening the node");
        // Only a click that went out counts: while the steps after a refusal are walked no click goes out, and counting those
        // looks used the tries up before the steps were done.
        var sent = Interact.TryStart(live);
        if (sent != null) openTries++;
        if (sent == true && ProtectManualGear) gear.Issued(FishingGear.Spear, DateTime.UtcNow);
        Wait(1.2);
    }

    private void GiveUpNode(IGameObject live, string why)
    {
        Navigator.Stop();
        skipNodes.Add(live.GameObjectId);
        log(L($"{why}; trying another."), false);
        Go(Step.SpearFind, 1);
    }

    /// <summary>
    /// At the node before any wanted fish bites (the fisher comes early by the lead): opening it now would only
    /// mean leaving it again, so wait next to it. True while waiting (or when the wait isn't worth it any more).
    /// </summary>
    private bool HoldForBite()
    {
        if (pool is not { } p) return false;
        var table = Data.WeatherTable(p.TerritoryId);
        var now = GameState.ScheduleNow;
        if (!SpotNodes.NoneBite(wanted, table, now)) return false;
        openingSince = null;
        if (DateTime.UtcNow >= nextCheck)
        {
            nextCheck = DateTime.UtcNow.AddSeconds(5);
            // The window went by meanwhile, or another fish's window needs the fisher first.
            if (!StillWorkable() || MoreUrgent() != null)
            {
                Go(Step.Choose);
                return true;
            }
        }
        var soonest = wanted.Select(f => FishWindow.UntilOpen(f, table, now, Forecast)).OfType<TimeSpan>().DefaultIfEmpty(TimeSpan.Zero).Min();
        Status = soonest > TimeSpan.Zero ? L($"Waiting at the node for {Name(wanted[0].ItemId)} to bite (in {Span(soonest)})") : L($"Waiting at the node for {Name(wanted[0].ItemId)} to bite");
        Wait(1);
        return true;
    }

    private void StartSpear()
    {
        if (wanted.Count == 0 && fish != null) wanted = new List<FishInfo> { fish };
        // Gigged for aetherial reduction: as collectables.
        spear.MinimumCollectability = MinimumAt(pool ?? spot);
        spear.Collect = current is { } ct && collect(ct.ItemId);
        if (current is { } watched) WatchPlainCatches(watched.ItemId);
        spear.Begin(wanted);
        nodeGigs = 0;
        lastGigAt = DateTime.UtcNow;
        leaveSince = null;
        Status = L($"Spearfishing for {Name(fish!.ItemId)}");
        Go(Step.Spear);
    }

    /// <summary>
    /// Every frame from the node's opening until the spearfishing game is finished: the window closed (the node used
    /// up, or left) and the last catch counted, about a second later. The node is left when none of the wanted fish
    /// can come by any more (each bites only at some hours or in some weather, and that isn't now), after
    /// <see cref="NoGigLimit"/> without a gig, or for a pause that can't wait (<see cref="Pause"/>).
    /// </summary>
    private void SpearTick()
    {
        if (spear.PromptFailed) { Fail(L("A yes/no Provenance doesn't know is up after a catch; answer it, then start again."), question: true); return; }
        var now = DateTime.UtcNow;
        if (spear.Gigs != nodeGigs)
        {
            nodeGigs = spear.Gigs;
            lastGigAt = now;
        }
        if (leaveSince == null && SpearGame.WindowOpen && WhyLeave(now) is { } why)
        {
            log(why, false);
            leaveSince = now;
        }
        if (leaveSince != null && (SpearGame.WindowOpen || SpearGame.AbandonAsked))
        {
            LeaveNode();
            return;
        }
        if (!spear.Finished)
        {
            // Also once the window has closed: the spearfishing game counts the catch still on its way to the bags.
            if (spear.Status.Length > 0) Status = spear.Status;
            return;
        }
        if (spear.Active) spear.Stop();
        leaveSince = null;
        nodesAtSpot++;
        if (pool != null && nodePoint != 0) SpotNodes.Remember(Recent(pool.Id), nodePoint);
        // The shadows' node is gone once used: the predator has to be gigged again for the next one.
        if (pool != null && spot != null && pool.Id == spot.Id && IsShadow(spot))
        {
            shadowPrep = null;
            shadowSearchUntil = null;
        }
        nodeObject = 0;
        nodePoint = 0;
        exploreRounds = 0;
        // The next node is a new object (it may take an old one's slot): nothing to skip any more.
        skipNodes.Clear();
        if (pausing) { PauseOnceIn(); return; }
        Go(Step.Choose, 1);
    }

    /// <summary>Why to leave the open node now (for the run log), or null to keep gigging.</summary>
    private string? WhyLeave(DateTime now)
    {
        if (current is { } t && minimumCollectability?.Invoke(t.ItemId) > 0 && plainCatches.GaveUp(t.ItemId))
            return UnpaidFish();
        var at = pool ?? spot;
        var where = at != null ? SpotName(at) : L("the spearfishing spot");
        if (at != null && SpotNodes.NoneBite(wanted, Data.WeatherTable(at.TerritoryId), GameState.ScheduleNow))
            return wanted.Count == 1 ? L($"{Names(wanted)} doesn't bite at {where} any more for now; leaving the spearfishing node.") : L($"{Names(wanted)} don't bite at {where} any more for now; leaving the spearfishing node.");
        if (now - lastGigAt > NoGigLimit)
            return L($"Nothing wanted swam by at {where} for {NoGigLimit.TotalMinutes:0} minutes; leaving the spearfishing node.");
        return null;
    }

    /// <summary>Leaves the open spearfishing node: every frame until its window (and the game's question) is gone.</summary>
    private void LeaveNode()
    {
        leaveSince ??= DateTime.UtcNow;
        Status = L("Leaving the spearfishing node");
        if (DateTime.UtcNow - leaveSince > LeaveLimit)
        {
            Fail(L("Couldn't leave the spearfishing node; close it, then start again."));
            return;
        }
        LeaveSpear();
    }

    private void LeaveSpear()
    {
        if (ProtectManualGear && (ManualGear || !gear.MayRelease(FishingGear.Spear))) return;
        var confirming = ProtectManualGear && SpearGame.AbandonAsked;
        if (spear.Leave() && ProtectManualGear) gear.LeavingSpear(DateTime.UtcNow, confirming);
    }

    /// <summary>"Ichimonji", "Ichimonji and Snailfish", "Ichimonji, Snailfish and Garden Eel".</summary>
    private string Names(IReadOnlyList<FishInfo> fish)
    {
        var names = fish.Select(f => Name(f.ItemId)).Distinct().ToList();
        return names.Count <= 1 ? names.FirstOrDefault() ?? L("The fish") : L($"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}");
    }
}
