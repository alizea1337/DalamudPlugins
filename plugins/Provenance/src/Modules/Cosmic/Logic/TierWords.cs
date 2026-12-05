using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>A medal tier's name in the language in use ("Gold", or "gold" inside a sentence).</summary>
public static class TierWords
{
    public static string Name(this Tier tier) => tier switch
    {
        Tier.Gold => L("Gold"),
        Tier.Silver => L("Silver"),
        Tier.Bronze => L("Bronze"),
        _ => L("None"),
    };

    public static string Word(this Tier tier) => tier switch
    {
        Tier.Gold => L("gold"),
        Tier.Silver => L("silver"),
        Tier.Bronze => L("bronze"),
        _ => L("none"),
    };
}
