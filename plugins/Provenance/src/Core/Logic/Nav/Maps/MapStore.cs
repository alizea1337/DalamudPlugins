using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>Where zones' saved maps are kept: one file per zone, by territory.</summary>
public interface IMapStore
{
    /// <summary>The saved map of a zone to read, or null when there is none (or it can't be opened). The caller closes it.</summary>
    Stream? Open(uint territory);

    /// <summary>Replaces the zone's saved map with what <paramref name="write"/> writes, whole or not at all.</summary>
    void Save(uint territory, Action<Stream> write);

    /// <summary>Removes every saved map; how many files couldn't be deleted (locked, or no access).</summary>
    int Clear();

    /// <summary>How many zones are saved and how many bytes they take, as last known: never waits for a save.</summary>
    (int Zones, long Bytes) Size();

    /// <summary>Nothing is saved after this (Provenance is unloading): a save still under way is let go, later ones do nothing.</summary>
    void Close();
}

/// <summary>
/// Saved maps in a folder (Provenance's own config folder in game): <c>zone-&lt;territory&gt;.pmap</c>. A file is written
/// under a name of its own first (<c>.&lt;random&gt;.tmp</c>, so two stores, say a reloaded plugin's and the one it
/// replaced, never write into the same file) and then put in place, so a crash or a full disk never leaves half a
/// file. The sizes are kept in memory and updated after each save, so asking for them never touches the disk. Safe to
/// use from several threads.
/// </summary>
public sealed class FolderMapStore : IMapStore
{
    private const string Extension = ".pmap";
    private readonly string folder;
    private readonly object gate = new();
    private readonly object sizesGate = new();
    private Dictionary<uint, long>? sizes;
    private volatile bool closed;

    public FolderMapStore(string folder) => this.folder = folder;

    private string PathOf(uint territory) => Path.Combine(folder, $"zone-{territory}{Extension}");

    public Stream? Open(uint territory)
    {
        try
        {
            var path = PathOf(territory);
            return File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(uint territory, Action<Stream> write)
    {
        if (closed) return;
        lock (gate)
        {
            if (closed) return;
            Directory.CreateDirectory(folder);
            var path = PathOf(territory);
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                    write(file);
                if (closed) return;
                File.Move(temporary, path, overwrite: true);
                var length = new FileInfo(path).Length;
                lock (sizesGate) (sizes ??= Scan())[territory] = length;
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }

    public int Clear()
    {
        var left = 0;
        lock (gate)
        {
            if (Directory.Exists(folder))
                foreach (var file in Directory.GetFiles(folder, "zone-*" + Extension).Concat(Directory.GetFiles(folder, "zone-*" + Extension + ".*.tmp")))
                {
                    try { File.Delete(file); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { left++; }
                }
            lock (sizesGate) sizes = Scan();
        }
        return left;
    }

    public (int Zones, long Bytes) Size()
    {
        lock (sizesGate)
        {
            sizes ??= Scan();
            return (sizes.Count, sizes.Values.Sum());
        }
    }

    public void Close() => closed = true;

    /// <summary>The sizes as the folder has them (once, the first time they are asked for, and after clearing).</summary>
    private Dictionary<uint, long> Scan()
    {
        var found = new Dictionary<uint, long>();
        try
        {
            if (!Directory.Exists(folder)) return found;
            foreach (var file in Directory.GetFiles(folder, "zone-*" + Extension))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (uint.TryParse(name.AsSpan(5), out var territory)) found[territory] = new FileInfo(file).Length;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return found;
    }
}
