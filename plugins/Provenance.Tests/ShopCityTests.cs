using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;
using Xunit;

namespace Provenance.Tests;

/// <summary>"Preferred city for shopping": which vendors of an item a purchase chooses from (owner, 2026-12-27).</summary>
public class ShopCityTests
{
    private const uint LimsaUpper = 128, LimsaLower = 129, Nald = 130, Thal = 131, NewGridania = 132, OldGridania = 133, Horizon = 140, Foundation = 418;

    private static List<uint> Choose(ShopCity city, uint[] zones, params uint[] nearby)
        => ShopCities.Prefer(zones, city, zone => zone, nearby.Contains);

    [Fact]
    public void Without_a_preference_every_vendor_stays()
        => Assert.Equal([LimsaLower, Thal, Horizon], Choose(ShopCity.Nearest, [LimsaLower, Thal, Horizon], LimsaLower));

    [Theory]
    [InlineData(ShopCity.LimsaLominsa, LimsaUpper, LimsaLower)]
    [InlineData(ShopCity.Gridania, NewGridania, OldGridania)]
    [InlineData(ShopCity.Uldah, Nald, Thal)]
    public void The_preferred_city_is_used_in_both_its_zones(ShopCity city, uint first, uint second)
        => Assert.Equal([first, second], Choose(city, [Horizon, LimsaUpper, LimsaLower, Nald, Thal, NewGridania, OldGridania]));

    [Fact]
    public void The_preferred_city_wins_even_while_the_character_stands_in_another_of_the_three()
        => Assert.Equal([Thal], Choose(ShopCity.Uldah, [LimsaLower, Thal], LimsaLower));

    [Fact]
    public void A_vendor_right_here_outside_the_three_cities_saves_the_trip()
        => Assert.Equal([Foundation, Thal], Choose(ShopCity.Uldah, [LimsaLower, Foundation, Thal, Horizon], Foundation));

    [Fact]
    public void An_item_the_preferred_city_does_not_sell_is_bought_where_it_is_sold()
        => Assert.Equal([LimsaLower, Horizon], Choose(ShopCity.Uldah, [LimsaLower, Horizon]));
}
