using System.Text.Json;
using Provenance.Modules.Deliveries.Logic;
using Xunit;

namespace Provenance.Tests;

public class DeliveryTitleHistoryTests
{
    [Fact]
    public void Missing_data_and_a_confirmed_zero_are_distinct_after_restart_and_between_characters()
    {
        var history = new DeliveryTitleHistory();
        Assert.False(history.Remember(0, 1, 23, false));
        Assert.False(history.Remember(41, 1, null, null));
        Assert.True(history.Remember(41, 1, 0, false));
        Assert.True(history.Remember(55, 1, 71, null));
        var stored = JsonSerializer.Deserialize<DeliveryTitleHistory>(JsonSerializer.Serialize(history))!;
        Assert.Equal(new DeliveryTitleRecord(0, false), stored.For(41, 1));
        Assert.Equal(new DeliveryTitleRecord(71, null), stored.For(55, 1));
        Assert.Null(stored.For(41, 2));
        Assert.Null(stored.For(0, 1));
    }

    [Fact]
    public void Only_new_confirmations_advance_a_lifetime_record()
    {
        var history = new DeliveryTitleHistory();
        Assert.True(history.Remember(41, 1, null, false));
        Assert.True(history.Remember(41, 1, 137, null));
        Assert.False(history.Remember(41, 1, null, false)); // awaiting a new week or hand-in reply
        Assert.True(history.Remember(41, 1, 140, false));
        Assert.True(history.Remember(41, 1, 150, true));
        Assert.False(history.Remember(41, 1, 140, false));
        Assert.Equal(new DeliveryTitleRecord(150, true), history.For(41, 1));
    }
}
