using System;
using System.IO;
using System.Text.Json;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>How reading a store's file went; each store says it in its own words.</summary>
public enum StoreFileRead : byte
{
    /// <summary>No file yet: the store starts from its starting values.</summary>
    Missing,
    /// <summary>Read in full.</summary>
    Read,
    /// <summary>Read, with entries passed over or mended (the file is written again without them).</summary>
    Mended,
    /// <summary>A later version's format: left in place, never written over.</summary>
    UnknownFormat,
    /// <summary>Larger than any real file: left in place, never written over (moving it aside would lose what it holds).</summary>
    TooLarge,
    /// <summary>Unreadable: kept beside with a <c>.bad</c> suffix, and replaced.</summary>
    MovedAside,
    /// <summary>Unreadable and couldn't be moved aside: left in place, never written over.</summary>
    LeftInPlace,
    /// <summary>Couldn't be opened: left in place, never written over.</summary>
    Unopenable,
}

/// <summary>
/// The file one of the movement stores (<see cref="MoveMeasures"/>, <see cref="SpeedBook"/>) keeps on the PC: the way it is read
/// (a missing file starts afresh, a broken one is kept with a <c>.bad</c> suffix, one of a later format or too large is left alone
/// and never written over) and the way it is written (a private temporary file renamed over it, from a worker, never after
/// <see cref="Close"/>). What goes in the file is the store's.
/// </summary>
public sealed class StoreFile
{
    private readonly object saveGate = new();
    private readonly object publication = new();
    private volatile bool closed;

    /// <summary>The file there is left as it is: never written over.</summary>
    public bool Preserve { get; private set; }

    /// <summary>
    /// Reads the file: its root must be an object whose <c>v</c> is <paramref name="format"/>; <paramref name="restore"/> takes the root,
    /// returns false when it passed entries over, and throws <see cref="InvalidDataException"/> when the file is broken.
    /// </summary>
    public StoreFileRead Load(string path, int maxBytes, int format, Func<JsonElement, bool> restore)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length > maxBytes)
            {
                Preserve = true;
                return StoreFileRead.TooLarge;
            }
            using var doc = JsonDocument.Parse(file);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var v) || !v.TryGetInt32(out var version))
                throw new InvalidDataException();
            if (version != format)
            {
                Preserve = true;
                return StoreFileRead.UnknownFormat;
            }
            return restore(root) ? StoreFileRead.Read : StoreFileRead.Mended;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return StoreFileRead.Missing;
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException or FormatException)
        {
            try
            {
                var backup = path + ".bad";
                if (File.Exists(backup)) backup += "." + Guid.NewGuid().ToString("N");
                File.Move(path, backup);
                return StoreFileRead.MovedAside;
            }
            catch (Exception io) when (io is IOException or UnauthorizedAccessException)
            {
                Preserve = true;
                return StoreFileRead.LeftInPlace;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Preserve = true;
            return StoreFileRead.Unopenable;
        }
    }

    /// <summary>
    /// Writes the file: <paramref name="capture"/> takes the store's data under the save lock (one save at a time, in order) and gives
    /// back how to write it and what to do once it is written. False when closed; an I/O error is the caller's to word.
    /// </summary>
    public bool Save(string path, Func<(Action<Stream> Write, Action Saved)> capture)
    {
        lock (saveGate)
        {
            if (closed) return false;
            var (write, saved) = capture();
            if (!WriteAtomically(path, write)) return false;
            saved();
            return true;
        }
    }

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

    /// <summary>After this returns, nothing replaces the file (the plugin is unloading).</summary>
    public void Close()
    {
        lock (publication) closed = true;
    }
}
