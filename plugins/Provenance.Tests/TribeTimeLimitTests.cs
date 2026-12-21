using System;
using Provenance.Modules.Tribes.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class TribeTimeLimitTests
{
    private static readonly DateTime Started = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TheRunEndsAtTheLimitFromItsStart()
    {
        Assert.False(TribeTimeLimit.Reached(Started, Started.AddMinutes(59), 60, busy: false));
        Assert.True(TribeTimeLimit.Reached(Started, Started.AddMinutes(60), 60, busy: false));
    }

    [Fact]
    public void ZeroMeansNoLimit()
        => Assert.False(TribeTimeLimit.Reached(Started, Started.AddDays(1), 0, busy: false));

    [Fact]
    public void ANodeAHandInOrAFightUnderWayIsFinishedFirst()
    {
        Assert.False(TribeTimeLimit.Reached(Started, Started.AddMinutes(61), 60, busy: true));
        Assert.True(TribeTimeLimit.Reached(Started, Started.AddMinutes(62), 60, busy: false));
    }
}
