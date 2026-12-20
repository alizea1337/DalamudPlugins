using System;

namespace Provenance.Modules.Levequests;

/// <summary>The player's choices for levequests.</summary>
[Serializable]
public sealed class LevequestSettings
{
    /// <summary>
    /// The class the page shows (a crafting class or Fisher). Per character: the logged-in character's, from
    /// <see cref="Configuration.PerCharacter"/>; saved here as the last one's, and the source of every character's start in
    /// files from before.
    /// </summary>
    public uint Job { get; set; } = 8;

    /// <summary>Allowances a run never spends.</summary>
    public int Reserve { get; set; }

    /// <summary>Allowances one run may spend at most.</summary>
    public int RunLimit { get; set; } = 20;

    /// <summary>Large-scale leves (ten allowances each) may be taken.</summary>
    public bool LargeScale { get; set; }

    /// <summary>A normal-quality slot may take high-quality items when normal ones run short. Off: normal quality only.</summary>
    public bool HqForNormalSlots { get; set; }

    /// <summary>
    /// A single leve takes more leves of its counter and level band along at the counter, as a band run does
    /// (<see cref="Logic.LeveBatch"/>), then hands each one in. Off (the default until it is tried in the game): a single
    /// leve is only that leve.
    /// </summary>
    public bool BatchSingle { get; set; }
}
