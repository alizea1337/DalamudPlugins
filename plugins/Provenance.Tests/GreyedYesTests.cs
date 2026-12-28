using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>The log says what came of a Yes that was clicked while the game still had it greyed out.</summary>
public sealed class GreyedYesTests
{
    private static readonly DateTime T0 = new(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    [Fact]
    public void The_window_that_closes_is_said_once_with_its_time()
    {
        var click = new GreyedYes();
        click.Clicked(At(0), 7, "Buy it?", greyed: true);
        Assert.Null(click.Outcome(At(0.1), 7, "Buy it?"));
        Assert.Equal("closed 0.4 s after the click", click.Outcome(At(0.4), 0, null));
        Assert.Null(click.Outcome(At(0.5), 0, null));
        Assert.False(click.Watching);
    }

    [Fact]
    public void Another_question_under_the_same_id_means_the_first_one_closed()
    {
        var click = new GreyedYes();
        click.Clicked(At(0), 7, "Buy it?", greyed: true);
        Assert.Equal("closed 0.2 s after the click", click.Outcome(At(0.2), 7, "Are you sure?"));
    }

    [Fact]
    public void A_window_still_there_is_said_after_a_second_and_a_half()
    {
        var click = new GreyedYes();
        click.Clicked(At(0), 7, "Buy it?", greyed: true);
        Assert.Null(click.Outcome(At(1.4), 7, "Buy it?"));
        Assert.Equal("still open 1.5 s after the click", click.Outcome(At(1.5), 7, "Buy it?"));
        Assert.False(click.Watching);
    }

    [Fact]
    public void Later_clicks_on_the_same_question_are_told_apart_from_the_first()
    {
        // The click itself enables the button, so the next one no longer finds it greyed out.
        var click = new GreyedYes();
        click.Clicked(At(0), 7, "Buy it?", greyed: true);
        click.Clicked(At(0.5), 7, "Buy it?", greyed: false);
        Assert.Equal("closed 0.6 s after the click, 1 more click in between", click.Outcome(At(0.6), 0, null));
    }

    [Fact]
    public void A_yes_that_could_be_clicked_is_not_watched()
    {
        var click = new GreyedYes();
        click.Clicked(At(0), 7, "Buy it?", greyed: false);
        Assert.False(click.Watching);
        Assert.Null(click.Outcome(At(2), 0, null));
    }
}
