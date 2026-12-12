namespace Provenance.Core.Logic.Catalog;

/// <summary>A gathering point, its node group and the requirements for gathering here.</summary>
internal sealed record GatherPoint(uint PointId, uint BaseId, uint TerritoryId, uint ClassJobId, int Level, bool Timed, uint Mask,
    uint Tome, uint GatheringItemLevel, bool Hidden, bool OncePerWindow = false)
{
    public bool SameSite(GatherPoint other)
        => BaseId == other.BaseId && TerritoryId == other.TerritoryId && Mask == other.Mask;

    public bool CanVisit(uint homeWorld, uint currentWorld) => !Timed || homeWorld != 0 && homeWorld == currentWorld;
}
