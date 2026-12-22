using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>
/// Puts a zone read from the game's memory together into a <see cref="ZoneScene"/>: the ground pieces its terrain
/// lists name, each collision file once however often it is placed, the simple shapes as unit meshes, and the live
/// colliders as they were copied. Runs on a background thread; the files come through <c>file</c> (the game's data
/// in the plugin, a dictionary in tests).
/// </summary>
public static class SceneAssembler
{
    /// <param name="file">The bytes of a game file by its path, or null when there is none.</param>
    /// <param name="notes">What was not as expected (a missing or broken file), each file once.</param>
    /// <param name="unread">Called for each piece <paramref name="file"/> failed on: the zone has it, but this scene doesn't.</param>
    /// <exception cref="OperationCanceledException">The zone was left while it was being read.</exception>
    /// <exception cref="InvalidDataException">
    /// <paramref name="file"/> failed on a list of ground pieces: without it the zone would look as if it had no ground. The message names
    /// the game file and the kind of error.
    /// </exception>
    public static ZoneScene Build(ZoneLayout layout, Func<string, byte[]?> file, CancellationToken cancel, List<string> notes, Action? unread = null)
    {
        var builder = new ZoneScene.Builder();
        var meshes = new Dictionary<string, int>(StringComparer.Ordinal);

        int? Mesh(string path)
        {
            if (meshes.TryGetValue(path, out var known)) return known < 0 ? null : known;
            cancel.ThrowIfCancellationRequested();
            var index = -1;
            byte[]? data = null;
            try
            {
                data = file(path);
                if (data == null) notes.Add("missing: " + path);
            }
            catch (Exception e) when (ReadFailed(e))
            {
                // The game's reader throws on a damaged file: that piece is left out. A later good read changes the fingerprints of the
                // tiles it touches, so they are built again. Only the kind of error: its message can carry a folder on this PC.
                notes.Add($"{path}: {e.GetType().Name}");
                unread?.Invoke();
            }
            if (data != null)
            {
                try
                {
                    index = builder.Mesh(PcbReader.Read(data));
                }
                catch (PcbFormatException e)
                {
                    notes.Add($"{path}: {e.Message}");
                }
            }
            meshes[path] = index;
            return index < 0 ? null : index;
        }

        foreach (var folder in layout.TerrainFolders)
        {
            cancel.ThrowIfCancellationRequested();
            var listPath = folder.TrimEnd('/') + "/collision/list.pcb";
            byte[]? list;
            try
            {
                list = file(listPath);
            }
            catch (Exception e) when (ReadFailed(e))
            {
                throw new InvalidDataException($"{listPath}: {e.GetType().Name}", e);
            }
            if (list == null)
            {
                notes.Add("missing: " + listPath);
                continue;
            }
            TerrainList pieces;
            try
            {
                pieces = PcbReader.ReadList(list);
            }
            catch (PcbFormatException e)
            {
                notes.Add($"{listPath}: {e.Message}");
                continue;
            }
            foreach (var piece in pieces.Pieces)
                if (Mesh(folder.TrimEnd('/') + "/collision/" + piece.FileName) is { } mesh)
                    builder.Place(mesh, Matrix4x4.Identity, origin: ColliderOrigin.Terrain);
        }

        var units = new Dictionary<PieceShape, int>();
        foreach (var piece in layout.Pieces)
        {
            if (piece.Shape == PieceShape.Mesh)
            {
                if (piece.Path.Length > 0 && Mesh(piece.Path) is { } mesh)
                    builder.Place(mesh, piece.World, piece.Key, piece.MaterialId, piece.MaterialMask, piece.Origin);
                continue;
            }
            if (!units.TryGetValue(piece.Shape, out var unit)) units[piece.Shape] = unit = builder.Mesh(LayoutShapes.Unit(piece.Shape)!);
            // A simple shape has no materials of its own: the game uses the placement's and ignores the mask.
            builder.Place(unit, piece.World, piece.Key, piece.MaterialId, ulong.MaxValue, piece.Origin);
        }

        foreach (var live in layout.LiveMeshes)
        {
            cancel.ThrowIfCancellationRequested();
            var mesh = builder.Mesh(new ColliderMesh(live.Vertices, live.Indices, live.Materials, ZoneScene.ContentHash(live.Vertices, live.Indices, live.Materials)));
            builder.Place(mesh, live.World, live.Key, live.MaterialId, live.MaterialMask, ColliderOrigin.Live);
        }
        return builder.Build();
    }

    /// <summary>The reader failed on the file itself: the zone wasn't left, and memory hasn't run out.</summary>
    private static bool ReadFailed(Exception e) => e is not (OperationCanceledException or OutOfMemoryException);
}
