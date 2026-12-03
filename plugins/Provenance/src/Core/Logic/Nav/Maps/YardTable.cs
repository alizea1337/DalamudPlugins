using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>One solid in a yard model's own space. Identity is omitted; other local transforms have twelve affine coefficients.</summary>
public sealed record YardPart(PieceShape Shape, string Path, ulong Material, ulong Mask, float[]? Transform)
{
    public static YardPart Create(PieceShape shape, string path, Matrix4x4 m, ulong material, ulong mask) =>
        new(shape, path, material, mask, m.IsIdentity ? null :
            [m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33, m.M41, m.M42, m.M43]);

    internal Matrix4x4 Local => Transform is not { } a ? Matrix4x4.Identity :
        new(a[0], a[1], a[2], 0, a[3], a[4], a[5], 0, a[6], a[7], a[8], 0, a[9], a[10], a[11], 1);
}

/// <summary>The sheet rows and their models' collision, read from the game files by navlab yardtable.</summary>
public sealed class YardTable
{
    [JsonRequired] public int Format { get; init; } = 1;
    [JsonRequired] public SortedDictionary<uint, ushort> Rows { get; init; } = new();
    [JsonRequired] public SortedDictionary<ushort, YardPart[]> Models { get; init; } = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        NewLine = "\n",
        Converters = { new JsonStringEnumConverter<PieceShape>(JsonNamingPolicy.CamelCase) },
    };

    public static YardTable Read(Stream source)
    {
        var table = JsonSerializer.Deserialize<YardTable>(source, Json);
        if (table is not { Format: 1, Rows: not null, Models: not null } || table.Rows.Values.Any(k => !table.Models.ContainsKey(k)))
            throw new InvalidDataException("The yard collision table has an unknown format or a missing model.");
        foreach (var parts in table.Models.Values)
        {
            if (parts == null || parts.Any(p => p == null || !Enum.IsDefined(p.Shape) || p.Path == null ||
                p.Shape == PieceShape.Mesh && string.IsNullOrWhiteSpace(p.Path) ||
                p.Transform != null && (p.Transform.Length != 12 || !p.Transform.All(float.IsFinite))))
                throw new InvalidDataException("The yard collision table has an unreadable model part.");
        }
        return table;
    }

    public void Write(Stream output) => JsonSerializer.Serialize(output, this, Json);

    // HousingYardObject model keys for the Garden Gate, Wooden Garden Gate and Gardener's Gate.
    internal static bool IsGardenGate(ushort model) => model is 257 or 320 or 329;

    public IReadOnlyList<LayoutPiece> Place(IReadOnlyList<YardRecord> records)
    {
        var sorted = records.ToArray();
        Array.Sort(sorted, static (a, b) => a.Grid.CompareTo(b.Grid));
        var pieces = new List<LayoutPiece>(sorted.Length);
        var previous = default(YardRecord);
        var duplicate = 0;
        foreach (var record in sorted)
        {
            if (!Rows.TryGetValue(record.Id, out var model) || Models[model] is not { Length: > 0 } parts) continue;
            var grid = record.Grid;
            duplicate = grid == previous.Grid ? duplicate + 1 : 0;
            previous = record;
            // The probe measures atan2(M13,M11) = -record.Rotation. Numerics uses row vectors, so M13 is -sin(turn).
            var world = Matrix4x4.CreateRotationY(grid.Turn / 1000f) *
                Matrix4x4.CreateTranslation(grid.X / 64f, grid.Y / 64f, grid.Z / 64f);
            var placement = Fnv.Start();
            placement.Add(record.PlacementHash());
            placement.Add(duplicate);
            for (var index = 0; index < parts.Length; index++)
            {
                var part = parts[index];
                var key = placement;
                key.Add(index);
                pieces.Add(new LayoutPiece(part.Shape, part.Path, part.Local * world, part.Material, part.Mask, ColliderOrigin.Live, key.Value)
                {
                    GardenGateForward = IsGardenGate(model) ? Vector3.TransformNormal(Vector3.UnitZ, world) : null,
                });
            }
        }
        return pieces;
    }
}
