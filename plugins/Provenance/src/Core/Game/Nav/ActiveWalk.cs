using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using Provenance.Core.Logic.Nav.Maps;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// A number for which of the zone's colliders are on right now (every visible part's and invisible collider's on/off
/// bit, and the layers), worked out a little each frame: at most <see cref="PerFrame"/> instances, so the framework
/// thread never spends more than a fraction of a millisecond on it. Quest steps, Cosmic Exploration's stages and
/// festivals switch instances within a zone; a pass that ends with another number than before says so. Framework
/// thread; nothing is kept between frames but a position and the hash so far (no pointer).
/// </summary>
internal sealed unsafe class ActiveWalk
{
    private const int PerFrame = 1500;
    private static readonly InstanceType[] Types = { InstanceType.BgPart, InstanceType.CollisionBox };

    private int type;
    private long position;
    private ulong hash = Start;
    private const ulong Start = 14695981039346656037UL;

    /// <summary>Starts a pass again from the beginning (a new zone was read).</summary>
    public void Restart()
    {
        type = 0;
        position = 0;
        hash = Start;
    }

    /// <summary>One frame's share of the walk: the number when this frame finished a pass, otherwise null.</summary>
    public ulong? Step(MapLayoutKey visit)
    {
        var world = LayoutWorld.Instance();
        if (world == null || ZoneReader.LayoutKey(world->ActiveLayout) != visit)
        {
            Restart();
            return null;
        }
        var layout = world->ActiveLayout;
        var budget = PerFrame;
        while (type < Types.Length && budget > 0)
        {
            var key = Types[type];
            if (!layout->InstancesByType.TryGetValuePointer(in key, out var inner) || inner == null || inner->Value == null)
            {
                type++;
                position = 0;
                continue;
            }
            // The map is walked from its start each frame (a pointer kept between frames could go stale); stepping over
            // the entries already counted costs little next to reading them.
            long index = 0;
            var finished = true;
            foreach (ref var entry in *inner->Value)
            {
                if (index++ < position) continue;
                if (budget-- <= 0)
                {
                    finished = false;
                    break;
                }
                var instance = entry.Item2.Value;
                if (instance != null)
                {
                    var present = instance->IsActive;
                    if (key == InstanceType.CollisionBox)
                    {
                        var box = (CollisionBoxLayoutInstance*)instance;
                        var material = (ulong)box->MaterialIdHigh << 32 | box->MaterialIdLow;
                        present = ZoneReader.BoxPresent(instance, material, GateReader.IsWatchedDoorBox(visit, entry.Item1));
                    }
                    else if (GateReader.IsWatchedDoorLeaf(visit, entry.Item1)) present = false;
                    Mix(entry.Item1 << 1 | (present ? 1UL : 0));
                }
                position++;
            }
            if (!finished) return null;
            Mix((ulong)position);
            type++;
            position = 0;
        }
        if (type < Types.Length) return null;
        foreach (ref var entry in layout->Layers)
        {
            Mix(entry.Item1);
            if (entry.Item2.Value is var layer && layer != null) Mix((ulong)layer->FestivalId << 16 | layer->FestivalSubId);
        }
        var done = hash;
        Restart();
        return done;
    }

    private void Mix(ulong value)
    {
        for (var shift = 0; shift < 64; shift += 8)
        {
            hash ^= (byte)(value >> shift);
            hash *= 1099511628211UL;
        }
    }
}
