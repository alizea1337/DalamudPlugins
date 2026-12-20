using System.Collections.Generic;
using System.Numerics;
using Provenance.Modules.Diadem.Logic;
using Xunit;

namespace Provenance.Tests;

public class DiademGatherTests
{
    private static readonly DiademTarget Ore = new(7, "Ore", 16, 10, 0, 0);
    private static DiademNode Node(uint point, uint item, float x, uint job = 16, uint weather = 0, int level = 10)
        => new(point, 786, job, weather, [new DiademSlot(item, level)], [new Vector3(x, 0, 0)]);

    [Fact]
    public void LiveNodesSetThePhaseForSixChainsButOnlyOnTheirOwnPath()
    {
        var route = new DiademNodes(new HashSet<uint>());
        var nodes = new[] { Node(33644, 99, 2), Node(33645, 7, 3), Node(33652, 7, 80), Node(33692, 7, 200) };
        var live = new Dictionary<uint, Vector3> { [33644] = new(2, 0, 0) };
        var choice = route.Choose(nodes, Ore, 10, 0, Vector3.Zero, live);
        Assert.Equal(33652u, choice?.Node.Point);
        Assert.Equal(7u, choice?.Item);
        route.Harvested(33644);
        Assert.Equal(33645u, route.Choose(nodes, Ore, 10, 0, Vector3.Zero, [])?.Node.Point);
    }

    [Fact]
    public void TakesAnAvailableLowerLevelMaterialToAdvanceTheChain()
    {
        var route = new DiademNodes(new HashSet<uint>());
        var node = new DiademNode(33644, 786, 16, 0, [new(99, 80), new(14, 10)], [Vector3.Zero]);
        var nodes = new[] { node, Node(33645, 7, 5), Node(33740, 7, 1, job: 17) };
        var pick = route.Choose(nodes, Ore, 10, 0, Vector3.Zero, new() { [33644] = new(2, 1, 0) });
        Assert.Equal(14u, pick?.Item);
        Assert.Equal(new Vector3(2, 1, 0), pick?.Position);
    }

    [Theory]
    [InlineData(798, 133)]
    [InlineData(799, 135)]
    [InlineData(800, 136)]
    [InlineData(801, 134)]
    public void OnlyTheMatchingUmbralWeatherCanExposeACloudedMaterial(uint group, uint weather)
    {
        Assert.Equal(weather, DiademNodes.CloudedWeather(group));
        var target = Ore with { Weather = weather, Level = 80 };
        var nodes = new[] { Node(33836, 7, 1, weather: weather), Node(33644, 7, 2) };
        var route = new DiademNodes(new HashSet<uint>());
        Assert.Null(route.Choose(nodes, target, 80, 2, Vector3.Zero, []));
        Assert.Equal(33836u, route.Choose(nodes, target, 80, weather, Vector3.Zero, [])?.Node.Point);
        Assert.Null(route.Choose(nodes, target, 70, weather, Vector3.Zero, []));
    }

    [Fact]
    public void AFailedLocationIsSkippedUntilANewNodeIsGathered()
    {
        var route = new DiademNodes(new HashSet<uint>());
        var nodes = new[] { Node(33644, 7, 1), Node(33652, 7, 2) };
        route.Missed(33644);
        Assert.Equal(33652u, route.Choose(nodes, Ore, 10, 0, Vector3.Zero, [])?.Node.Point);
        route.Missed(33652);
        Assert.Null(route.Choose(nodes, Ore, 10, 0, Vector3.Zero, []));
    }

    // In flight to a guessed node, the nodes coming into view tell the path's real step: turn to it instead of landing
    // at an empty spot (up to four landings before the gatherer gave up on the guess).
    [Fact]
    public void A_guess_ruled_out_by_the_nodes_in_view_turns_to_the_path_s_real_step()
    {
        var route = new DiademNodes(new HashSet<uint>());
        var nodes = new[] { Node(33644, 7, 10), Node(33645, 99, 30), Node(33653, 7, 300) };
        var guess = route.Choose(nodes, Ore, 10, 0, Vector3.Zero, [])!;
        Assert.Equal(33644u, guess.Node.Point);
        var live = new Dictionary<uint, Vector3> { [33645] = new(30, 0, 0) };
        Assert.Equal(33653u, route.Recheck(guess, nodes, Ore, 10, 0, new(5, 0, 0), live)?.Node.Point);
    }

    [Fact]
    public void A_pick_the_nodes_in_view_agree_with_is_kept_while_flying()
    {
        var route = new DiademNodes(new HashSet<uint>());
        var nodes = new[] { Node(33644, 7, 100), Node(33652, 7, 20) };
        var live = new Dictionary<uint, Vector3> { [33644] = new(100, 0, 0) };
        var pick = route.Choose(nodes, Ore, 10, 0, Vector3.Zero, live)!;
        Assert.Equal(33644u, pick.Node.Point);
        // Nearer now to the other chain's predicted node of the same step: same kind of pick, no turning back and forth.
        Assert.Same(pick, route.Recheck(pick, nodes, Ore, 10, 0, new(25, 0, 0), live));
    }

    [Fact]
    public void A_node_kept_only_to_advance_the_path_gives_way_to_the_material_once_it_shows()
    {
        var route = new DiademNodes(new HashSet<uint>());
        var nodes = new[] { Node(33644, 99, 10), Node(33692, 7, 400) };
        var live = new Dictionary<uint, Vector3> { [33644] = new(10, 0, 0) };
        var advance = route.Choose(nodes, Ore, 10, 0, Vector3.Zero, live)!;
        Assert.Equal(99u, advance.Item); // a node in view advances its path before a guess at the material elsewhere
        live[33692] = new(400, 0, 0);
        Assert.Equal(33692u, route.Recheck(advance, nodes, Ore, 10, 0, Vector3.Zero, live)?.Node.Point);
    }

    [Fact]
    public void A_ruled_out_pick_with_nothing_else_left_ends_the_trip()
    {
        var route = new DiademNodes(new HashSet<uint>());
        var nodes = new[] { Node(33644, 7, 10) };
        var guess = route.Choose(nodes, Ore, 10, 0, Vector3.Zero, [])!;
        Assert.Null(route.Recheck(guess, nodes, Ore, 10, 0, Vector3.Zero, new() { [33645] = new(30, 0, 0) }));
    }

    // A guess the nodes in view confirm is as good as any pick at the known step: a nearer one of that step doesn't win.
    [Fact]
    public void A_guess_confirmed_by_the_nodes_in_view_is_kept()
    {
        var route = new DiademNodes(new HashSet<uint>());
        var nodes = new[] { Node(33644, 7, 10), Node(33652, 7, 300) };
        var guess = route.Choose(nodes, Ore, 10, 0, Vector3.Zero, [])!;
        Assert.Equal(33644u, guess.Node.Point);
        var live = new Dictionary<uint, Vector3> { [33660] = new(500, 0, 0) }; // chain 2 of the same path at the same step
        Assert.Same(guess, route.Recheck(guess, nodes, Ore, 10, 0, new(290, 0, 0), live));
    }
}
