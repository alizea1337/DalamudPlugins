using Provenance.Core.Logic.Crafting;
using Xunit;

namespace Provenance.Tests;

public sealed class ReplanTimingTests
{
    [Fact]
    public void Summary_uses_the_middle_measurements_in_sorted_order()
    {
        Assert.Null(ReplanTiming.Summary([]));
        Assert.Equal((1, 8d, 8d, 8d), ReplanTiming.Summary([8]));
        Assert.Equal((3, 5d, 8d, 200d), ReplanTiming.Summary([8, 200, 5]));
        Assert.Equal((4, 5d, 9.5d, 200d), ReplanTiming.Summary([8, 200, 5, 11]));
    }
}
