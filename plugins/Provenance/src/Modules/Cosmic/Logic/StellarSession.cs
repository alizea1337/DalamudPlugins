using Provenance.Core.Logic.Fishing;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>Mission work needs the original class and mission. Its equipment can still be put away on the same character and planet.</summary>
internal readonly record struct StellarSession(ulong Character, uint Territory, uint Mission, uint Job)
{
    public bool SamePlace(StellarSession live) => Character != 0 && Territory != 0 && Character == live.Character && Territory == live.Territory;
    public bool Active(StellarSession live) => SamePlace(live) && Mission != 0 && Mission == live.Mission && Job == live.Job;
    public bool Expired(StellarSession live) => SamePlace(live) && Job == live.Job && live.Mission == 0;

    public uint StowRod(StellarSession live, FishingGearOwnership gear, bool otherSession, RodPhase phase)
    {
        if (!SamePlace(live) || Job != 18 || live.Job != Job || otherSession || !gear.MayRelease(FishingGear.Rod)) return 0;
        return phase switch
        {
            RodPhase.LineOut or RodPhase.Bite => FishingIds.Rest,
            RodPhase.Ready => FishingIds.Quit,
            _ => 0,
        };
    }
}
