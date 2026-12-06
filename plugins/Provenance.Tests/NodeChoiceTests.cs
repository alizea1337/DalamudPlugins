using Provenance.Core.Logic.Gathering;
using Xunit;

namespace Provenance.Tests;

/// <summary>
/// Which node the gatherer goes to next: timed nodes first (short windows), then one in view, then this zone, then the
/// cheapest teleport. A scrip round gathers several kinds by Miner and Botanist, so on a tie the node of the job the
/// character already is wins (a gearset change is a few seconds, but needless).
/// </summary>
public class NodeChoiceTests
{
    [Fact]
    public void The_job_already_on_wins_only_a_tie()
    {
        Assert.True(NodeChoice.Score(timed: false, teleportCost: 0, inView: null, sameJob: true)
                    < NodeChoice.Score(timed: false, teleportCost: 0, inView: null, sameJob: false));
        // A gil of teleport cost still counts for more than changing job.
        Assert.True(NodeChoice.Score(false, 0, null, sameJob: false) < NodeChoice.Score(false, 1, null, sameJob: true));
    }

    [Fact]
    public void Timed_nodes_and_nodes_in_view_still_come_first()
    {
        Assert.True(NodeChoice.Score(timed: true, 5000, null, sameJob: false) < NodeChoice.Score(false, 0, null, sameJob: true));
        Assert.True(NodeChoice.Score(false, 0, inView: 30, sameJob: false) < NodeChoice.Score(false, 0, null, sameJob: true));
        Assert.True(NodeChoice.Score(false, 0, inView: 10, sameJob: false) < NodeChoice.Score(false, 0, inView: 30, sameJob: false));
        Assert.True(NodeChoice.Score(true, 0, null, false) < NodeChoice.Score(false, 0, inView: 1, sameJob: true));
    }
}
