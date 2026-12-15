using System;

namespace Provenance.Modules.Levequests;

/// <summary>The player's choices for levequests.</summary>
[Serializable]
public sealed class LevequestSettings
{
    /// <summary>The class the page shows (a crafting class or Fisher).</summary>
    public uint Job { get; set; } = 8;

    /// <summary>Allowances a run never spends.</summary>
    public int Reserve { get; set; }

    /// <summary>Allowances one run may spend at most.</summary>
    public int RunLimit { get; set; } = 20;

    /// <summary>Large-scale leves (ten allowances each) may be taken.</summary>
    public bool LargeScale { get; set; }

    /// <summary>Experimental: a leve may be put off at the counter. Off until a report shows it working.</summary>
    public bool Defer { get; set; }

    /// <summary>A normal-quality slot may take high-quality items when normal ones run short. Off: normal quality only.</summary>
    public bool HqForNormalSlots { get; set; }

    /// <summary>Experimental: further sets of a leve may be declined. Off until a report shows it working.</summary>
    public bool DeclineFurtherSets { get; set; }
}
