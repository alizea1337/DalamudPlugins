using System.Collections.Generic;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>Which merchant a selling visit goes to when the nearest can't be reached or talked to.</summary>
public sealed class LogSaleMerchantsTests
{
    private sealed record Shop(uint Npc, uint Id);
    // Nearest first; the first merchant keeps two shops.
    private static readonly Shop[] Shops = [new(10, 1), new(10, 2), new(20, 3), new(30, 4), new(40, 5)];

    [Fact]
    public void A_merchant_that_could_not_be_visited_gives_way_to_the_next_nearest()
    {
        var merchants = new LogSaleMerchants();
        Assert.Equal(Shops[0], merchants.First(Shops, s => s.Npc));
        Assert.Equal(Shops[2], merchants.Next(10, Shops, s => s.Npc));
    }

    [Fact]
    public void A_visit_tries_three_merchants_and_the_next_visit_goes_on_with_the_others()
    {
        var merchants = new LogSaleMerchants();
        merchants.First(Shops, s => s.Npc);
        merchants.Next(10, Shops, s => s.Npc);
        Assert.Equal(Shops[3], merchants.Next(20, Shops, s => s.Npc));
        Assert.Null(merchants.Next(30, Shops, s => s.Npc));

        Assert.Equal(Shops[4], merchants.First(Shops, s => s.Npc));
    }

    [Fact]
    public void With_every_merchant_missed_the_player_who_resumes_gets_the_nearest_again()
    {
        IReadOnlyList<Shop> only = [Shops[0]];
        var merchants = new LogSaleMerchants();
        merchants.First(only, s => s.Npc);
        Assert.Null(merchants.Next(10, only, s => s.Npc));
        Assert.Equal(Shops[0], merchants.First(only, s => s.Npc));
        Assert.Null(merchants.First(new List<Shop>(), s => s.Npc));
    }
}
