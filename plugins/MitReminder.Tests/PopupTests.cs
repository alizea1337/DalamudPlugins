using System.Numerics;

namespace MitReminder.Tests;

public class PopupTests
{
    [Fact]
    public void The_popup_moves_in_screen_coordinates_and_stays_inside_smaller_viewports()
    {
        var settings = new Display();
        Assert.True(settings.Frame);
        Assert.False(settings.ButtonTime);
        Assert.False(settings.Popup);
        Vector2 viewport = new(1000, 800);
        Vector2 size = new(300, 100);
        Assert.Equal(new Vector2(350, 245), Popup.Position(settings, viewport, size));
        settings = Popup.Move(settings, viewport, size, new Vector2(100, -500));
        Assert.Equal(new Vector2(450, 0), Popup.Position(settings, viewport, size));
        settings = Popup.Move(settings, viewport, size, new Vector2(4000, 4000));
        Assert.Equal(new Vector2(200, 200), Popup.Position(settings, new(500, 300), size));
        Assert.Equal(Vector2.Zero, Popup.Position(settings, new(100, 50), size));
    }

    [Theory]
    [InlineData(2000, "Press Feint in 2 seconds")]
    [InlineData(1000, "Press Feint in 1 second")]
    [InlineData(1, "Press Feint in 1 second")]
    [InlineData(0, "Press Feint now")]
    public void Counts_to_the_press_instead_of_the_hit(int ms, string text)
    {
        Assert.Equal(text, Popup.Message("Feint", ms));
    }

    [Theory]
    [InlineData(0, "Finte jetzt einsetzen")]
    [InlineData(990, "Finte in 1 Sekunde einsetzen")]
    [InlineData(1100, "Finte in 2 Sekunden einsetzen")]
    public void German_countdown_keeps_the_same_press_time(int ms, string expected)
    {
        Assert.Equal(expected, Popup.Message("Finte", ms, german: true));
    }
}
