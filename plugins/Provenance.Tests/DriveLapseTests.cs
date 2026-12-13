using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class DriveLapseTests
{
    [Theory]
    [InlineData(100u, 100u, false)]
    [InlineData(100u, 101u, false)]
    [InlineData(100u, 102u, true)]
    [InlineData(100u, 400u, true)]
    // The frame counter wraps round.
    [InlineData(uint.MaxValue, 0u, false)]
    [InlineData(uint.MaxValue, 1u, true)]
    public void A_drive_not_asked_for_on_this_frame_or_the_one_before_has_lapsed(uint asked, uint frame, bool lapsed)
        => Assert.Equal(lapsed, DriveLapse.Lapsed(asked, frame));

    [Fact]
    public void A_long_frame_alone_never_lets_a_drive_go()
        // Asked for on the frame before, however long ago in seconds: the rule has no clock.
        => Assert.False(DriveLapse.Lapsed(41, 42));
}
