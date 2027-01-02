using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Timing;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Gathering;

internal enum SpotArrival { WaitForNode, Approach, Empty, Unreachable }

/// <summary>Availability of individual timed node groups on the current character and world.</summary>
internal sealed class TimedNodeWindows
{
    private readonly Dictionary<(uint Territory, uint Base, uint Mask), DateTimeOffset> resumeAt = new();
    private sealed class Sweep(DateTimeOffset close)
    {
        public readonly DateTimeOffset Close = close;
        public readonly HashSet<GatheringSpot> Empty = new();
        public readonly HashSet<GatheringSpot> Failed = new();
        public string? Failure;
        public bool Confirming;
    }

    private readonly Dictionary<(uint Territory, uint Base, uint Mask), Sweep> sweeps = new();
    private (ulong Character, uint World) owner;

    // Give each wanted slot a turn before repeating one. When swings are scarce, finish the shortest line first.
    public static uint PickItem(IEnumerable<(uint Item, int Left, int Yield)> wanted, IReadOnlySet<uint> tried, uint current)
        => wanted.Where(s => s.Left > 0).OrderBy(s => tried.Contains(s.Item))
            .ThenBy(s => (s.Left - 1) / Math.Max(1, s.Yield)).ThenByDescending(s => s.Item == current)
            .Select(s => s.Item).FirstOrDefault();

    public bool SetCharacter(ulong character, uint world)
    {
        if (owner == (character, world)) return false;
        owner = (character, world);
        resumeAt.Clear();
        sweeps.Clear();
        return true;
    }

    // A survey can look ahead without expiring the current character's actual cooldown.
    public DateTimeOffset? DeferredUntil(uint territory, uint group, uint mask)
        => resumeAt.TryGetValue((territory, group, mask), out var resume) ? resume : null;

    /// <summary>For a new trip, allow for the fastest approach and opening time. Never retire
    /// a live cooldown by asking about a future arrival. An approved early departure may set out before
    /// opening. A visit already under way uses the current window without charging for the trip again.</summary>
    public TimeSpan? TripWait(TimedNodeSite site, DateTimeOffset now, uint here, Vector3? position,
        bool onVisit = false, DateTimeOffset? opensAhead = null)
    {
        var deferred = DeferredUntil(site.TerritoryId, site.BaseId, site.Mask);
        if (opensAhead > now && !(deferred > opensAhead)) return TimeSpan.Zero;
        if (onVisit) return Wait(site.TerritoryId, site.BaseId, site.Mask, now);
        return NodeWindow.Reachable(site.Mask, now, site.FastestTrip(here, position), deferred)?.Wait;
    }

    public TimeSpan? Wait(uint territory, uint group, uint mask, DateTimeOffset now)
    {
        var key = (territory, group, mask);
        if (!resumeAt.TryGetValue(key, out var resume)) return Eorzea.UntilOpen(mask, now);
        if (now < resume && Eorzea.UntilOpen(mask, resume) is { } delay) return resume - now + delay;
        resumeAt.Remove(key);
        return Eorzea.UntilOpen(mask, now);
    }

    /// <summary>What the gatherer waits for with every node closed: the one that opens first, and when.</summary>
    /// <param name="closed">Each closed node still needed, and how long until it opens (null: not at all).</param>
    /// <param name="gaveUp">Another node was given up on for a while: said after the countdown, not in place of it.</param>
    public static string WaitingText(IEnumerable<(uint Item, TimeSpan? Opens)> closed, Func<uint, string> name, bool gaveUp)
    {
        var retry = gaveUp ? L("Gave up on a node for a while; trying it again soon") : null;
        if (closed.Where(c => c.Opens != null).OrderBy(c => c.Opens).FirstOrDefault() is not { Opens: { } opens, Item: var item })
            return retry ?? L("No node is up right now");
        var wait = L($"Waiting for {name(item)}: its node opens in {(opens.TotalSeconds < 60 ? L("under a minute") : CompactText.Span(opens))}");
        // German minutes end in a full stop of their own ("7 Min.").
        return retry == null ? wait : $"{wait.TrimEnd('.')}. {retry}";
    }

    // The log can award credit while the gathering action is still ending. Keep the original site,
    // opening and owner until the handover confirms the node actually closed.
    public Action? HarvestOnClose(GatherPoint? site, DateTimeOffset? openedAt, bool finalSwing)
    {
        if (!finalSwing || site is not { OncePerWindow: true } || openedAt is not { } opened) return null;
        var who = owner;
        return () =>
        {
            if (owner == who) Harvested(site.TerritoryId, site.BaseId, site.Mask, opened);
        };
    }

    // At the end of this opening the sheet supplies the next opening, including windows across midnight.
    public void Harvested(uint territory, uint group, uint mask, DateTimeOffset opened)
    {
        if (mask == Eorzea.AllHours || !Eorzea.IsUp(mask, opened)) return;
        resumeAt[(territory, group, mask)] = Closing(mask, opened);
        sweeps.Remove((territory, group, mask));
    }

    private static DateTimeOffset Closing(uint mask, DateTimeOffset opened)
    {
        var close = opened.ToUnixTimeMilliseconds() + (long)Math.Round(Eorzea.UpFor(mask, opened).TotalMilliseconds);
        return DateTimeOffset.FromUnixTimeMilliseconds(close);
    }

    /// <summary>When the opening under way closes, or the coming one while the node is away.</summary>
    public static DateTimeOffset Closes(uint mask, DateTimeOffset now)
    {
        // Match Eorzea's millisecond clock.
        if (Eorzea.UntilOpen(mask, now) is { } wait && wait > TimeSpan.Zero)
            now = now.AddMilliseconds(Math.Round(wait.TotalMilliseconds));
        return Closing(mask, now);
    }

    /// <summary>Whether a planned visit only waits for a group's rest to end, in a window that is open now.</summary>
    public static bool IsRecheck(uint mask, DateTimeOffset opens, DateTimeOffset now)
        => Eorzea.IsUp(mask, now) && opens < Closes(mask, now);

    private Sweep CurrentSweep(uint territory, uint group, uint mask, DateTimeOffset now)
    {
        var key = (territory, group, mask);
        // Logbook may travel before the opening. Count a failed approach against that window.
        if (!sweeps.TryGetValue(key, out var sweep) || now >= sweep.Close) sweeps[key] = sweep = new(Closes(mask, now));
        return sweep;
    }

    // Both kinds of checked spot leave the search, but only empty observations can confirm depletion.
    public List<GatheringSpot> Remaining(GatherPoint site, IEnumerable<GatheringSpot> spots, Vector3? from, DateTimeOffset now)
    {
        var sweep = CurrentSweep(site.TerritoryId, site.BaseId, site.Mask, now);
        return spots.Where(s => !sweep.Empty.Contains(s) && !AtFailedSpot(sweep, s)).OrderBy(s => from is { } origin ? Vector3.DistanceSquared(origin, s.At) : 0f).ToList();
    }

    public const float NodeHere = 15f;

    public SpotArrival Arrival(GatherPoint site, GatheringSpot spot, DateTimeOffset now, bool reached, float? liveDistance, DateTimeOffset? skippedUntil)
    {
        if (liveDistance.HasValue && skippedUntil > now) return SpotArrival.WaitForNode;
        if (liveDistance < NodeHere) return SpotArrival.Approach;
        return ObserveEmpty(site, spot, now, reached, liveDistance.HasValue) ? SpotArrival.Empty : SpotArrival.Unreachable;
    }

    public void FailedApproach(GatherPoint site, GatheringSpot spot, DateTimeOffset now, string reason)
    {
        var sweep = CurrentSweep(site.TerritoryId, site.BaseId, site.Mask, now);
        sweep.Failed.Add(spot);
        sweep.Failure = reason;
    }

    // Exhausting the spots closes a visit only on an approach failure or a second empty sweep.
    // The first empty sweep gets a short confirmation wait without charging the caller a retry.
    public (bool Closed, string? Failure) FinishSweep(GatherPoint site, DateTimeOffset now)
    {
        if (DeferFailedSweep(site, now) is { } why) return (true, why);
        return (RetryAfterSweep(site.TerritoryId, site.BaseId, site.Mask, now), null);
    }

    // Called after exhausting the recorded spots. Keep this failure out of the scheduler until a fresh
    // opening, even if the gatherer's normal group cooldown is shorter than the rest of this window.
    public string? DeferFailedSweep(GatherPoint site, DateTimeOffset now)
    {
        var key = (site.TerritoryId, site.BaseId, site.Mask);
        if (!sweeps.TryGetValue(key, out var sweep) || now >= sweep.Close || sweep.Failure == null) return null;
        resumeAt[key] = sweep.Close;
        return sweep.Failure;
    }

    // Learned positions merge observations within two yalms. Match a live object to its failed recorded spawn.
    public bool FailedLiveSpot(GatherPoint site, GatheringSpot live, DateTimeOffset now)
        => sweeps.TryGetValue((site.TerritoryId, site.BaseId, site.Mask), out var sweep) && now < sweep.Close
            && AtFailedSpot(sweep, live);

    private static bool AtFailedSpot(Sweep sweep, GatheringSpot spot)
        => sweep.Failed.Any(s => s.Point == spot.Point && Vector3.DistanceSquared(s.At, spot.At) < 4f);

    public bool ObserveEmpty(GatherPoint site, GatheringSpot spot, DateTimeOffset now, bool reached, bool nodeVisible)
    {
        if (!reached || nodeVisible || !Eorzea.IsUp(site.Mask, now)) return false;
        CurrentSweep(site.TerritoryId, site.BaseId, site.Mask, now).Empty.Add(spot);
        return true;
    }

    public bool WasEmpty(GatherPoint site, GatheringSpot spot, DateTimeOffset now)
        => sweeps.TryGetValue((site.TerritoryId, site.BaseId, site.Mask), out var sweep) && now < sweep.Close && sweep.Empty.Contains(spot);

    public static readonly TimeSpan RecheckAfter = TimeSpan.FromSeconds(30);

    // A landing without a readable node is no evidence of depletion. Let other sites go first,
    // including other sources of this item, without shortening an existing rest for a spent node.
    public void RetryUnconfirmed(uint territory, uint group, uint mask, DateTimeOffset now)
    {
        var key = (territory, group, mask);
        var retry = now + RecheckAfter;
        if (resumeAt.GetValueOrDefault(key) < retry) resumeAt[key] = retry;
    }

    public bool RetryAfterSweep(uint territory, uint group, uint mask, DateTimeOffset now)
    {
        if (!Eorzea.IsUp(mask, now)) return false;
        var sweep = CurrentSweep(territory, group, mask, now);
        if (sweep.Failure != null) return false;
        if (sweep.Confirming && mask != Eorzea.AllHours)
        {
            Harvested(territory, group, mask, now);
            return true;
        }
        sweep.Empty.Clear();
        sweep.Confirming = true;
        RetryUnconfirmed(territory, group, mask, now);
        return false;
    }
}
