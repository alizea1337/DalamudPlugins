using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>
/// The measured values on the PC: a small JSON file of numbers only (each value and its sample count, by the measure's
/// name). Reading and writing it is <see cref="StoreFile"/>'s (a broken file kept with a <c>.bad</c> suffix, a later or
/// oversized one left alone, an atomic write from a worker). Its warnings are for the debug log.
/// </summary>
public sealed partial class MoveMeasures
{
    private const int Format = 1;
    private const int MaxFileBytes = 64 * 1024;
    private readonly StoreFile file = new();

    /// <summary>There are changes to save, and the file there may be replaced.</summary>
    public bool Dirty { get { lock (gate) return !file.Preserve && revision != savedRevision; } }

    public static MoveMeasures Load(string path, out string? warning)
    {
        var store = new MoveMeasures();
        warning = store.file.Load(path, MaxFileBytes, Format, root =>
        {
            if (!root.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            return store.Restore(values);
        }) switch
        {
            StoreFileRead.Mended => L("Unreadable entries in the measured movement values file were passed over."),
            StoreFileRead.UnknownFormat => L("The measured movement values file has an unknown format; it was left in place and the expected values are used."),
            StoreFileRead.TooLarge => L("The measured movement values file is larger than it should be; it was left in place and the expected values are used."),
            StoreFileRead.MovedAside => L("The measured movement values file was unreadable; it was kept with a .bad suffix and the expected values are used."),
            StoreFileRead.LeftInPlace => L("The measured movement values file was unreadable and couldn't be moved aside; it was left in place."),
            StoreFileRead.Unopenable => L("The measured movement values file couldn't be opened; it was left in place."),
            _ => null,
        };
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
        if (file.Preserve)
        {
            warning = L("The measured movement values file was left in place (see the earlier line), so nothing was saved.");
            return false;
        }
        try
        {
            return file.Save(path, () =>
            {
                long captured;
                var entries = new Dictionary<string, Entry>();
                lock (gate)
                {
                    captured = revision;
                    foreach (var what in All)
                        if (counts[(int)what] > 0) entries[Key(what)] = new Entry(values[(int)what], counts[(int)what]);
                }
                var data = new FileData(Format, entries);
                return (stream => JsonSerializer.Serialize(stream, data, Json), () => { lock (gate) savedRevision = captured; });
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warning = L($"The measured movement values file couldn't be saved ({e.GetType().Name}).");
            return false;
        }
    }

    private sealed record Entry(float Value, int Count);
    private sealed record FileData(int V, Dictionary<string, Entry> Values);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static string Key(MoveMeasure what) => JsonNamingPolicy.CamelCase.ConvertName(what.ToString());

    /// <summary>After this returns, nothing from this store replaces the file (the plugin is unloading).</summary>
    public void Close() => file.Close();
}
