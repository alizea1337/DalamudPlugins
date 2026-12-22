using System;
using Provenance.Modules.GrandCompany.Logic;
using Xunit;

namespace Provenance.Tests;

/// <summary>Closing the personnel officer's windows: a close the game swallowed is sent once more, never a third time.</summary>
public sealed class CompanyDismissalTests
{
    private const ushort Board = 12, Menu = 15;
    private readonly CompanyDismissal dismissal = new();

    private bool Close(ushort window, int milliseconds) => dismissal.Next(window, DateTime.UnixEpoch.AddMilliseconds(milliseconds));

    [Fact]
    public void A_window_still_open_after_two_seconds_is_closed_once_more()
    {
        Assert.True(Close(Board, 0));
        Assert.False(Close(Board, 350));
        Assert.False(Close(Board, 1900));
        Assert.True(Close(Board, 2000));
        Assert.False(Close(Board, 2400));
        Assert.False(Close(Board, 10000));
    }

    [Fact]
    public void Another_window_starts_over()
    {
        Assert.True(Close(Board, 0));
        Assert.True(Close(Menu, 400));
        Assert.False(Close(Menu, 2000));
        Assert.True(Close(Menu, 2400));
        Assert.False(Close(Menu, 5000));
    }

    [Fact]
    public void A_new_visit_starts_over_with_the_same_window()
    {
        Assert.True(Close(Board, 0));
        Assert.True(Close(Board, 2000));

        dismissal.Reset();

        Assert.True(Close(Board, 2100));
        Assert.False(Close(Board, 4000));
        Assert.True(Close(Board, 4100));
        Assert.False(Close(Board, 9000));
    }
}
