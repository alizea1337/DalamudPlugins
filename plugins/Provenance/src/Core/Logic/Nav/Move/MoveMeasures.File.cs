using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The measured values on the PC: a small JSON file of numbers only (each value and its sample count, by the measure's
/// name). A missing file starts from the expected values; a broken one is kept beside with a <c>.bad</c> suffix and
/// replaced; one of an unknown (later) format is left alone and never written over. Saving writes a private temporary
/// file and renames it, from a worker, never on the framework thread. Its warnings are for the debug log.
/// </summary>
public sealed partial class MoveMeasures
{
    private const int Format = 1;
    private const int MaxFileBytes = 64 * 1024;
    private readonly object saveGate = new();
    private readonly object publication = new();
    private volatile bool closed;
    private bool preserveFile;

    /// <summary>There are changes to save, and the file there may be replaced.</summary>
    public bool Dirty { get { lock (gate) return !preserveFile && revision != savedRevision; } }

    public static MoveMeasures Load(string path, out string? warning)
    {
        warning = null;
        var store = new MoveMeasures();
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
                store.preserveFile = true;
                warning = L("The measured movement values file has an unknown format; it was left in place and the expected values are used.");
                return store;
            }
            if (!root.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            if (!store.Restore(values)) warning = L("Unreadable entries in the measured movement values file were passed over.");
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException or FormatException)
        {
            try
            {
                var backup = path + ".bad";
                if (File.Exists(backup)) backup += "." + Guid.NewGuid().ToString("N");
                File.Move(path, backup);
                warning = L("The measured movement values file was unreadable; it was kept with a .bad suffix and the expected values are used.");
            }
            catch (Exception io) when (io is IOException or UnauthorizedAccessException)
            {
                store.preserveFile = true;
                warning = L("The measured movement values file was unreadable and couldn't be moved aside; it was left in place.");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            store.preserveFile = true;
            warning = L("The measured movement values file couldn't be opened; it was left in place.");
        }
        return store;
    }

    /// <summary>Reads each known value (a value outside its band is taken as the band's edge); false when an entry was passed over.</summary>
    private bool Restore(JsonElement saved)
    {
        var names = new Dictionary<string, MoveMeasure>();
        foreach (var what in All) names[Key(what)] = what;
        var clean = true;
        lock (gate)
        {
            foreach (var entry in saved.EnumerateObject())
            {
                // A value a later version measures is left for it.
                if (!names.TryGetValue(entry.Name, out var what)) continue;
                if (entry.Value.ValueKind != JsonValueKind.Object
                    || !entry.Value.TryGetProperty("value", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetSingle(out var value) || !float.IsFinite(value)
                    || !entry.Value.TryGetProperty("count", out var c) || c.ValueKind != JsonValueKind.Number || !c.TryGetInt32(out var count) || count < 0)
                {
                    clean = false;
                    continue;
                }
                var (low, high) = Band(what);
                if (value < low || value > high) clean = false;
                values[(int)what] = Math.Clamp(value, low, high);
                counts[(int)what] = count;
            }
            // Write the file again without what was passed over.
            if (!clean) revision++;
        }
        return clean;
    }

    public bool TrySave(string path, out string? warning)
    {
        warning = null;
        if (preserveFile)
        {
            warning = L("The measured movement values file was left in place (see the earlier line), so nothing was saved.");
            return false;
        }
        lock (saveGate)
        {
            if (closed) return false;
            long captured;
            var entries = new Dictionary<string, Entry>();
            lock (gate)
            {
                captured = revision;
                foreach (var what in All)
                    if (counts[(int)what] > 0) entries[Key(what)] = new Entry(values[(int)what], counts[(int)what]);
            }
            var data = new FileData(Format, entries);
            try
            {
                if (!WriteAtomically(path, stream => JsonSerializer.Serialize(stream, data, Json))) return false;
                lock (gate) savedRevision = captured;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                warning = L($"The measured movement values file couldn't be saved ({e.GetType().Name}).");
                return false;
            }
        }
    }

    private sealed record Entry(float Value, int Count);
    private sealed record FileData(int V, Dictionary<string, Entry> Values);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static string Key(MoveMeasure what) => JsonNamingPolicy.CamelCase.ConvertName(what.ToString());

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

    /// <summary>After this returns, nothing from this store replaces the file (the plugin is unloading).</summary>
    public void Close()
    {
        lock (publication) closed = true;
    }
}
