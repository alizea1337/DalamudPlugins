using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Levequests.Logic;

/// <summary>
/// How many high-quality copies of an item a normal slot may take: every copy with the player's setting on; otherwise
/// only the copies the run itself made for the leve (a craft that came out high quality), never the player's own.
/// </summary>
internal sealed class HqAllowance
{
    private readonly bool all;
    private readonly IReadOnlyDictionary<uint, int> made;

    private HqAllowance(bool all, IReadOnlyDictionary<uint, int> made) { this.all = all; this.made = made; }

    public static readonly HqAllowance None = new(false, new Dictionary<uint, int>());
    public static readonly HqAllowance Every = new(true, new Dictionary<uint, int>());

    /// <summary>The player's setting: on lets every high-quality copy in, off none.</summary>
    public static implicit operator HqAllowance(bool every) => every ? Every : None;

    /// <summary>Exactly these run-made copies, by item.</summary>
    public static HqAllowance Made(IReadOnlyDictionary<uint, int> copies) => new(false, new Dictionary<uint, int>(copies));

    /// <summary>The player's setting is on: every high-quality copy may go.</summary>
    public bool All => all;

    public int For(uint item) => all ? int.MaxValue : made.GetValueOrDefault(item);

    /// <summary>These high-quality copies going into normal slots, by item, are all allowed.</summary>
    public bool Covers(IEnumerable<(uint Item, int Count)> forNormal)
        => all || forNormal.GroupBy(f => f.Item).All(g => g.Sum(f => f.Count) <= For(g.Key));
}
