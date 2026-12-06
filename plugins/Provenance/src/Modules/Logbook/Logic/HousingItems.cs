namespace Provenance.Modules.Logbook.Logic;

/// <summary>Housing as the game itself files it, so new furnishings are caught without a name list.</summary>
internal static class HousingItems
{
    // Item.FilterGroup 14 holds every item placed in or on a house: furnishings, exterior and interior fixtures,
    // permits. It is the only group that also catches the ones the market board doesn't list.
    private const byte PlacedInAHouse = 14;

    // ItemSearchCategory.Category 4 is the market board's Housing section. Beyond the placed items it holds gardening
    // supplies and the company wheels for a wheel stand, which are only of use on a house or plot too.
    private const byte MarketHousingSection = 4;

    public static bool Is(byte filterGroup, byte marketSection) => filterGroup == PlacedInAHouse || marketSection == MarketHousingSection;
}
