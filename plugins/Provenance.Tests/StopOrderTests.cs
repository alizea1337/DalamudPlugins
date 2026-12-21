using System.Linq;
using Provenance.Core.Logic.Planning;
using Xunit;

namespace Provenance.Tests;

public class StopOrderTests
{
    [Fact]
    public void A_vendor_across_the_city_comes_before_one_a_teleport_away()
    {
        // From the Steps of Nald: Esmenet in the Steps of Thal (only the aethernet leads there), Tanie by New Gridania's aetheryte.
        var thal = StopOrder.Vendor(fromMe: null, sameCity: true, fromAetheryte: null);
        var gridania = StopOrder.Vendor(fromMe: null, sameCity: false, fromAetheryte: 35);
        Assert.True(thal < gridania);
        // The same from the Steps of Thal back to the zone with the city's aetheryte.
        Assert.True(StopOrder.Vendor(fromMe: null, sameCity: true, fromAetheryte: 120) < gridania);
    }

    [Fact]
    public void A_vendor_in_this_zone_comes_first_the_nearer_the_better()
    {
        var far = StopOrder.Vendor(fromMe: 900, sameCity: true, fromAetheryte: 10);
        Assert.True(StopOrder.Vendor(fromMe: 20, sameCity: true, fromAetheryte: 10) < far);
        Assert.True(far < StopOrder.Vendor(fromMe: null, sameCity: true, fromAetheryte: null));
    }

    [Fact]
    public void Elsewhere_the_distance_from_the_aetheryte_decides_and_the_aethernet_alone_comes_last()
    {
        var near = StopOrder.Vendor(fromMe: null, sameCity: false, fromAetheryte: 35);
        var far = StopOrder.Vendor(fromMe: null, sameCity: false, fromAetheryte: 400);
        Assert.True(near < far);
        Assert.True(far < StopOrder.Vendor(fromMe: null, sameCity: false, fromAetheryte: null));
    }

    [Fact]
    public void Areas_are_searched_zone_by_zone_starting_with_the_first()
    {
        (uint Zone, int Level)[] byLevel = [(148, 5), (134, 6), (148, 7), (140, 8), (134, 9)];
        var order = StopOrder.ByZone(byLevel, s => s.Zone);
        Assert.Equal([(148u, 5), (148u, 7), (134u, 6), (134u, 9), (140u, 8)], order.ToArray());
    }
}
