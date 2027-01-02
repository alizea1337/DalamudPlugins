using System.Drawing;
using System.Numerics;
using Provenance.Core.Logic.Appearance;
using Xunit;

namespace Provenance.Tests;

public sealed class LogButtonTests
{
    private static readonly RectangleF Screen = new(0, 0, 1600, 900);

    [Fact]
    public void The_crafting_shortcut_sits_below_the_recommendation_in_the_middle_column()
    {
        // Measured on the 947 x 668 Crafting Log capture. The last line of text ends at y=578.
        var log = new LogButtonTarget(LogButtonKind.Crafting, new(22, 23, 896, 638), 1, new(209, 579, 320, 70));
        var button = LogButtonLayout.ForLog(log, new(0, 0, 947, 668), new(110, 40), 6, compactSize: 40);

        Assert.Equal(110, button.Width);
        Assert.True(new RectangleF(203, 585, 327, 65).Contains(button));
        Assert.Equal(649, button.Bottom);
        Assert.InRange(button.Left + button.Width / 2, 365, 369);
        Assert.False(new RectangleF(26, 26, 888, 31).IntersectsWith(button));
    }

    [Theory]
    [InlineData(.8f, 1f)]
    [InlineData(1f, 1.5f)]
    [InlineData(1.5f, 1f)]
    [InlineData(2f, 2f)]
    public void The_button_stays_at_the_bottom_centre_when_the_game_and_plugin_scale_independently(float game, float ui)
    {
        var window = new RectangleF(60, 110, 900 * game, 650 * game);
        var space = new RectangleF(60 + 189 * game, 110 + 556 * game, 320 * game, 70 * game);
        var log = new LogButtonTarget(LogButtonKind.Crafting, window, 1, space);
        var button = LogButtonLayout.ForLog(log, new(0, 0, 2048, 1536), new Vector2(130, 40) * ui, 6);

        Assert.True(space.Contains(button));
        Assert.Equal(130 * ui, button.Width);
        Assert.Equal(space.Left + space.Width / 2, button.Left + button.Width / 2, 2);
        Assert.Equal(space.Bottom, button.Bottom, 2);
    }

    [Fact]
    public void The_calculator_stays_below_characteristics_when_another_log_covers_only_the_label()
    {
        var space = new RectangleF(309, 676, 320, 70);
        var craft = new LogButtonTarget(LogButtonKind.Crafting, new(120, 120, 900, 650), 1, space);
        var gathering = new RectangleF(510, 100, 800, 700);
        var button = LogButtonLayout.ForLog(craft, Screen, new(130, 40), 6, [gathering], 40);

        Assert.Equal(new RectangleF(449, 706, 40, 40), button);
        Assert.False(RectangleF.Inflate(button, 6, 6).IntersectsWith(gathering));
    }

    [Fact]
    public void A_full_missing_covered_or_clipped_panel_uses_a_clear_edge_and_never_the_job_name()
    {
        var window = new RectangleF(120, 120, 900, 650);
        var space = new RectangleF(309, 676, 320, 70);
        var craft = new LogButtonTarget(LogButtonKind.Crafting, window, 1, space);
        var other = new RectangleF(400, 600, 800, 200);
        var size = new Vector2(130, 40);
        var clipped = new RectangleF(0, 0, 1600, 700);
        RectangleF[] buttons =
        [
            LogButtonLayout.ForLog(craft with { Anchor = new(309, 732, 320, 14) }, Screen, size, 6),
            LogButtonLayout.ForLog(craft with { Anchor = default }, Screen, size, 6),
            LogButtonLayout.ForLog(craft, Screen, size, 6, [other], 40),
            LogButtonLayout.ForLog(craft, clipped, size, 6)
        ];
        foreach (var button in buttons)
        {
            Assert.False(button.IsEmpty);
            Assert.False(window.IntersectsWith(button));
        }
        Assert.False(other.IntersectsWith(buttons[2]));
        Assert.True(clipped.Contains(buttons[3]));
        Assert.True(LogButtonLayout.ForLog(craft, window, size, 6, [other], 40).IsEmpty);
    }

    [Fact]
    public void The_other_logs_keep_their_title_bar_button()
    {
        var title = new RectangleF(100, 100, 700, 48);
        foreach (var kind in new[] { LogButtonKind.Gathering, LogButtonKind.Cosmic })
        {
            var log = new LogButtonTarget(kind, new(100, 100, 700, 500), 1, title);
            Assert.True(title.Contains(LogButtonLayout.ForLog(log, Screen, new(130, 40), 6)));
        }
    }

    [Fact]
    public void The_button_tracks_the_upper_right_corner_of_the_scaled_native_frame()
    {
        var window = new RectangleF(180, 95, 820, 590);
        Assert.Equal(new RectangleF(880, 49, 120, 40), LogButtonLayout.Place(window, Screen, new Vector2(120, 40), 6));
    }

    [Theory]
    [InlineData(-40, -20, 1)]
    [InlineData(1060, -20, 1)]
    [InlineData(1060, 645, 1)]
    [InlineData(0, 645, 1)]
    [InlineData(120, 0, 2)]
    [InlineData(820, 150, 2)]
    public void Scaled_buttons_stay_inside_the_work_area_and_off_the_native_window(int x, int y, int scale)
    {
        var window = new RectangleF(x, y, 600, 400);
        var area = new RectangleF(20, 30, 1540, 850);
        var button = LogButtonLayout.Place(window, area, new Vector2(135, 40) * scale, 6 * scale);
        Assert.False(button.IsEmpty);
        Assert.True(area.Contains(button));
        Assert.False(window.IntersectsWith(button));
    }

    [Fact]
    public void Two_logs_can_share_an_edge_without_hiding_a_control_or_each_others_button()
    {
        var craft = new RectangleF(100, 120, 700, 530);
        var gather = new RectangleF(205, 120, 600, 500);
        var size = new Vector2(150, 40);
        var first = LogButtonLayout.Place(craft, Screen, size, 6, [gather]);
        var second = LogButtonLayout.Place(gather, Screen, size, 6, [craft, first]);
        Assert.False(first.IntersectsWith(second));
        foreach (var button in new[] { first, second })
        {
            Assert.False(button.IsEmpty);
            Assert.False(craft.IntersectsWith(button));
            Assert.False(gather.IntersectsWith(button));
        }
    }

    [Fact]
    public void A_full_height_log_uses_a_side_and_avoids_the_neighbouring_window()
    {
        var craft = new RectangleF(300, 0, 630, 900);
        var gather = new RectangleF(930, 0, 500, 900);
        var button = LogButtonLayout.Place(craft, Screen, new Vector2(120, 40), 6, [gather]);
        Assert.False(button.IsEmpty);
        Assert.True(button.Right < craft.Left);
    }

    [Fact]
    public void A_closed_log_or_no_free_space_hides_the_button()
    {
        var size = new Vector2(150, 40);
        Assert.True(LogButtonLayout.Place(default, Screen, size, 6).IsEmpty);
        Assert.True(LogButtonLayout.Place(Screen, Screen, size, 6).IsEmpty);
        Assert.True(LogButtonLayout.Place(new RectangleF(-900, -820, 400, 400), Screen, size, 6).IsEmpty);
        Assert.True(LogButtonLayout.Place(new RectangleF(120, 80, 320, 320), Screen, new Vector2(1700, 40), 6).IsEmpty);
    }

    [Fact]
    public void A_crafting_log_needs_a_recipe_but_an_unreadable_gathering_row_can_open_the_picker()
    {
        Assert.False(new LogButtonTarget(LogButtonKind.Crafting, Screen, 0).Available);
        Assert.True(new LogButtonTarget(LogButtonKind.Cosmic, Screen, 39).Available);
        var picker = new LogButtonTarget(LogButtonKind.Gathering, Screen, 0);
        Assert.True(picker.Available);
        Assert.False((picker with { Window = default }).Available);
    }

    [Fact]
    public void A_click_needs_a_fresh_matching_frame_and_can_be_delivered_only_once()
    {
        var click = new LogButtonClick();
        var recipe = new LogButtonTarget(LogButtonKind.Crafting, Screen, 99);
        var item = new LogButtonTarget(LogButtonKind.Gathering, Screen, 99);
        click.Request(item);
        Assert.Null(click.Take());
        click.Check(recipe, item);
        Assert.Equal(item, click.Take());
        Assert.Null(click.Take());
        click.Request(recipe);
        click.Check(recipe, item);
        Assert.Equal(recipe, click.Take());
    }

    [Fact]
    public void A_changed_hidden_or_moved_log_discards_the_click_even_if_the_selection_later_returns()
    {
        var target = new LogButtonTarget(LogButtonKind.Crafting, Screen, 99);
        foreach (var other in new[]
        {
            target with { Selection = 100 }, target with { Log = LogButtonKind.Cosmic },
            target with { Window = new RectangleF(20, 0, 500, 300) }, default
        })
        {
            var click = new LogButtonClick();
            click.Request(target);
            click.Check(other, default);
            Assert.Null(click.Take());
            click.Check(target, default);
            Assert.Null(click.Take());
        }
    }

    [Fact]
    public void An_item_that_disappears_cannot_be_substituted_with_the_picker_after_a_click()
    {
        var click = new LogButtonClick();
        var item = new LogButtonTarget(LogButtonKind.Gathering, Screen, 99);
        click.Request(item);
        click.Check(default, item with { Selection = 0 });
        Assert.Null(click.Take());
    }

    [Theory]
    [InlineData(0.8f)]
    [InlineData(1f)]
    [InlineData(1.5f)]
    public void The_button_sits_on_the_logs_title_bar_between_its_title_and_native_controls(float scale)
    {
        var log = new RectangleF(40, 100, 800 * scale, 470 * scale);
        var title = new RectangleF(40, 100, log.Width, 44 * scale);
        var button = LogButtonLayout.Place(log, Screen, new Vector2(130, 40) * scale, 6, title: title);
        Assert.True(title.Contains(button));
        Assert.True(button.Left >= log.Left + log.Width * .45f);
        Assert.True(button.Right <= log.Right - log.Width * .2f);
    }

    [Fact]
    public void A_thin_title_never_covers_log_contents_and_an_occupied_title_uses_an_edge()
    {
        var log = new RectangleF(120, 100, 700, 500);
        var title = new RectangleF(120, 100, 700, 26);
        var size = new Vector2(130, 40);
        var button = LogButtonLayout.Place(log, Screen, size, 6, title: title);
        Assert.True(button.IntersectsWith(title));
        Assert.True(button.Bottom <= title.Bottom);
        var elsewhere = LogButtonLayout.Place(log, Screen, size, 6, [button], title);
        Assert.False(elsewhere.IsEmpty);
        Assert.False(elsewhere.IntersectsWith(log));
        Assert.False(elsewhere.IntersectsWith(button));
    }

    [Fact]
    public void An_extra_update_before_drawing_keeps_a_click_only_if_the_log_is_unchanged()
    {
        var click = new LogButtonClick();
        var target = new LogButtonTarget(LogButtonKind.Gathering, Screen, 37);
        click.Request(target);
        click.Check(default, target);
        click.Check(default, target);
        Assert.Equal(target, click.Take());
        Assert.Null(click.Take());

        click.Request(target);
        click.Check(default, target);
        click.Check(default, target with { Selection = 38 });
        click.Check(default, target);
        Assert.Null(click.Take());
    }

    [Fact]
    public void A_narrow_log_keeps_a_compact_shortcut_on_the_title_before_trying_an_edge()
    {
        var log = new RectangleF(50, 100, 300, 450);
        var title = new RectangleF(50, 100, 300, 46);
        var button = LogButtonLayout.Place(log, Screen, new(113, 40), 6, title: title, compactSize: 40);
        Assert.True(title.Contains(button));
        Assert.Equal(40, button.Width);
        Assert.Equal(40, button.Height);
    }

    [Fact]
    public void A_cut_off_title_uses_the_visible_space_between_the_name_and_the_native_controls()
    {
        var log = new RectangleF(1080, 100, 800, 450);
        var title = new RectangleF(1080, 100, 800, 46);
        var button = LogButtonLayout.Place(log, Screen, new(113, 40), 6, title: title, compactSize: 40);
        Assert.True(Screen.Contains(button));
        Assert.True(title.Contains(button));
        Assert.True(button.Left >= log.Left + log.Width * .45f);
        Assert.Equal(113, button.Width);
    }

    [Fact]
    public void A_command_needs_exactly_one_visible_log_even_when_the_recipe_is_unreadable()
    {
        var item = new LogButtonTarget(LogButtonKind.Gathering, Screen, 17);
        var recipe = new LogButtonTarget(LogButtonKind.Crafting, Screen, 543);
        Assert.Null(LogButtonTarget.ForCommand(default, default));
        Assert.Null(LogButtonTarget.ForCommand(recipe, item));
        Assert.Null(LogButtonTarget.ForCommand(recipe with { Selection = 0 }, item));
        Assert.Equal(recipe, LogButtonTarget.ForCommand(recipe, default));
        Assert.Equal(item, LogButtonTarget.ForCommand(default, item));
        var picker = item with { Selection = 0 };
        Assert.Equal(picker, LogButtonTarget.ForCommand(default, picker));
    }

    [Theory]
    [InlineData(580)]
    [InlineData(585)]
    public void A_neighbour_within_the_gap_shifts_the_button_along_the_title(float left)
    {
        var log = new RectangleF(100, 170, 600, 370);
        var other = new RectangleF(left, 170, 520, 370);
        var title = new RectangleF(100, 170, 600, 50);
        var button = LogButtonLayout.Place(log, Screen, new(104, 40), 6, [other], title, 40);
        Assert.True(title.Contains(button));
        Assert.Equal(left - 6, button.Right);
    }

    [Fact]
    public void A_title_on_the_bottom_edge_keeps_a_visible_button_above_the_contents()
    {
        var log = new RectangleF(50, 675, 600, 370);
        var title = new RectangleF(50, 675, 600, 64);
        var area = new RectangleF(0, 0, 1280, 720);
        var button = LogButtonLayout.Place(log, area, new(104, 40), 6, title: title);
        Assert.True(title.Contains(button));
        Assert.Equal(720, button.Bottom);
    }
}
