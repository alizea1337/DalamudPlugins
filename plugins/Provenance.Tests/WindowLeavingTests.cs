using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

/// <summary>Leaving a counter's windows: what each look at them does until they are gone, or their time is up.</summary>
public sealed class WindowLeavingTests
{
    private static readonly DateTime Start = DateTime.UnixEpoch;

    private static LeavingStep Look(double seconds, bool open, bool occupied, bool sceneBusy)
    {
        var leaving = new WindowLeaving();
        leaving.Begin(Start, TimeSpan.FromSeconds(5));
        return leaving.Next(Start.AddSeconds(seconds), open, occupied, sceneBusy);
    }

    [Theory]
    [InlineData(true, true, false, LeavingStep.Close)]
    // A window that stays open after the game let the character go is still closed.
    [InlineData(true, false, false, LeavingStep.Close)]
    // Nothing is sent between the game's scene steps.
    [InlineData(true, true, true, LeavingStep.Wait)]
    // The vendor's menu can come back a moment after its shop closed: held by the game, the character hasn't left.
    [InlineData(false, true, false, LeavingStep.Wait)]
    [InlineData(false, true, true, LeavingStep.Wait)]
    [InlineData(false, false, false, LeavingStep.Done)]
    public void Until_the_time_is_up_windows_are_closed_whenever_the_game_is_calm(bool open, bool occupied, bool sceneBusy, LeavingStep step)
    {
        Assert.Equal(step, Look(0, open, occupied, sceneBusy));
        Assert.Equal(step, Look(5, open, occupied, sceneBusy));
    }

    [Theory]
    [InlineData(true, true, false, LeavingStep.TimedOut)]
    [InlineData(true, false, false, LeavingStep.TimedOut)]
    [InlineData(true, true, true, LeavingStep.TimedOut)]
    // Held for something else: the caller, who knows that no window is open, may go on.
    [InlineData(false, true, false, LeavingStep.TimedOut)]
    // Everything went in the end: no failure, however late.
    [InlineData(false, false, false, LeavingStep.Done)]
    public void After_that_nothing_is_closed_any_more(bool open, bool occupied, bool sceneBusy, LeavingStep step)
        => Assert.Equal(step, Look(5.1, open, occupied, sceneBusy));

    [Fact]
    public void A_menu_expected_back_is_waited_for_before_a_free_character_counts_as_gone()
    {
        var leaving = new WindowLeaving();
        leaving.Begin(Start, TimeSpan.FromSeconds(5), menuBack: TimeSpan.FromSeconds(1));
        Assert.Equal(LeavingStep.Wait, leaving.Next(Start, open: false, occupied: false, sceneBusy: false));
        Assert.Equal(LeavingStep.Wait, leaving.Next(Start.AddSeconds(0.3), open: false, occupied: true, sceneBusy: false));
        Assert.Equal(LeavingStep.Wait, leaving.Next(Start.AddSeconds(0.6), open: false, occupied: false, sceneBusy: false));
        // It never came.
        Assert.Equal(LeavingStep.Done, leaving.Next(Start.AddSeconds(1), open: false, occupied: false, sceneBusy: false));

        // It came and was closed: nothing else is waited for.
        leaving.Begin(Start, TimeSpan.FromSeconds(5), menuBack: TimeSpan.FromSeconds(1));
        Assert.Equal(LeavingStep.Close, leaving.Next(Start.AddSeconds(0.3), open: true, occupied: true, sceneBusy: false));
        Assert.Equal(LeavingStep.Done, leaving.Next(Start.AddSeconds(0.6), open: false, occupied: false, sceneBusy: false));
    }

    [Fact]
    public void Each_visit_gets_its_own_time()
    {
        var leaving = new WindowLeaving();
        // Never begun: nothing is this visit's to close.
        Assert.Equal(LeavingStep.TimedOut, leaving.Next(Start, open: true, occupied: true, sceneBusy: false));

        leaving.Begin(Start, TimeSpan.FromSeconds(5));
        Assert.False(leaving.Late(Start.AddSeconds(5)));
        Assert.True(leaving.Late(Start.AddSeconds(6)));

        leaving.Begin(Start.AddSeconds(10), TimeSpan.FromSeconds(30));
        Assert.Equal(LeavingStep.Close, leaving.Next(Start.AddSeconds(39), open: true, occupied: true, sceneBusy: false));
        Assert.True(leaving.Late(Start.AddSeconds(41)));
    }
}
