using System.Linq;
using Provenance.Core.Logic.Quests;
using Xunit;

namespace Provenance.Tests;

public class SkipMenuTests
{
    [Fact]
    public void Without_the_menu_the_cutscene_is_left_alone()
        => Assert.Equal(SkipMenuStep.None, new SkipMenu().Next(open: false, ready: false));

    [Fact]
    public void A_menu_whose_list_isnt_ready_is_waited_for_and_nothing_behind_it_clicked()
    {
        var menu = new SkipMenu();
        Assert.Equal(SkipMenuStep.Wait, menu.Next(open: true, ready: false));
        Assert.False(menu.Closed);
        Assert.Equal(SkipMenuStep.Click, menu.Next(open: true, ready: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_menu_that_never_goes_away_is_given_up_and_the_cutscene_plays_on(bool ready)
    {
        var menu = new SkipMenu();
        var steps = Enumerable.Range(0, SkipMenu.Tries + 5).Select(_ => menu.Next(open: true, ready)).ToList();
        Assert.Equal(SkipMenu.Tries, steps.Count(s => s != SkipMenuStep.None));
        Assert.All(steps.Skip(SkipMenu.Tries), s => Assert.Equal(SkipMenuStep.None, s));
        // The cutscene ended by itself in the end: nothing was skipped.
        menu.Next(open: false, ready: false);
        Assert.False(menu.Closed);
    }

    [Fact]
    public void The_menu_is_answered_once_it_is_gone_after_a_click()
    {
        var menu = new SkipMenu();
        menu.Next(open: true, ready: true);
        Assert.False(menu.Closed);
        menu.Next(open: false, ready: false);
        Assert.True(menu.Closed);
    }

    [Fact]
    public void A_menu_the_player_closed_before_any_click_was_not_answered()
    {
        var menu = new SkipMenu();
        menu.Next(open: true, ready: false);
        menu.Next(open: false, ready: false);
        Assert.False(menu.Closed);
    }
}
