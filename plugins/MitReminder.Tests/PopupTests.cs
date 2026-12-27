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
    [InlineData(10000, "Press in 10 seconds")]
    [InlineData(2000, "Press in 2 seconds")]
    [InlineData(1000, "Press in 1 second")]
    [InlineData(1, "Press in 1 second")]
    [InlineData(0, "Press now")]
    public void Counts_to_the_press_instead_of_the_hit(int ms, string text)
    {
        Assert.Equal(text, Popup.Cue(ms));
    }

    [Theory]
    [InlineData(0, "Press now")]
    [InlineData(990, "Press in 1 second")]
    [InlineData(1100, "Press in 2 seconds")]
    public void Imported_action_aliases_use_the_English_countdown(int ms, string expected)
    {
        var skill = Assert.IsType<Skill>(Actions.Find("Zermürben", 90));
        Assert.Equal("Feint", skill.Name);
        Assert.Equal(expected, Popup.Cue(ms));
    }
}
