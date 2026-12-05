using System.Numerics;
using Provenance.Core.Logic.Appearance;
using Xunit;

namespace Provenance.Tests;

public class WindowSpotsTests
{
    private static readonly Vector2 FullSpot = new(300, 200), CardSpot = new(1500, 900);

    [Fact]
    public void Compacting_remembers_the_full_window_and_opens_the_card_at_its_own_spot()
    {
        var (spots, moveTo) = new WindowSpots(null, CardSpot).Switch(toCompact: true, here: FullSpot);
        Assert.Equal(FullSpot, spots.Full);
        Assert.Equal(CardSpot, moveTo);
    }

    [Fact]
    public void Expanding_reopens_the_full_window_where_it_was_compacted()
    {
        var (afterCompact, _) = new WindowSpots(null, null).Switch(true, FullSpot);
        var (spots, moveTo) = afterCompact.Switch(toCompact: false, here: CardSpot);
        Assert.Equal(FullSpot, moveTo);
        Assert.Equal(CardSpot, spots.Compact);
    }

    [Fact]
    public void The_first_switch_leaves_the_window_where_it_is()
    {
        var (_, moveTo) = new WindowSpots(null, null).Switch(true, FullSpot);
        Assert.Null(moveTo);
    }

    [Fact]
    public void An_unmeasured_position_keeps_the_spot_already_known()
    {
        var (spots, _) = new WindowSpots(FullSpot, null).Switch(true, here: null);
        Assert.Equal(FullSpot, spots.Full);
    }

    [Theory]
    [InlineData(300, 200, true)]
    [InlineData(-100, 200, false)]
    [InlineData(2500, 200, false)]
    [InlineData(300, 1400, false)]
    [InlineData(1900, 1050, false)]
    public void A_spot_off_the_screen_is_not_used(float x, float y, bool usable) =>
        Assert.Equal(usable, WindowSpots.OnScreen(new Vector2(x, y), Vector2.Zero, new Vector2(1920, 1080), 60));
}
