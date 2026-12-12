namespace Provenance.Core.Logic.Scrips;

/// <summary>Which collectable shops the plugin counts collectables from. Pure, so it is tested without the game.</summary>
public static class AppraiserShops
{
    /// <summary>
    /// Only the shop the appraisers open (the first one paying scrips, which the appraiser NPCs are found by) is indexed:
    /// the game's sheets hold a second scrip shop (3866627, about a thousand old rows) that no NPC leads to, so its items
    /// would be planned for scrips the appraiser never takes. <paramref name="appraiserShop"/> is 0 until the first one is found.
    /// </summary>
    public static bool Indexed(uint shopId, uint appraiserShop) => appraiserShop == 0 || shopId == appraiserShop;
}
