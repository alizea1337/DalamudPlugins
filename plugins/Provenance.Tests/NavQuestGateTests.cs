using System.Numerics;
using Provenance.Core.Logic.Nav;
using Provenance.Core.Logic.Nav.Ground;
using Xunit;

namespace Provenance.Tests;

public class NavQuestGateTests
{
    private static readonly Box3 Gate = new(new(4, 0, -2), new(5, 4, 2));

    [Fact]
    public void APartialRouteNamesOnlyAGateDirectlyAheadOfItsEnd()
    {
        var goal = new Vector3(18, 0, 0);
        Assert.True(QuestGates.BlocksExit([Gate], new(3, 0, 0), goal));
        Assert.False(QuestGates.BlocksExit([Gate], new(-4, 0, 0), goal));
        Assert.False(QuestGates.BlocksExit([Gate], new(3, 0, 5), goal));
        Assert.False(QuestGates.BlocksExit([Gate], new(3, 8, 0), goal with { Y = 8 }));
        Assert.False(QuestGates.BlocksExit([Gate], new(3, 0, 0), Vector3.Zero));
    }
}
