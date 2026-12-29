using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class ReadyWaitTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static DateTime At(double seconds) => Start.AddSeconds(seconds);

    [Fact]
    public void WhatIsReadyBeforeTheFullTimeGoesOnAtOnce()
    {
        var up = false;
        var wait = new ReadyWait();
        wait.Begin(Start, 1.5, () => up);

        Assert.False(wait.Over(At(0.4)));
        up = true;
        Assert.True(wait.Over(At(0.5)));
        // It is over for good: what showed and went again doesn't bring the wait back.
        up = false;
        Assert.True(wait.Over(At(0.6)));
    }

    [Fact]
    public void WhatNeverGetsReadyGoesOnAfterTheFullTime()
    {
        var wait = new ReadyWait();
        wait.Begin(Start, 1.5, () => false);

        Assert.False(wait.Over(At(1.4)));
        Assert.True(wait.Over(At(1.5)));
    }

    [Fact]
    public void AWaitWithNothingToLookForTakesItsFullTime()
    {
        var wait = new ReadyWait();
        Assert.True(wait.Over(Start));

        wait.Begin(Start, 1.5, () => true);
        wait.Begin(Start, 1);
        Assert.False(wait.Over(At(0.9)));
        Assert.True(wait.Over(At(1)));
    }

    [Fact]
    public void AClearedWaitIsOver()
    {
        var wait = new ReadyWait();
        wait.Begin(Start, 1.5, () => false);
        wait.Clear();

        Assert.True(wait.Over(Start));
    }
}
