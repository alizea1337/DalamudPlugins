using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>Where zones' saved maps are kept: one file per zone, by territory.</summary>
public interface IMapStore
{
    /// <summary>The saved map of a zone, or null when there is none (or it can't be read).</summary>
    byte[]? Load(uint territory);

    /// <summary>Replaces the zone's saved map, whole or not at all.</summary>
    void Save(uint territory, byte[] bytes);

    void Delete(uint territory);

    /// <summary>Removes every saved map.</summary>
    void Clear();

    /// <summary>How many zones are saved and how many bytes they take.</summary>
    (int Zones, long Bytes) Size();
}

/// <summary>
/// Saved maps in a folder (Provenance's own config folder in game): <c>zone-&lt;territory&gt;.pmap</c>. A file is
/// written beside the old one first and then put in its place, so a crash or a full disk never leaves half a file.
/// Safe to use from several threads.
/// </summary>
public sealed class FolderMapStore : IMapStore
{
    private const string Extension = ".pmap";
    private readonly string folder;
    private readonly object gate = new();

    public FolderMapStore(string folder) => this.folder = folder;

    private string PathOf(uint territory) => Path.Combine(folder, $"zone-{territory}{Extension}");

    public byte[]? Load(uint territory)
    {
        lock (gate)
        {
            try
            {
                var path = PathOf(territory);
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public void Save(uint territory, byte[] bytes)
    {
        lock (gate)
        {
            Directory.CreateDirectory(folder);
            var path = PathOf(territory);
            var temporary = path + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
    }

    public void Delete(uint territory)
    {
        lock (gate)
        {
            var path = PathOf(territory);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            if (!Directory.Exists(folder)) return;
            foreach (var file in Files().Concat(Directory.GetFiles(folder, "*" + Extension + ".tmp")))
            {
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public (int Zones, long Bytes) Size()
    {
        lock (gate)
        {
            if (!Directory.Exists(folder)) return (0, 0);
            var files = Files();
            return (files.Count, files.Sum(f => new FileInfo(f).Length));
        }
    }

    private List<string> Files() => Directory.GetFiles(folder, "zone-*" + Extension).ToList();
}
