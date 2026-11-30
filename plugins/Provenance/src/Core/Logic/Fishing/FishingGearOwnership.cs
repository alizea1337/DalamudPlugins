using System;

namespace Provenance.Core.Logic.Fishing;

internal enum FishingGear { None, Rod, Spear }

/// <summary>Tracks the cast or node interaction this worker sent until the game has put its gear away.</summary>
internal sealed class FishingGearOwnership
{
    private DateTime confirmBy, leaveBy, manualUntil;
    private bool seen;
    public FishingGear Owned { get; private set; }
    public bool Foreign { get; private set; }
    public bool MayRelease(FishingGear gear) => !Foreign && Owned == gear;

    public void Issued(FishingGear gear, DateTime now)
    {
        seen = false;
        Owned = gear;
        confirmBy = now.AddSeconds(6);
    }

    public void Observe(DateTime now, bool rod, bool spear, bool gathering)
    {
        var visible = spear ? FishingGear.Spear : rod ? FishingGear.Rod : FishingGear.None;
        if (Owned != FishingGear.None)
        {
            if (!seen && now >= confirmBy) Clear();
            else if (visible == Owned || visible == FishingGear.None && gathering) seen = true;
            else if (visible != FishingGear.None || seen && !gathering && now >= leaveBy) Clear();
        }
        Foreign = now < manualUntil || (visible != FishingGear.None ? Owned != visible : gathering && Owned == FishingGear.None);
    }

    // The node's close can hide its addon a frame before the abandon question arrives.
    public void LeavingSpear(DateTime now, bool confirmed) => leaveBy = confirmed ? default : now.AddSeconds(2);

    public void ManualCast(DateTime now)
    {
        Clear();
        manualUntil = now.AddSeconds(4);
        Foreign = true;
    }

    public void Clear()
    {
        Owned = FishingGear.None;
        Foreign = seen = false;
        leaveBy = manualUntil = default;
    }
}
