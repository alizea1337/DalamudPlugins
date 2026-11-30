using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Cosmic.Logic;

public enum ArtifactWork { None, Buy, Deploy, Retrieve, Appraise }
public enum MechWork { None, Apply, WaitSelection, Board, Ground, Support, Pilot }

public readonly record struct MechEvent(uint Id, long AppliesFrom, long AppliesUntil, long SupportFrom, long Ends,
    bool ApplicationsOpen, bool SupportOpen, bool Active, bool Joined, bool Submitted, bool Accepted);
public sealed record PilotLicencePurchase(ulong Owner, uint Event, long Ends);
public sealed record ArtifactModule(ulong Owner, uint Item, int Keep, bool Issued = false, bool NeedsReview = false)
{
    public bool CanLaunch(ulong owner, uint item, int held)
        => !Issued && Owner == owner && Item == item && Keep >= 0 && (long)held == (long)Keep + 1;
    public bool Consumed(ulong owner, uint item, int held, bool found)
        => Issued && Owner == owner && Item == item && held == Keep && found;

    public ArtifactModule? AfterReview(ulong owner, uint item, int held, bool found)
    {
        if (!Issued || !NeedsReview || Owner != owner || Item != item || held < 0) return this;
        var savedUnit = this with { Issued = false, NeedsReview = false };
        return !found && savedUnit.CanLaunch(owner, item, held) ? savedUnit : null;
    }
}

public static class CosmicSideRules
{
    public const int LicenceLimit = 1000;

    public static bool CanBuyLicence(bool pilot, bool buy, int balance, int price)
        => pilot && buy && price is > 0 and <= LicenceLimit && balance >= price;

    public static bool RegistrationOpen(MechEvent op, long now)
        => op.ApplicationsOpen && op.AppliesFrom > 0 && now >= op.AppliesFrom && now < op.AppliesUntil;

    public static bool MayIssueLicence(IReadOnlyCollection<PilotLicencePurchase> issued, ulong owner, MechEvent op, long now)
        => owner != 0 && op.Id != 0 && op.Ends > now && RegistrationOpen(op, now) && !issued.Contains(new(owner, op.Id, op.Ends));

    public static bool PlayerOwns(MechEvent op, long now, bool enabled, bool pilot)
    {
        if (op.Id == 0 || op.Ends <= now) return false;
        if (op.Accepted || op.Submitted) return !enabled || !pilot;
        return op.Joined && !enabled;
    }

    public static ArtifactWork Artifact(bool marker, int records, int modules, int dronebits, int price,
        bool protectModules = false, int reservedBits = 0)
    {
        if (marker) return ArtifactWork.Retrieve;
        if (records > 0) return ArtifactWork.Appraise;
        if (modules > 0 && !protectModules) return ArtifactWork.Deploy;
        return price > 0 && (long)dronebits - reservedBits >= price ? ArtifactWork.Buy : ArtifactWork.None;
    }

    public static MechWork Mech(MechEvent op, long now, bool allowPilot, bool lost)
    {
        if (op.Id == 0 || op.Ends <= now) return MechWork.None;
        if (op.Joined && op.Accepted) return allowPilot ? MechWork.Pilot : MechWork.None;
        if (op.Joined) return MechWork.Support;
        if (op.Accepted) return allowPilot ? MechWork.Board : MechWork.None;
        if (op.Submitted && !lost) return MechWork.WaitSelection;
        if (allowPilot && !lost && RegistrationOpen(op, now)) return MechWork.Apply;
        return (op.Active || op.SupportOpen) && op.SupportFrom > 0 && now >= op.SupportFrom ? MechWork.Ground : MechWork.None;
    }
}
