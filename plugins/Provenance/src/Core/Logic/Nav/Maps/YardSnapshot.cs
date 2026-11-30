using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Core.Logic.Nav.Ground;

namespace Provenance.Core.Logic.Nav.Maps;

/// <summary>The game numbers wards from zero, and divisions from one.</summary>
public readonly record struct YardVisit(uint Territory, int Ward, int Division);

/// <summary>The raw placement from the division-wide list. The id is the low row number in HousingYardObject.</summary>
public readonly record struct YardRecord(uint Id, Vector3 Position, float Rotation)
{
    internal (uint Id, int X, int Y, int Z, int Turn) Grid =>
        (Id, (int)MathF.Round(Position.X * 64), (int)MathF.Round(Position.Y * 64), (int)MathF.Round(Position.Z * 64),
            (int)MathF.Round(Rotation * 1000));

    internal ulong PlacementHash()
    {
        var point = Grid;
        var hash = Fnv.Start();
        hash.Add((ulong)point.Id);
        hash.Add(point.X);
        hash.Add(point.Y);
        hash.Add(point.Z);
        hash.Add(point.Turn);
        return hash.Value;
    }
}

public sealed class YardSnapshot
{
    private readonly Lazy<IReadOnlyList<LayoutPiece>> pieces;

    public YardSnapshot(YardVisit visit, ulong hash, YardRecord[] records, YardTable table)
    {
        Visit = visit;
        Hash = hash;
        Records = records;
        pieces = new(() => table.Place(Records));
    }

    public YardVisit Visit { get; }
    public ulong Hash { get; }
    public IReadOnlyList<YardRecord> Records { get; }
    public IReadOnlyList<LayoutPiece> Pieces => pieces.Value;

    /// <summary>The list is ordered by distance from the player. Both sums are order-free and keep duplicate counts.</summary>
    public static ulong Fingerprint(YardVisit visit, ReadOnlySpan<YardRecord> records)
    {
        ulong sum = 0, squares = 0;
        foreach (var record in records)
        {
            var item = record.PlacementHash();
            sum = unchecked(sum + item);
            squares = unchecked(squares + item * item);
        }
        var hash = Fnv.Start();
        hash.Add((ulong)visit.Territory);
        hash.Add(visit.Ward);
        hash.Add(visit.Division);
        hash.Add(records.Length);
        hash.Add(sum);
        hash.Add(squares);
        return hash.Value;
    }
}
