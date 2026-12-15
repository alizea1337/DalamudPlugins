using System;
using System.Collections.Generic;

namespace Provenance.Modules.Levequests;

/// <summary>The player's choices for levequests, and each character's run state.</summary>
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

    /// <summary>Experimental: further sets of a leve may be declined. Off until a report shows it working.</summary>
    public bool DeclineFurtherSets { get; set; }

    /// <summary>Each character's run state, by content id (filled once leve runs exist).</summary>
    public Dictionary<ulong, LeveRunState> Runs { get; set; } = new();
}

/// <summary>A character's leve run, kept across restarts: the allowances it has spent so far.</summary>
[Serializable]
public sealed class LeveRunState
{
    public int Spent { get; set; }
}
