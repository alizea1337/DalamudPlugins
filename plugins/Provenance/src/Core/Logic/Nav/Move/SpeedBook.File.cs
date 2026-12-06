using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The speeds on the PC: a small JSON file of numbers only, by the character's content id and the territory (each speed's
/// value, rides, weight and the ride kept aside). Reading and writing it is <see cref="StoreFile"/>'s (a broken file kept with a
/// <c>.bad</c> suffix, a later or oversized one left alone, an atomic write from a worker). Its warnings are for the debug log.
/// </summary>
public sealed partial class SpeedBook
{
    private const int Format = 1;
    /// <summary>Hundreds of zones for dozens of characters fit many times over.</summary>
    private const int MaxFileBytes = 2 * 1024 * 1024;
    private readonly StoreFile file = new();

    /// <summary>There are changes to save, and the file there may be replaced.</summary>
    public bool Dirty { get { lock (gate) return !file.Preserve && revision != savedRevision; } }

    public static SpeedBook Load(string path, out string? warning)
    {
        var book = new SpeedBook();
        warning = book.file.Load(path, MaxFileBytes, Format, root =>
        {
            if (!root.TryGetProperty("characters", out var characters) || characters.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            return book.Restore(characters);
        }) switch
        {
            StoreFileRead.Mended => L("Unreadable entries in the riding and flying speeds file were passed over."),
            StoreFileRead.UnknownFormat => L("The riding and flying speeds file has an unknown format; it was left in place and the assumed speeds are used."),
            StoreFileRead.TooLarge => L("The riding and flying speeds file is larger than it should be; it was left in place and the assumed speeds are used."),
            StoreFileRead.MovedAside => L("The riding and flying speeds file was unreadable; it was kept with a .bad suffix and the assumed speeds are used."),
            StoreFileRead.LeftInPlace => L("The riding and flying speeds file was unreadable and couldn't be moved aside; it was left in place."),
            StoreFileRead.Unopenable => L("The riding and flying speeds file couldn't be opened; it was left in place."),
            _ => null,
        };
        return book;
    }

    /// <summary>Reads every speed it can (one outside its band is taken at the band's edge); false when an entry was passed over.</summary>
    private bool Restore(JsonElement characters)
    {
        var clean = true;
        lock (gate)
        {
            foreach (var character in characters.EnumerateObject())
            {
                if (!ulong.TryParse(character.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0
                    || character.Value.ValueKind != JsonValueKind.Object)
                {
                    clean = false;
                    continue;
                }
                foreach (var zone in character.Value.EnumerateObject())
                {
                    if (!uint.TryParse(zone.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var territory) || zone.Value.ValueKind != JsonValueKind.Object)
                    {
                        clean = false;
                        continue;
                    }
                    foreach (var kind in new[] { SpeedKind.Ride, SpeedKind.Fly })
                    {
                        if (!zone.Value.TryGetProperty(Key(kind), out var saved)) continue;
                        if (Read(saved, kind, out var entry) is not { } ok) { clean = false; continue; }
                        clean &= ok;
                        entries[(id, territory, kind)] = entry;
                    }
                }
            }
            // Write the file again without what was passed over.
            if (!clean) revision++;
        }
        return clean;
    }

    /// <summary>One saved speed: null when it can't be read; false when it was read but had to be mended (outside its band).</summary>
    private static bool? Read(JsonElement saved, SpeedKind kind, out Entry entry)
    {
        entry = new Entry();
        if (saved.ValueKind != JsonValueKind.Object
            || !Number(saved, "value", out var value) || !Number(saved, "weight", out var weight) || !(weight > 0)
            || !saved.TryGetProperty("rides", out var r) || r.ValueKind != JsonValueKind.Number || !r.TryGetInt32(out var rides) || rides < 0)
            return null;
        var (low, high) = Band(kind);
        var mended = value < low || value > high;
        entry.Value = Math.Clamp(value, low, high);
        entry.Weight = MathF.Min(weight, MostWeight);
        entry.Rides = rides;
        if (Number(saved, "pending", out var pending) && pending >= low && pending <= high && Number(saved, "pendingWeight", out var pendingWeight) && pendingWeight > 0)
        {
            (entry.Pending, entry.PendingWeight) = (pending, MathF.Min(pendingWeight, RideWeighsAtMost));
            // None saved: the ride kept aside was the first (or the file is from before the value was kept, when the speed kept stands in).
            entry.PendingFrom = Number(saved, "pendingFrom", out var from) ? Math.Clamp(from, low, high) : rides <= 1 ? float.NaN : entry.Value;
        }
        return !mended;
    }

    private static bool Number(JsonElement owner, string name, out float value)
    {
        value = float.NaN;
        return owner.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetSingle(out value) && float.IsFinite(value);
    }

    public bool TrySave(string path, out string? warning)
    {
        warning = null;
        if (file.Preserve)
        {
            warning = L("The riding and flying speeds file was left in place (see the earlier line), so nothing was saved.");
            return false;
        }
        try
        {
            return file.Save(path, () =>
            {
                long captured;
                var characters = new SortedDictionary<string, SortedDictionary<string, Dictionary<string, Saved>>>(StringComparer.Ordinal);
                lock (gate)
                {
                    captured = revision;
                    foreach (var ((character, zone, kind), e) in entries)
                    {
                        var id = character.ToString(CultureInfo.InvariantCulture);
                        if (!characters.TryGetValue(id, out var zones)) characters[id] = zones = new(StringComparer.Ordinal);
                        var key = zone.ToString(CultureInfo.InvariantCulture);
                        if (!zones.TryGetValue(key, out var speeds)) zones[key] = speeds = new();
                        var aside = !float.IsNaN(e.Pending);
                        speeds[Key(kind)] = new Saved(e.Value, e.Rides, e.Weight, aside ? e.Pending : null, aside ? e.PendingWeight : null,
                            aside && !float.IsNaN(e.PendingFrom) ? e.PendingFrom : null);
                    }
                }
                var data = new FileData(Format, characters);
                return (stream => JsonSerializer.Serialize(stream, data, Json), () => { lock (gate) savedRevision = captured; });
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warning = L($"The riding and flying speeds file couldn't be saved ({e.GetType().Name}).");
            return false;
        }
    }

    private sealed record Saved(float Value, int Rides, float Weight, float? Pending, float? PendingWeight, float? PendingFrom);
    private sealed record FileData(int V, SortedDictionary<string, SortedDictionary<string, Dictionary<string, Saved>>> Characters);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static string Key(SpeedKind kind) => JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());

    /// <summary>After this returns, nothing from this book replaces the file (the plugin is unloading).</summary>
    public void Close() => file.Close();
}
