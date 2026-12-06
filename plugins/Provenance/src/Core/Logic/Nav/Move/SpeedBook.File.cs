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
/// value, rides, weight and the ride kept aside). A missing file starts from the assumed speeds; a broken one is kept beside
/// with a <c>.bad</c> suffix and replaced; one of an unknown (later) format is left alone and never written over. Saving writes
/// a private temporary file and renames it, from a worker, never on the framework thread. Its warnings are for the debug log.
/// </summary>
public sealed partial class SpeedBook
{
    private const int Format = 1;
    /// <summary>Hundreds of zones for dozens of characters fit many times over.</summary>
    private const int MaxFileBytes = 2 * 1024 * 1024;
    private readonly object saveGate = new();
    private readonly object publication = new();
    private volatile bool closed;
    private bool preserveFile;

    /// <summary>There are changes to save, and the file there may be replaced.</summary>
    public bool Dirty { get { lock (gate) return !preserveFile && revision != savedRevision; } }

    public static SpeedBook Load(string path, out string? warning)
    {
        warning = null;
        var book = new SpeedBook();
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length > MaxFileBytes) throw new InvalidDataException();
            using var doc = JsonDocument.Parse(file);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var v) || !v.TryGetInt32(out var format))
                throw new InvalidDataException();
            if (format != Format)
            {
                book.preserveFile = true;
                warning = L("The riding and flying speeds file has an unknown format; it was left in place and the assumed speeds are used.");
                return book;
            }
            if (!root.TryGetProperty("characters", out var characters) || characters.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            if (!book.Restore(characters)) warning = L("Unreadable entries in the riding and flying speeds file were passed over.");
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException or FormatException)
        {
            try
            {
                var backup = path + ".bad";
                if (File.Exists(backup)) backup += "." + Guid.NewGuid().ToString("N");
                File.Move(path, backup);
                warning = L("The riding and flying speeds file was unreadable; it was kept with a .bad suffix and the assumed speeds are used.");
            }
            catch (Exception io) when (io is IOException or UnauthorizedAccessException)
            {
                book.preserveFile = true;
                warning = L("The riding and flying speeds file was unreadable and couldn't be moved aside; it was left in place.");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            book.preserveFile = true;
            warning = L("The riding and flying speeds file couldn't be opened; it was left in place.");
        }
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
            (entry.Pending, entry.PendingWeight) = (pending, MathF.Min(pendingWeight, RideWeighsAtMost));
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
        if (preserveFile)
        {
            warning = L("The riding and flying speeds file was left in place (see the earlier line), so nothing was saved.");
            return false;
        }
        lock (saveGate)
        {
            if (closed) return false;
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
                    speeds[Key(kind)] = new Saved(e.Value, e.Rides, e.Weight, float.IsNaN(e.Pending) ? null : e.Pending, float.IsNaN(e.Pending) ? null : e.PendingWeight);
                }
            }
            var data = new FileData(Format, characters);
            try
            {
                if (!WriteAtomically(path, stream => JsonSerializer.Serialize(stream, data, Json))) return false;
                lock (gate) savedRevision = captured;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                warning = L($"The riding and flying speeds file couldn't be saved ({e.GetType().Name}).");
                return false;
            }
        }
    }

    private sealed record Saved(float Value, int Rides, float Weight, float? Pending, float? PendingWeight);
    private sealed record FileData(int V, SortedDictionary<string, SortedDictionary<string, Dictionary<string, Saved>>> Characters);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static string Key(SpeedKind kind) => JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());

    private bool WriteAtomically(string path, Action<Stream> write)
    {
        if (closed) return false;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                write(stream);
            lock (publication)
            {
                if (closed) return false;
                File.Move(temp, path, overwrite: true);
                return true;
            }
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>After this returns, nothing from this book replaces the file (the plugin is unloading).</summary>
    public void Close()
    {
        lock (publication) closed = true;
    }
}
