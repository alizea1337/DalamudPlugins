using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Serialization;

namespace Provenance.Core.Logic.Nav.Move;

public enum StuckAttempt : byte { StepAside, Jump, Drop }

/// <summary>A grounded failure, or a failed link with its own id. Times are Unix seconds.
/// The three most recent failures suffice to tell whether three fell in the last week.</summary>
public sealed record StuckSpot(float X, float Y, float Z, float Heading, StuckCause Cause, int Count,
    long First, long Last, uint Link = 0, StuckAttempt Tried = StuckAttempt.StepAside)
{
    internal const long Week = 7 * 86400;
    public long? Previous { get; init; }
    public long? Third { get; init; }
    public bool PatchAged { get; init; }
    [JsonIgnore] public Vector3 Position => new(X, Y, Z);
    public bool Repeated(long now) => Count >= 3 && Third is { } at && now >= Last && now - at <= Week;
    internal bool Expired(long now) => now >= Last && now - Last >= (PatchAged ? Week : 2 * Week);

    // Healing retires the oldest failures first. When fewer than three remain, discard their excess timestamps too.
    internal StuckSpot Reduce(int count) => this with
    {
        Count = count, Previous = count >= 2 ? Previous : null, Third = count >= 3 ? Third : null,
    };
}

/// <summary>Copies immutable spot records for map searches. All mutation and snapshot copying share a short lock.</summary>
public sealed partial class LearnedStuck
{
    private const int ZoneLimit = 64;
    private const int TotalLimit = 512;
    private readonly object gate = new();
    private readonly Dictionary<uint, List<StuckSpot>> zones = new();
    private long revision;
    private long savedRevision;

    /// <summary>There are changes to save and the original file can safely be replaced.</summary>
    public bool Dirty { get { lock (gate) return !preserveFile && revision != savedRevision; } }

    public StuckSpot[] For(uint zone, long now)
    {
        lock (gate)
        {
            if (!zones.TryGetValue(zone, out var spots)) return [];
            if (spots.RemoveAll(s => s.Expired(now)) != 0) revision++;
            if (spots.Count != 0) return spots.ToArray();
            zones.Remove(zone);
            return [];
        }
    }

    public bool Fail(uint zone, Vector3 position, float heading, StuckCause cause, long now, uint link = 0,
        StuckAttempt tried = StuckAttempt.StepAside)
    {
        if (zone == 0 || !ValidPosition(position) || !float.IsFinite(heading) || !ValidTime(now) ||
            cause is not (StuckCause.NoHeadway or StuckCause.BlockedWhereOpen) || !Enum.IsDefined(tried)) return false;
        heading = Heading.Wrap(heading);
        lock (gate)
        {
            foreach (var entry in zones.ToArray())
            {
                if (entry.Value.RemoveAll(s => s.Expired(now)) != 0) revision++;
                if (entry.Value.Count == 0) zones.Remove(entry.Key);
            }

            if (!zones.TryGetValue(zone, out var spots)) zones.Add(zone, spots = new());
            var nearest = -1;
            var distance = 1.5f * 1.5f;
            for (var i = 0; i < spots.Count; i++)
            {
                var s = spots[i];
                var squared = Vector3.DistanceSquared(position, s.Position);
                if (s.Link == link && squared <= distance && MathF.Abs(Heading.Wrap(heading - s.Heading)) <= MathF.PI / 2)
                    (nearest, distance) = (i, squared);
            }

            if (nearest >= 0)
            {
                var s = spots[nearest];
                if (now < s.Last) return false;
                var count = s.Count == int.MaxValue ? s.Count : s.Count + 1;
                var centre = s.Position + (position - s.Position) / count;
                spots[nearest] = s with
                {
                    X = Round(centre.X), Y = Round(centre.Y), Z = Round(centre.Z), Count = count, Last = now,
                    Previous = s.Last, Third = s.Previous, PatchAged = false, Tried = tried,
                    Cause = cause == StuckCause.BlockedWhereOpen ? cause : s.Cause,
                };
            }
            else
            {
                spots.Add(new(Round(position.X), Round(position.Y), Round(position.Z), heading, cause, 1, now, now, link, tried));
                Trim(spots);
            }
            revision++;
            return true;
        }
    }

    internal bool Passed(uint zone, StuckSpot snapshot, long now)
    {
        lock (gate)
        {
            if (!zones.TryGetValue(zone, out var spots) || now < snapshot.Last || snapshot.Expired(now)) return false;
            var at = spots.IndexOf(snapshot);
            if (at < 0) return false;
            if (snapshot.Count > 1) spots[at] = snapshot.Reduce(snapshot.Count - 1);
            else spots.RemoveAt(at);
            if (spots.Count == 0) zones.Remove(zone);
            revision++;
            return true;
        }
    }

    private void Trim(List<StuckSpot> spots)
    {
        if (spots.Count > ZoneLimit) spots.Remove(spots.MinBy(s => s.Last)!);
        if (zones.Values.Sum(list => list.Count) <= TotalLimit) return;
        var oldest = zones.MinBy(pair => pair.Value.Min(s => s.Last));
        oldest.Value.Remove(oldest.Value.MinBy(s => s.Last)!);
        if (oldest.Value.Count == 0) zones.Remove(oldest.Key);
    }

    internal static bool ValidTime(long now) => now is >= 0 and <= 253402300799L;
    internal static bool ValidPosition(Vector3 p) => MathF.Abs(p.X) <= ZoneScene.WorldLimit && MathF.Abs(p.Y) <= ZoneScene.WorldLimit && MathF.Abs(p.Z) <= ZoneScene.WorldLimit;
    private static float Round(float coord) => MathF.Round(coord, 1, MidpointRounding.AwayFromZero);
}
