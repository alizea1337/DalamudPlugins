using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The landings the game wouldn't set the mount down on (<see cref="Trip.RefusedLanding"/>), kept on the PC between sessions: positions
/// only, per territory. What refuses a landing (a crystal's collider hanging over the ground) stays where it is, so a later trip
/// to the same place leaves it out from the start (<see cref="TripVariation.RefusedKnown"/>) instead of finding it out again. At most
/// <see cref="MostPerZone"/> per territory and <see cref="MostInAll"/> in all (the oldest go first), each kept
/// <see cref="ExpiresAfter"/> seconds from its last refusal; a spot only counts once it was refused at least <see cref="Needed"/> times (one bad frame blocks nothing); a game patch (another game version than the file's) forgets them all, since
/// the ground may have changed. A small JSON file read and written as the other movement stores are (<see cref="StoreFile"/>);
/// its warnings are for the debug log. Thread-safe: trips add on the framework thread, the file is written from a worker.
/// </summary>
public sealed class RefusedLandings
{
    /// <summary>Most spots kept for one territory (a starting value: a place has a handful of bad spots at most).</summary>
    public const int MostPerZone = 24;

    /// <summary>Most spots kept in all.</summary>
    public const int MostInAll = 400;

    /// <summary>A refusal is forgotten this long after its last time (fourteen days, in seconds).</summary>
    public const long ExpiresAfter = 14L * 24 * 3600;

    /// <summary>
    /// How often a spot must have been refused before <see cref="Near"/> hands it out: a dismount can fail for a passing reason (lag, a
    /// player standing there), a collider that refuses it does so every time.
    /// </summary>
    public const int Needed = 2;

    /// <summary>A refusal this near another is the same spot (it refreshes that one).</summary>
    public const float Same = 1f;

    private const int Format = 1;
    private const int MaxFileBytes = 256 * 1024;

    private readonly object gate = new();
    private readonly Dictionary<uint, List<Spot>> zones = new();
    private readonly StoreFile file = new();
    private string game = "";
    private long revision;
    private long savedRevision;

    private readonly record struct Spot(float X, float Y, float Z, long At, int Times = 1)
    {
        [JsonIgnore]
        public Vector3 Position => new(X, Y, Z);
    }

    private sealed record FileData(int V, string Game, Dictionary<string, Spot[]> Zones);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>How many spots are kept.</summary>
    public int Count { get { lock (gate) return zones.Values.Sum(z => z.Count); } }

    /// <summary>There are changes to save, and the file there may be replaced.</summary>
    public bool Dirty { get { lock (gate) return !file.Preserve && revision != savedRevision; } }

    /// <summary>Notes a landing the game refused at <paramref name="now"/> (Unix seconds).</summary>
    public void Add(uint territory, Vector3 spot, long now)
    {
        if (territory == 0 || !Finite(spot)) return;
        lock (gate)
        {
            Insert(territory, new Spot(spot.X, spot.Y, spot.Z, now), counting: true);
            revision++;
        }
    }

    /// <summary>The refused landings in <paramref name="territory"/> within <paramref name="reach"/> of <paramref name="goal"/> (across), not expired.</summary>
    public Vector3[] Near(uint territory, Vector3 goal, float reach, long now)
    {
        lock (gate)
        {
            if (!zones.TryGetValue(territory, out var spots)) return Array.Empty<Vector3>();
            return spots.Where(s => s.Times >= Needed && !Expired(s, now) && Vector2.Distance(new Vector2(s.X, s.Z), new Vector2(goal.X, goal.Z)) <= reach)
                .Select(s => s.Position).ToArray();
        }
    }

    private static bool Expired(Spot s, long now) => now - s.At > ExpiresAfter;

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private void Insert(uint territory, Spot spot, bool counting = false)
    {
        if (!zones.TryGetValue(territory, out var spots)) zones[territory] = spots = new();
        var same = spots.FindIndex(s => Vector3.Distance(s.Position, spot.Position) < Same);
        if (same >= 0)
        {
            if (counting) spot = spot with { Times = spots[same].Times + 1 };
            spots.RemoveAt(same);
        }
        spots.Add(spot);
        if (spots.Count > MostPerZone) spots.RemoveAt(Oldest(spots));
        while (zones.Values.Sum(z => z.Count) > MostInAll)
        {
            var oldest = zones.Where(z => z.Value.Count > 0).MinBy(z => z.Value[Oldest(z.Value)].At);
            oldest.Value.RemoveAt(Oldest(oldest.Value));
            if (oldest.Value.Count == 0) zones.Remove(oldest.Key);
        }
    }

    private static int Oldest(List<Spot> spots)
    {
        var at = 0;
        for (var i = 1; i < spots.Count; i++) if (spots[i].At < spots[at].At) at = i;
        return at;
    }

    public static RefusedLandings Load(string path, string gameVersion, long now, out string? warning)
    {
        var store = new RefusedLandings { game = gameVersion };
        warning = store.file.Load(path, MaxFileBytes, Format, root => store.Restore(root, gameVersion, now)) switch
        {
            StoreFileRead.Mended => L("Unreadable entries in the refused landings file were passed over."),
            StoreFileRead.UnknownFormat => L("The refused landings file has an unknown format; it was left in place and nothing is kept from it."),
            StoreFileRead.TooLarge => L("The refused landings file is larger than it should be; it was left in place and nothing is kept from it."),
            StoreFileRead.MovedAside => L("The refused landings file was unreadable; it was kept with a .bad suffix."),
            StoreFileRead.LeftInPlace => L("The refused landings file was unreadable and couldn't be moved aside; it was left in place."),
            StoreFileRead.Unopenable => L("The refused landings file couldn't be opened; it was left in place."),
            _ => null,
        };
        return store;
    }

    /// <summary>Reads what it can; false when something was passed over, expired or forgotten (the file is then written again).</summary>
    private bool Restore(JsonElement root, string gameVersion, long now)
    {
        var clean = true;
        var saved = root.TryGetProperty("game", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString() ?? "" : "";
        if (!root.TryGetProperty("zones", out var savedZones) || savedZones.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        // Another game version (a patch): the ground may have changed, so nothing is kept. A version that couldn't be read keeps all.
        if (game.Length == 0) game = saved;
        var patched = gameVersion.Length != 0 && saved.Length != 0 && saved != gameVersion;
        lock (gate)
        {
            foreach (var zone in savedZones.EnumerateObject())
            {
                if (!uint.TryParse(zone.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var territory) || territory == 0
                    || zone.Value.ValueKind != JsonValueKind.Array) { clean = false; continue; }
                foreach (var entry in zone.Value.EnumerateArray())
                {
                    if (!Number(entry, "x", out var x) || !Number(entry, "y", out var y) || !Number(entry, "z", out var z)
                        || !entry.TryGetProperty("at", out var at) || at.ValueKind != JsonValueKind.Number || !at.TryGetInt64(out var time)
                        || time < 0 || time > now + ExpiresAfter) { clean = false; continue; }
                    // A file from before the count existed holds spots refused once.
                    var times = entry.TryGetProperty("times", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var n) && n is >= 1 and < 1000 ? n : 1;
                    var spot = new Spot(x, y, z, time, times);
                    if (patched || Expired(spot, now)) { clean = false; continue; }
                    Insert(territory, spot);
                }
            }
            if (!clean) revision++;
        }
        return clean;
    }

    private static bool Number(JsonElement owner, string name, out float value)
    {
        value = float.NaN;
        return owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number
            && e.TryGetSingle(out value) && float.IsFinite(value);
    }

    public bool TrySave(string path, out string? warning)
    {
        warning = null;
        if (file.Preserve)
        {
            warning = L("The refused landings file was left in place (see the earlier line), so nothing was saved.");
            return false;
        }
        try
        {
            return file.Save(path, () =>
            {
                long captured;
                Dictionary<string, Spot[]> data;
                lock (gate)
                {
                    captured = revision;
                    data = zones.Where(z => z.Value.Count > 0)
                        .ToDictionary(z => z.Key.ToString(CultureInfo.InvariantCulture), z => z.Value.ToArray());
                }
                var all = new FileData(Format, game, data);
                return (stream => JsonSerializer.Serialize(stream, all, Json), () => { lock (gate) savedRevision = captured; });
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warning = L($"The refused landings file couldn't be saved ({e.GetType().Name}).");
            return false;
        }
    }

    /// <summary>After this returns, nothing from this store replaces the file (the plugin is unloading).</summary>
    public void Close() => file.Close();
}
