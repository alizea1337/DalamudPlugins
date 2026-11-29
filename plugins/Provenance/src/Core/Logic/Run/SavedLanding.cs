using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Provenance.Core.Logic.Run;

/// <summary>
/// A spot the player saved for an NPC (<c>/provenance landing</c>): trips to that NPC end there instead of wherever the
/// automatic landing and walk would take them (inside buildings, behind counters, on the wrong floor).
/// </summary>
[Serializable]
public sealed class SavedLanding
{
    /// <summary>The NPC's id (ENpcBase row) and name, as it was saved.</summary>
    public uint Npc { get; set; }
    public string Name { get; set; } = "";
    public uint Territory { get; set; }
    /// <summary>Where the NPC stands.</summary>
    public float NpcX { get; set; }
    public float NpcY { get; set; }
    public float NpcZ { get; set; }
    /// <summary>Where the player stood when saving it: where trips to the NPC end.</summary>
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }

    public Vector3 Spot => new(X, Y, Z);
}

/// <summary>Finding a saved spot for a trip: pure, so it's tested without the game.</summary>
public static class SavedLandings
{
    /// <summary>A trip's target this close (across the ground) to a saved NPC counts as going to that NPC.</summary>
    public const float MatchYalms = 2.5f;

    /// <summary>The spot saved for the NPC a trip in this zone heads for (the nearest one within <see cref="MatchYalms"/>), or null.</summary>
    public static SavedLanding? For(IEnumerable<SavedLanding> saved, uint territory, Vector2 target)
        => saved.Where(s => s.Territory == territory)
            .Select(s => (Spot: s, Distance: Vector2.Distance(new Vector2(s.NpcX, s.NpcZ), target)))
            .Where(x => x.Distance <= MatchYalms)
            .OrderBy(x => x.Distance)
            .Select(x => x.Spot)
            .FirstOrDefault();

    /// <summary>Saves a spot for an NPC, replacing one saved for the same NPC in the same zone.</summary>
    public static void Save(List<SavedLanding> saved, SavedLanding spot)
    {
        saved.RemoveAll(s => s.Npc == spot.Npc && s.Territory == spot.Territory);
        saved.Add(spot);
    }
}
