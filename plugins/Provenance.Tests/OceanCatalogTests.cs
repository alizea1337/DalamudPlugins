using System;
using System.Linq;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

public class OceanCatalogTests
{
    [Fact]
    public void Both_families_use_the_same_registration_window_and_keep_their_own_duty()
    {
        var indigo = new OceanRoute(7, 770, 0, "Bloodbrine Sea", []);
        var ruby = new OceanRoute(19, 1098, 70000, "Thavnairian coast", []);
        var catalog = new OceanCatalog([indigo, ruby], [], [], [(7, 19)]);
        var opens = DateTimeOffset.Parse("2026-11-30T12:00:00Z");
        var current = Assert.Single(catalog.Sailings(opens.AddMinutes(14), 1));
        Assert.Equal(opens, current.Opens);
        Assert.Equal(opens.AddMinutes(15), current.Closes);
        Assert.Equal(770u, current.Indigo.DutyId);
        Assert.Equal(1098u, current.Ruby.DutyId);
        Assert.Equal(opens.AddHours(2), catalog.Sailings(current.Closes, 1).Single().Opens);
    }
}
