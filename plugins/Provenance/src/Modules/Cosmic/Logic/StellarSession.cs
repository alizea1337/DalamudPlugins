using System;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Gathering;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>Mission work needs the original class and mission. Its equipment can still be put away on the same character and planet.</summary>
internal readonly record struct StellarSession(ulong Character, uint Territory, uint Mission, uint Job)
{
    public bool SamePlace(StellarSession live) => Character != 0 && Territory != 0 && Character == live.Character && Territory == live.Territory;
    public bool Active(StellarSession live) => SamePlace(live) && Mission != 0 && Mission == live.Mission && Job == live.Job;
    public bool Expired(StellarSession live) => SamePlace(live) && Job == live.Job && live.Mission == 0;

    public StellarObservation Observe(StellarSession live, bool readable, CosmicReadWait wait, DateTime now)
    {
        if (wait.Pending(now, readable)) return StellarObservation.Wait;
        if (!readable) return StellarObservation.Unavailable;
        return Active(live) ? StellarObservation.Active : Expired(live) ? StellarObservation.Expired : StellarObservation.Changed;
    }

    public uint StowRod(StellarSession live, FishingGearOwnership gear, bool otherSession, RodPhase phase)
    {
        if (!SamePlace(live) || Job != 18 || live.Job != Job || otherSession || !gear.MayRelease(FishingGear.Rod)) return 0;
        return phase switch
        {
            RodPhase.LineOut or RodPhase.Bite => FishingIds.Rest,
            // Idle: a buff before the first cast raised the stance, and there is no line to take in.
            RodPhase.Ready or RodPhase.Idle => FishingIds.Quit,
            _ => 0,
        };
    }
}

internal enum StellarObservation { Wait, Active, Unavailable, Changed, Expired }

internal sealed class CosmicReadWait
{
    private DateTime? since;
    public TimeSpan ResumedAfter { get; private set; }

    public bool Pending(DateTime now, bool ready)
    {
        ResumedAfter = TimeSpan.Zero;
        if (ready)
        {
            if (since is { } start && now > start) ResumedAfter = now - start;
            since = null;
            return false;
        }
        since ??= now;
        return now - since < TimeSpan.FromSeconds(60);
    }
}

/// <summary>Node ownership belongs to one gathering mission, even when the same worker takes the next one.</summary>
internal sealed class StellarGatheringSession
{
    public StellarSession Mission { get; private set; }
    public GatheringInteraction Opening { get; set; } = new();
    public GatheringDeparture? Departure { get; set; }
    public bool CloseReduction { get; set; }

    public void Begin(StellarSession mission)
    {
        Mission = mission;
        Opening = new();
        Departure = null;
        CloseReduction = false;
    }
}

/// <summary>Retires the previous mission's rod ownership before the new mission observes any gear.</summary>
internal sealed class StellarFishingSession
{
    public StellarSession Mission { get; private set; }
    public FishingGearOwnership Gear { get; } = new();
    public bool WindingDown { get; set; }

    public void Begin(StellarSession mission, Action detachRod)
    {
        Release(detachRod);
        Mission = mission;
    }

    public void Release(Action detachRod)
    {
        detachRod();
        Gear.Clear();
        WindingDown = false;
    }
}

internal enum StellarResult { None, Report, Abandon, Failed, Interrupted }
internal enum CosmicGatherFailure { Work, ForeignNode, ForeignRod, SessionChanged }

internal static class CosmicGatherFailures
{
    public static bool InterruptsTwoClass(this CosmicGatherFailure failure) => failure == CosmicGatherFailure.SessionChanged;

    public static StellarResult AfterTwoClassFailure(this CosmicGatherFailure failure, bool hasMedal)
        => failure.InterruptsTwoClass() ? StellarResult.Interrupted : hasMedal ? StellarResult.Report : StellarResult.Abandon;

    public static StellarResult StellarOutcome(this CosmicGatherFailure failure)
        => failure == CosmicGatherFailure.Work ? StellarResult.Failed : StellarResult.Interrupted;
}
