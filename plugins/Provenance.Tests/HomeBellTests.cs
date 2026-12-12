using Provenance.Core.Logic.SavedPlaces;
using Xunit;

namespace Provenance.Tests;

public class HomeBellTests
{
    [Fact]
    public void Remembered_estates_survive_saving_with_their_owner_world_and_apartment_division()
    {
        var address = new EstateAddress(339, 4, null, 72, 3, 1);
        var known = new System.Collections.Generic.Dictionary<ulong, System.Collections.Generic.HashSet<EstateAddress>> { [42] = [address] };
        Assert.Contains(address, DalamudConfigJson.Reload(known)[42]);
    }

    [Fact]
    public void Finding_a_bell_ends_the_arrival_wait_even_if_the_player_resumes_elsewhere()
    {
        var scan = new BellArrival();
        var now = System.DateTime.UtcNow;
        scan.Begin(now);
        Assert.True(scan.Waiting(false, now.AddSeconds(1)));
        Assert.False(scan.Waiting(true, now.AddSeconds(2)));
        Assert.False(scan.Waiting(false, now.AddSeconds(3)));
        scan.Begin(now);
        Assert.False(scan.Waiting(false, now.AddSeconds(6)));
    }

    [Fact]
    public void Only_a_known_bell_in_an_available_home_can_beat_the_city_or_a_local_walk()
    {
        var house = new EstateAddress(339, 4, 12, 72);
        var room = new EstateAddress(339, 4, null, 72, 3, 0);
        var otherRoom = room with { Room = 4 };
        var options = new[] { (otherRoom, 1d), (house, 14d), (room, 7d) };
        Assert.Equal(room, HomeBellChoice.Closest([house, room], options, 12, 16));
        Assert.Null(HomeBellChoice.Closest([house, room], options, 5, 16));
        Assert.Null(HomeBellChoice.Closest([house], options, 40, 14));
        Assert.Null(HomeBellChoice.Closest([room with { World = 73 }], options, 40, 19));
    }
}
