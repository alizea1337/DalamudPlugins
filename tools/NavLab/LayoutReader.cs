using System.Numerics;
using System.Text;
using Provenance.Core.Logic.Nav;

namespace NavLab;

/// <summary>The shape of a collider as the layout files name it.</summary>
public enum LayoutShape : byte { None, Mesh, Box, Sphere, Cylinder, Plane, PlaneTwoSided }

/// <summary>Where the files put something: position, turn (radians round X, Y and Z) and size.</summary>
public readonly record struct LayoutTransform(Vector3 Translation, Vector3 Rotation, Vector3 Scale)
{
    /// <summary>The six orders the three turns can be applied in (first letter first).</summary>
    public static readonly string[] Orders = ["XYZ", "XZY", "YXZ", "YZX", "ZXY", "ZYX"];

    /// <summary>
    /// The order the game applies the turns in: round X, then Y, then Z. Not written down anywhere; found by
    /// <c>navlab layout all --check</c>, which counts how many corners of turned pieces meet a corner of a
    /// neighbour that stays put. Over all zones this order makes 36,508 corners meet, its mirror ZYX 24,911 (the
    /// two agree for half-turns), the other four about 7,000 each (what chance alone gives).
    /// </summary>
    public const string Order = "XYZ";

    /// <summary>As a matrix: sized first, then turned, then moved.</summary>
    public Matrix4x4 Matrix => MatrixIn(Order);

    public Matrix4x4 MatrixIn(string order)
    {
        var m = Matrix4x4.CreateScale(Scale);
        foreach (var axis in order)
            m *= axis switch
            {
                'X' => Matrix4x4.CreateRotationX(Rotation.X),
                'Y' => Matrix4x4.CreateRotationY(Rotation.Y),
                _ => Matrix4x4.CreateRotationZ(Rotation.Z),
            };
        return m * Matrix4x4.CreateTranslation(Translation);
    }
}

/// <summary>One thing a layer places that matters for collision: a visible part, an invisible collider, or a prefab.</summary>
public sealed class LayoutItem
{
    public byte Type;
    /// <summary>The game's id of this instance (unique within its file).</summary>
    public uint Key;
    public LayoutTransform Transform;
    public LayoutShape Shape;
    /// <summary>The collision mesh (<see cref="LayoutShape.Mesh"/>) or the prefab (<see cref="LayoutReader.SharedGroup"/>).</summary>
    public string Path = "";
    public ulong MaterialId, MaterialMask;
    /// <summary>Invisible colliders only: false when the game starts with it switched off.</summary>
    public bool ActiveByDefault = true;
    /// <summary>Invisible colliders only: on another collision layer than the usual one (what for is not known).</summary>
    public bool OtherLayer;
    /// <summary>Visible parts with a simple shape: where the shape sits inside the part, and the box the file states for it.</summary>
    public LayoutTransform ShapeTransform;
    public Box3 ShapeBounds;
    /// <summary>Visible parts with a simple shape: the model that is drawn.</summary>
    public string Model = "";
    /// <summary>Its place among everything its layer holds, from 0.</summary>
    public int Index;
}

/// <summary>
/// A zone line: an ExitRange instance's trigger box (<paramref name="Shape"/>, 1 a box), whether it is on by default, the exit's kind
/// (1 a zone line), the territory it leads to and the key of the PopRange the character lands on there.
/// </summary>
public readonly record struct LayoutExit(uint Key, int Shape, bool Enabled, int Kind, ushort To, uint Landing, LayoutTransform Transform);

/// <summary>A marker a layer places (an NPC, an event object, an aetheryte, a PopRange): its type, key, base id and place.</summary>
public readonly record struct LayoutMarker(byte Type, uint Key, uint BaseId, LayoutTransform Transform);

/// <summary>A layer of a layout file: a named set of instances that the game shows or hides as one.</summary>
public sealed class LayoutLayer
{
    public ushort Key;
    public string Name = "";
    /// <summary>0, or the seasonal event the layer belongs to (shown only while it runs).</summary>
    public ushort Festival, FestivalPhase;
    /// <summary>0 = always, 1 = only for the variants of the zone listed in <see cref="FilterKeys"/>, 2 = for all but those.</summary>
    public int FilterRule;
    public uint[] FilterKeys = [];
    /// <summary>Everything the layer places, whatever its type.</summary>
    public int Instances;
    /// <summary>How many of each type (the game's own numbering).</summary>
    public readonly Dictionary<byte, int> ByType = new();
    /// <summary>Only what can carry collision.</summary>
    public readonly List<LayoutItem> Items = new();
    /// <summary>The event objects the layer places (the game's type 45): their base id (the EObj row) and where they stand.</summary>
    public readonly List<(uint BaseId, LayoutTransform Transform)> EventObjects = new();
    /// <summary>The NPCs the layer places (the game's type 8): their base id (the ENpcBase row) and where they stand.</summary>
    public readonly List<(uint BaseId, LayoutTransform Transform)> EventNpcs = new();
    /// <summary>
    /// The markers links are made of: NPCs (8), aetherytes and shards (12, base id = the <c>Aetheryte</c> row), the spots
    /// warps land on (40, PopRange: the instance key is what <c>Warp.PopRange</c> and <c>Aetheryte.Level</c> name) and
    /// event objects (45), each with the instance's key and base id.
    /// </summary>
    public readonly List<LayoutMarker> Markers = new();

    /// <summary>The layer's event ranges (trigger volumes): key, shape (TriggerBoxShape: 1 box, 2 sphere, 3 cylinder), transform.</summary>
    public readonly List<(uint Key, int Shape, LayoutTransform Transform)> EventRanges = new();

    /// <summary>The zone lines (ExitRange instances) of the layer.</summary>
    public readonly List<LayoutExit> ExitRanges = new();

    /// <summary>
    /// Shown while these variants of the zone are in force (the territory's own and, where the game has picked
    /// one, a stage): "only for" needs one of them in the list, "not for" none of them.
    /// </summary>
    public bool ShownFor(params ReadOnlySpan<uint> variants)
    {
        if (FilterRule is not (1 or 2)) return true;
        var listed = false;
        foreach (var variant in variants) listed |= Array.IndexOf(FilterKeys, variant) >= 0;
        return FilterRule == 1 ? listed : !listed;
    }
}

/// <summary>One variant of a background: the territory (and duty) that uses it, and the key its layers are filtered by.</summary>
public readonly record struct ZoneVariant(uint Key, ushort Territory, ushort Duty);

/// <summary>What a zone's <c>.lvb</c> names: its terrain folder, its layout files, its variants, and any layers it holds itself.</summary>
public sealed class ZoneFiles
{
    public string TerrainFolder = "";
    public readonly List<string> Layouts = new();
    public readonly List<ZoneVariant> Variants = new();
    public readonly List<LayoutLayer> OwnLayers = new();
}

/// <summary>
/// Reads the game's layout files (<c>.lgb</c> zone layers, <c>.sgb</c> prefabs, <c>.lvb</c> zone description) from
/// their bytes, for the bench only. Lumina's own reader is not used: it reads three things from the wrong place in
/// the current files (the mesh of an invisible collider, the simple shape of a visible part, the upper half of the
/// 64-bit materials). The layout below is the one the game's own structures have (as FFXIVClientStructs maps them),
/// checked against the installed files. Every offset in these files counts from the start of the structure it is in.
/// </summary>
public static class LayoutReader
{
    public const byte BgPart = 1, SharedGroup = 6, EventNpc = 8, Aetheryte = 12, PopRange = 40, ExitRange = 41, EventObject = 45, EventRange = 49, CollisionBox = 57;

    /// <summary>All files start alike: a magic, the size, a number of chunks, then the chunk's magic and size.</summary>
    private const int Body = 0x14;

    public static List<LayoutLayer> Lgb(byte[] data, string name)
    {
        var d = new Blob(data, name);
        d.Magic(0, "LGB1");
        d.Magic(0x0C, "LGP1");
        var layers = new List<LayoutLayer>();
        Group(d, Body, layers);
        return layers;
    }

    public static List<LayoutLayer> Sgb(byte[] data, string name)
    {
        var d = new Blob(data, name);
        d.Magic(0, "SGB1");
        d.Magic(0x0C, "SCN1");
        var layers = new List<LayoutLayer>();
        Groups(d, layers);
        return layers;
    }

    public static ZoneFiles Lvb(byte[] data, string name)
    {
        var d = new Blob(data, name);
        d.Magic(0, "LVB1");
        d.Magic(0x0C, "SCN1");
        var files = new ZoneFiles();
        Groups(d, files.OwnLayers);

        var general = Body + d.Int(Body + 0x08);
        files.TerrainFolder = d.Text(general + d.Int(general + 0x04));

        var filters = Body + d.Int(Body + 0x0C);
        var first = filters + d.Int(filters);
        var count = d.Count(filters + 0x04, 0x1C, first);
        for (var i = 0; i < count; i++)
        {
            var at = first + i * 0x1C;
            files.Variants.Add(new ZoneVariant(d.UInt(at + 0x04), d.UShort(at + 0x10), d.UShort(at + 0x12)));
        }

        var list = Body + d.Int(Body + 0x14);
        var paths = d.Count(Body + 0x18, 4, list);
        for (var i = 0; i < paths; i++) files.Layouts.Add(d.Text(list + d.Int(list + i * 4)));
        return files;
    }

    /// <summary>The layer groups a scene file (<c>.sgb</c>, <c>.lvb</c>) holds itself.</summary>
    private static void Groups(Blob d, List<LayoutLayer> into)
    {
        var first = Body + d.Int(Body);
        var count = d.Count(Body + 0x04, 0x10, first);
        for (var i = 0; i < count; i++) Group(d, first + i * 0x10, into);
    }

    private static void Group(Blob d, int at, List<LayoutLayer> into)
    {
        var table = at + d.Int(at + 0x08);
        var count = d.Count(at + 0x0C, 4, table);
        for (var i = 0; i < count; i++) into.Add(Layer(d, table + d.Int(table + i * 4)));
    }

    private static LayoutLayer Layer(Blob d, int at)
    {
        var layer = new LayoutLayer
        {
            Key = d.UShort(at),
            Name = d.Text(at + d.Int(at + 0x04)),
            Festival = d.UShort(at + 0x18),
            FestivalPhase = d.UShort(at + 0x1A),
        };
        var filter = d.Int(at + 0x14);
        if (filter != 0)
        {
            var f = at + filter;
            layer.FilterRule = d.Int(f);
            var keys = f + d.Int(f + 0x04);
            layer.FilterKeys = new uint[d.Count(f + 0x08, 4, keys)];
            for (var i = 0; i < layer.FilterKeys.Length; i++) layer.FilterKeys[i] = d.UInt(keys + i * 4);
        }
        var table = at + d.Int(at + 0x08);
        layer.Instances = d.Count(at + 0x0C, 4, table);
        for (var i = 0; i < layer.Instances; i++)
        {
            var instance = table + d.Int(table + i * 4);
            var type = d.Byte(instance);
            layer.ByType[type] = layer.ByType.GetValueOrDefault(type) + 1;
            // An event object's base id (its EObj row) follows the instance's header (type, key, name, transform).
            if (type == EventObject) layer.EventObjects.Add((d.UInt(instance + 0x30), Transform(d, instance + 0x0C)));
            if (type == EventNpc) layer.EventNpcs.Add((d.UInt(instance + 0x30), Transform(d, instance + 0x0C)));
            // An event range's trigger box starts with its shape right after the header.
            if (type == EventRange) layer.EventRanges.Add((d.UInt(instance + 0x04), d.Int(instance + 0x30), Transform(d, instance + 0x0C)));
            // A zone line: its trigger box (shape, priority, enabled) after the header, then the exit's kind, the destination
            // territory and the key of the PopRange it lands on there.
            if (type == ExitRange)
                layer.ExitRanges.Add(new LayoutExit(d.UInt(instance + 0x04), d.Int(instance + 0x30), d.Byte(instance + 0x36) != 0, d.Int(instance + 0x3C),
                    d.UShort(instance + 0x42), d.UInt(instance + 0x48), Transform(d, instance + 0x0C)));
            if (type is EventNpc or Aetheryte or PopRange or EventObject)
                layer.Markers.Add(new LayoutMarker(type, d.UInt(instance + 0x04), type == PopRange ? 0 : d.UInt(instance + 0x30), Transform(d, instance + 0x0C)));
            if (Item(d, instance, type) is not { } item) continue;
            item.Index = i;
            layer.Items.Add(item);
        }
        return layer;
    }

    private static LayoutItem? Item(Blob d, int at, byte type)
    {
        if (type is not (BgPart or SharedGroup or CollisionBox)) return null;
        var item = new LayoutItem { Type = type, Key = d.UInt(at + 0x04), Transform = Transform(d, at + 0x0C) };
        switch (type)
        {
            case SharedGroup:
                item.Path = d.Text(at + d.Int(at + 0x30));
                break;
            case BgPart:
                item.MaterialMask = Wide(d, at + 0x3C, at + 0x44);
                item.MaterialId = Wide(d, at + 0x40, at + 0x48);
                switch (d.Int(at + 0x38))
                {
                    case 1:
                        item.Shape = LayoutShape.Mesh;
                        item.Path = d.Text(at + d.Int(at + 0x34));
                        break;
                    case 2:
                        // The shape stands apart from the instance (several parts may share one), so the offset is often negative.
                        var shape = at + d.Int(at + 0x4C);
                        item.Shape = Simple(d.Int(shape + 0x10));
                        item.MaterialMask = d.UInt(shape);
                        item.MaterialId = d.UInt(shape + 0x04);
                        item.Model = d.Text(at + d.Int(at + 0x30));
                        item.ShapeTransform = Transform(d, shape + 0x14);
                        item.ShapeBounds = new Box3(d.Vector(shape + 0x38), d.Vector(shape + 0x44));
                        break;
                    default:
                        return null; // nothing to bump into
                }
                break;
            case CollisionBox:
                item.Shape = Simple(d.Int(at + 0x30));
                item.ActiveByDefault = d.Byte(at + 0x36) != 0;
                item.MaterialMask = Wide(d, at + 0x3C, at + 0x44);
                item.MaterialId = Wide(d, at + 0x40, at + 0x48);
                item.OtherLayer = d.Byte(at + 0x4C) != 0;
                if (item.Shape == LayoutShape.Mesh) item.Path = d.Text(at + d.Int(at + 0x50));
                break;
        }
        return item;
    }

    private static LayoutShape Simple(int type) => type switch
    {
        1 => LayoutShape.Box,
        2 => LayoutShape.Sphere,
        3 => LayoutShape.Cylinder,
        4 => LayoutShape.Plane,
        5 => LayoutShape.Mesh,
        6 => LayoutShape.PlaneTwoSided,
        _ => LayoutShape.None,
    };

    private static ulong Wide(Blob d, int low, int high) => d.UInt(low) | (ulong)d.UInt(high) << 32;
    private static LayoutTransform Transform(Blob d, int at) => new(d.Vector(at), d.Vector(at + 0x0C), d.Vector(at + 0x18));

    /// <summary>A file's bytes, read with every position checked: a broken file ends in a clear error, never in a wild read.</summary>
    private sealed class Blob(byte[] data, string name)
    {
        private ReadOnlySpan<byte> At(int at, int length)
        {
            if (at < 0 || at > data.Length - length) throw new InvalidDataException($"{name}: a read of {length} bytes at 0x{at:X} lies outside the file ({data.Length} bytes).");
            return data.AsSpan(at, length);
        }

        public byte Byte(int at) => At(at, 1)[0];
        public ushort UShort(int at) => BitConverter.ToUInt16(At(at, 2));
        public int Int(int at) => BitConverter.ToInt32(At(at, 4));
        public uint UInt(int at) => BitConverter.ToUInt32(At(at, 4));

        public Vector3 Vector(int at)
        {
            var s = At(at, 12);
            return new Vector3(BitConverter.ToSingle(s), BitConverter.ToSingle(s[4..]), BitConverter.ToSingle(s[8..]));
        }

        /// <summary>A count stored at <paramref name="at"/> of things <paramref name="size"/> bytes long that start at <paramref name="first"/>, checked to fit the file.</summary>
        public int Count(int at, int size, int first)
        {
            var count = Int(at);
            if (count < 0 || first < 0 || first + (long)count * size > data.Length)
                throw new InvalidDataException($"{name}: {count} entries of {size} bytes at 0x{first:X} don't fit the file ({data.Length} bytes).");
            return count;
        }

        public string Text(int at)
        {
            if (at < 0 || at >= data.Length) throw new InvalidDataException($"{name}: a text at 0x{at:X} lies outside the file ({data.Length} bytes).");
            var end = Array.IndexOf(data, (byte)0, at);
            if (end < 0) end = data.Length;
            return Encoding.UTF8.GetString(data, at, end - at);
        }

        public void Magic(int at, string magic)
        {
            if (!At(at, 4).SequenceEqual(Encoding.ASCII.GetBytes(magic))) throw new InvalidDataException($"{name}: expected \"{magic}\" at 0x{at:X}.");
        }
    }
}
