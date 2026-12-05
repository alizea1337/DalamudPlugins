using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

public sealed partial class LearnedStuck
{
    private const int Format = 1;
    private const int MaxFileBytes = 512 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter<StuckCause>(), new JsonStringEnumConverter<StuckAttempt>() },
    };

    private sealed record FileData(int V, string GameVersion, Dictionary<uint, StuckSpot[]> Zones);
    private string version = "";
    private bool preserveFile;
    private readonly object saveGate = new();
    private readonly object publication = new();
    private volatile bool closed;

    public static LearnedStuck Load(string path, string gameVersion, long now, out string? warning)
    {
        warning = null;
        var store = new LearnedStuck { version = gameVersion };
        try
        {
            FileData data;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (file.Length > MaxFileBytes) throw new InvalidDataException();
                using var doc = JsonDocument.Parse(file);
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var number))
                    throw new InvalidDataException();
                if (number != Format)
                {
                    store.preserveFile = true;
                    warning = L("The learned stuck file uses an unknown format. It was left in place.");
                    return store;
                }
                data = doc.RootElement.Deserialize<FileData>(Json) ?? throw new InvalidDataException();
            }
            if (data.Zones == null || data.GameVersion == null) throw new InvalidDataException();
            store.Restore(data, now, out warning);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            // A damaged file can still be examined. Only write a replacement when the original is safe.
            try
            {
                var backup = path + ".bad";
                if (File.Exists(backup)) backup += "." + Guid.NewGuid().ToString("N");
                File.Move(path, backup);
                warning = L("The learned stuck file was unreadable. The original was kept with a .bad suffix.");
            }
            catch (Exception io) when (io is IOException or UnauthorizedAccessException)
            {
                store.preserveFile = true;
                warning = L("The learned stuck file could not be backed up. It was left in place.");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            store.preserveFile = true;
            warning = L("The learned stuck file could not be opened. It was left in place.");
        }
        return store;
    }

    private void Restore(FileData data, long now, out string? warning)
    {
        if (string.IsNullOrEmpty(version)) version = data.GameVersion;
        var changedVersion = data.GameVersion != version;
        var patch = changedVersion && data.GameVersion.Length != 0;
        var invalid = 0;
        var kept = new List<(uint Zone, StuckSpot Spot)>();
        foreach (var (zone, spots) in data.Zones)
        {
            if (zone == 0 || spots == null) { invalid++; continue; }
            foreach (var original in spots)
            {
                if (original == null || !Valid(original)) { invalid++; continue; }
                var s = original;
                if (s.Last > now)
                {
                    if (!ValidTime(now)) { invalid++; continue; }
                    var shift = s.Last - now;
                    s = s with { First = s.First - shift, Previous = s.Previous - shift, Third = s.Third - shift, Last = now };
                    if (!Valid(s)) { invalid++; continue; }
                    revision++;
                }
                if (patch) s = s.Reduce(s.Count / 2) with { PatchAged = true };
                if (s.Count > 0 && !s.Expired(now)) kept.Add((zone, s));
                else revision++;
            }
        }
        // Keep the newest even if the saved array was out of order or over either limit.
        foreach (var (zone, s) in kept.OrderBy(entry => entry.Spot.Last))
        {
            if (!zones.TryGetValue(zone, out var spots)) zones.Add(zone, spots = new());
            var duplicate = spots.FindIndex(old => old.Position == s.Position && old.Heading == s.Heading && old.Link == s.Link);
            if (duplicate >= 0)
            {
                spots[duplicate] = s;
                invalid++;
                continue;
            }
            spots.Add(s);
            Trim(spots);
        }
        if (zones.Values.Sum(s => s.Count) != kept.Count || changedVersion || invalid != 0) revision++;
        warning = invalid == 0 ? null : L("Invalid records in the learned stuck file were skipped.");
    }

    private static bool Valid(StuckSpot s) =>
        ValidPosition(s.Position) && float.IsFinite(s.Heading) && MathF.Abs(s.Heading) <= MathF.PI &&
        s.Cause is StuckCause.NoHeadway or StuckCause.BlockedWhereOpen && Enum.IsDefined(s.Tried) &&
        s.Count > 0 && ValidTime(s.First) && ValidTime(s.Last) && s.First <= s.Last &&
        (s.Previous is not { } recent || (s.Count >= 2 && recent >= s.First && recent <= s.Last)) &&
        (s.Third is not { } third || (s.Count >= 3 && third >= s.First && third <= s.Previous));

    public bool TrySave(string path, out string? warning)
    {
        warning = null;
        if (preserveFile)
        {
            warning = L("The existing learned stuck file was left in place.");
            return false;
        }

        lock (saveGate)
        {
            if (closed) return false;
            long captured;
            FileData data;
            lock (gate)
            {
                captured = revision;
                data = new(Format, version, zones.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()));
            }
            try
            {
                if (!WriteAtomically(path, stream => JsonSerializer.Serialize(stream, data, Json))) return false;
                lock (gate) savedRevision = captured;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                warning = L("The learned stuck file could not be saved.");
                return false;
            }
        }
    }

    /// <summary>Writing a private temporary file can outlive unloading. Only its final rename shares a lock with Close.</summary>
    internal bool WriteAtomically(string path, Action<Stream> write)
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

    /// <summary>After this returns no writer from this instance can replace the live file.</summary>
    public void Close()
    {
        lock (publication) closed = true;
    }
}
