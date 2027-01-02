using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Modules.Sightseeing.Logic;
using Xunit;

namespace Provenance.Tests;

public class VistaDiveTests
{
    private static Dictionary<uint, VistaVolume> Shipped()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir.FullName, "plugins", "Provenance"))) dir = dir.Parent;
        return VistaVolumes.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(dir!.FullName, "plugins", "Provenance", "Resources", "vista-spots.json")));
    }

    [Theory]
    [InlineData(2162856u)] // the Ruby Sea
    [InlineData(2162886u)]
    [InlineData(2162889u)] // Yanxia
    [InlineData(2162891u)] // the Azim Steppe
    [InlineData(2162923u)] // Il Mheg
    [InlineData(2163001u)] // Yak T'el
    [InlineData(2163008u)] // Shaaloani
    public void A_dive_to_a_vista_under_water_ends_inside_its_spot(uint id)
    {
        Assert.True(VistaDive.UnderWater(id));
        var volume = Shipped()[id];
        var within = VistaDive.Within(volume, volume.Centre);

        // The planner ends a dive at least 0.6 yalms inside the range asked for, so a range under that asks for nothing.
        Assert.InRange(within, 0.9f, 2.5f);
        foreach (var way in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitX, -Vector3.UnitZ })
            Assert.True(volume.Contains(volume.Centre + way * (within - 0.05f)));
    }

    [Fact]
    public void A_vista_with_ground_the_map_knows_is_travelled_to_as_before()
        => Assert.False(VistaDive.UnderWater(2162880)); // on a floor of its own under the sea

    [Fact]
    public void A_point_near_the_edge_of_its_spot_is_dived_to_more_exactly()
    {
        var volume = new VistaVolume(Vector3.Zero, new Vector3(5, 3, 5), 0, false);

        Assert.Equal(2.5f, VistaDive.Within(volume, Vector3.Zero));
        Assert.Equal(1f, VistaDive.Within(volume, new Vector3(0, 2, 0)));
        Assert.Equal(1f, VistaDive.Within(volume, new Vector3(4, 0, 0)));
    }

    [Fact]
    public void A_last_swim_is_the_vistas_own_walk_from_its_start_to_its_end()
    {
        var swim = new LastSwim();
        Assert.False(swim.UnderWay); // a walk going on now isn't ours to stop

        Assert.Equal(SwimDo.Go, swim.Next(moving: false, stoppedByPlayer: false, canSwim: true));
        Assert.True(swim.UnderWay);
        Assert.Equal(SwimDo.Wait, swim.Next(moving: true, stoppedByPlayer: false, canSwim: true));
        Assert.True(swim.UnderWay);

        Assert.Equal(SwimDo.Done, swim.Next(moving: false, stoppedByPlayer: false, canSwim: false)); // inside the spot
        Assert.False(swim.UnderWay);
    }

    [Fact]
    public void A_swim_that_never_gets_inside_ends_after_two_goes()
    {
        var swim = new LastSwim();

        Assert.Equal(SwimDo.Go, swim.Next(false, false, true));
        Assert.Equal(SwimDo.Go, swim.Next(false, false, true));
        Assert.Equal(SwimDo.Done, swim.Next(false, false, true));
        Assert.False(swim.UnderWay);
    }

    [Fact]
    public void The_players_own_movement_ends_the_swim_but_one_from_before_it_does_not()
    {
        var swim = new LastSwim();

        Assert.Equal(SwimDo.Go, swim.Next(moving: false, stoppedByPlayer: true, canSwim: true));
        Assert.Equal(SwimDo.Stopped, swim.Next(moving: false, stoppedByPlayer: true, canSwim: true));
        Assert.False(swim.UnderWay);
    }
}
