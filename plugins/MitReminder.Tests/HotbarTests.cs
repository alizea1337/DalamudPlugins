using System.Numerics;

namespace MitReminder.Tests;

public class HotbarTests
{
    [Theory]
    [InlineData(Bar.Normal, 0, 0, 0)]
    [InlineData(Bar.Normal, 9, 11, 11)]
    [InlineData(Bar.Normal, 10, 11, -1)]
    [InlineData(Bar.Normal, 0, 12, -1)]
    [InlineData(Bar.Cross, 10, 15, 15)]
    [InlineData(Bar.Cross, 17, 8, 8)]
    [InlineData(Bar.Cross, 18, 8, -1)]
    [InlineData(Bar.Cross, 9, 5, -1)]
    [InlineData(Bar.Cross, 10, -1, -1)]
    [InlineData(Bar.DoubleLeft, 13, 7, 7)]
    [InlineData(Bar.DoubleRight, 13, 7, 15)]
    [InlineData(Bar.DoubleRight, 17, 8, -1)]
    [InlineData(Bar.Expanded, 10, 5, -1)]
    public void Only_unambiguous_slots_on_active_sets_are_mapped(object mode, int bar, int index, int expected)
    {
        Assert.Equal(expected, Hotbar.Slot(Assert.IsType<Bar>(mode), bar, index));
    }

    [Fact]
    public void Empty_macro_replaced_and_invisible_slots_are_rejected_even_with_a_matching_icon()
    {
        var slot = new Button(true, true, true, 7549, 7549, 7549);
        Assert.True(slot.Matches(7549));
        Assert.False((slot with { Direct = false }).Matches(7549));
        Assert.False((slot with { Occupied = false }).Matches(7549));
        Assert.False((slot with { Visible = false }).Matches(7549));
        Assert.False((slot with { Command = 0 }).Matches(7549));
        Assert.False((slot with { Apparent = 7560 }).Matches(7549));
        Assert.False((slot with { Displayed = 7560 }).Matches(7549));
    }

    [Fact]
    public void Icon_origin_scale_rotation_and_ancestor_visibility_affect_the_same_rectangle()
    {
        var icon = new Node(new(10, 20), new(16), new(0.5f), 0, true);
        var parent = new Node(new(200, 300), default, new(2), MathF.PI / 2, true);
        Assert.True(Hotbar.Bounds(32, 32, [icon, parent], out var rect));
        Assert.Equal(112, rect.Min.X, 2);
        Assert.Equal(336, rect.Min.Y, 2);
        Assert.Equal(144, rect.Max.X, 2);
        Assert.Equal(368, rect.Max.Y, 2);
        Assert.False(Hotbar.Bounds(32, 32, [icon, parent with { Visible = false }], out _));
        Assert.False(Hotbar.Bounds(32, 32, [icon with { Scale = new Vector2(float.NaN) }], out _));
        Assert.False(Hotbar.Bounds(0, 32, [icon], out _));
    }
}
