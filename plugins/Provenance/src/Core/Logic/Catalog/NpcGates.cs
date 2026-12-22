namespace Provenance.Core.Logic.Catalog;

/// <summary>Vendors that stand at their spot only once a quest is done, which no shop sheet says (their layout layer belongs to the quest).</summary>
public static class NpcGates
{
    /// <summary>The quest after which this NPC stands where the shipped table has it; 0 for one that is always there.</summary>
    public static uint StandsAfter(uint npc) => npc switch
    {
        1058168 => 70996, // Bol Javaw in Tuliyollal: "Taco Time" (layer QST_KinGsf201)
        _ => 0,
    };
}
