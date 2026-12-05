using Provenance.Core.Logic.Fishing;
using Xunit;

namespace Provenance.Tests;

public class FishBiteWindowTests
{
    [Fact]
    public void Overnight_window_wraps_at_midnight()
        => Assert.Equal("18:00\u201306:00 ET", FishWindow.FormatHours(3_150_000, 2_100_000));
}
