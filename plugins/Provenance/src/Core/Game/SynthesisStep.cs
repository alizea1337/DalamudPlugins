using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Logic.Crafting;

namespace Provenance.Core.Game;

/// <summary>A partial Synthesis refresh must never turn an empty union into a Normal condition.</summary>
internal static unsafe class SynthesisStep
{
    internal static int Read(AtkUnitBase* addon)
    {
        if (addon == null || addon->AtkValuesCount <= 15 || addon->AtkValues == null) return -1;
        var values = addon->AtkValues;
        return Number(values[5]) && Number(values[7]) && Number(values[9])
            && Number(values[12]) && values[12].Int <= (int)CraftCondition.Robust
            && Number(values[15]) && values[15].Int > 0 ? values[15].Int : -1;
    }

    private static bool Number(AtkValue value)
        => value.Type is AtkValueType.Int or AtkValueType.UInt && value.Int >= 0;
}
