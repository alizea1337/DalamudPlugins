using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace Provenance.Core.Logic.Catalog;

/// <summary>What an NPC is there for besides selling: the roles the shipped table lists.</summary>
public enum NpcRole { Mender, ScripExchange, TomestoneMerchant, Appraiser, ResourceInspector }

/// <summary>An NPC of some role and where it stands (world X/Z).</summary>
public sealed record RoleNpc(uint NpcId, Vector2 Position);

/// <summary>
/// The NPCs that repair gear, exchange scrips or tomestones, appraise collectables or inspect resources, per zone.
/// Built from <c>npcroles.json</c> (tools/VendorTable: the roles come from the game's own NPC sheets).
/// </summary>
public sealed class NpcRoles
{
    private static readonly IReadOnlyList<RoleNpc> None = Array.Empty<RoleNpc>();
    private static readonly Dictionary<string, NpcRole> Names = new()
    {
        ["mender"] = NpcRole.Mender, ["scrip"] = NpcRole.ScripExchange, ["tomestone"] = NpcRole.TomestoneMerchant,
        ["appraiser"] = NpcRole.Appraiser, ["inspector"] = NpcRole.ResourceInspector,
    };

    private readonly Dictionary<(NpcRole Role, uint Zone), List<RoleNpc>> table = new();

    /// <summary>Reads <c>{"roles": {"mender": {"129": [[npc, x, z], …]}}}</c>; roles this version doesn't know are skipped.</summary>
    public static NpcRoles Parse(string json)
    {
        var result = new NpcRoles();
        using var doc = JsonDocument.Parse(json);
        foreach (var role in doc.RootElement.GetProperty("roles").EnumerateObject())
        {
            if (!Names.TryGetValue(role.Name, out var kind)) continue;
            foreach (var zone in role.Value.EnumerateObject())
            {
                if (!uint.TryParse(zone.Name, out var zoneId)) continue;
                result.table[(kind, zoneId)] = zone.Value.EnumerateArray()
                    .Select(n => new RoleNpc(n[0].GetUInt32(), new Vector2(n[1].GetSingle(), n[2].GetSingle()))).ToList();
            }
        }
        return result;
    }

    /// <summary>The NPCs of a role in a zone.</summary>
    public IReadOnlyList<RoleNpc> In(NpcRole role, uint zone) => table.TryGetValue((role, zone), out var l) ? l : None;

    /// <summary>The zones that have an NPC of a role.</summary>
    public IEnumerable<uint> Zones(NpcRole role) => table.Keys.Where(k => k.Role == role).Select(k => k.Zone);

    /// <summary>The NPC of a role nearest to a spot in the same zone (the lower NPC id at equal distance); none when the zone has none.</summary>
    public RoleNpc? Nearest(NpcRole role, uint zone, Vector2 from)
        => In(role, zone).OrderBy(n => Vector2.DistanceSquared(n.Position, from)).ThenBy(n => n.NpcId).FirstOrDefault();
}
