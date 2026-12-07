using System;
using Provenance.Core.Logic.Run;
using Xunit;

namespace Provenance.Tests;

public class RetryGateTests
{
    private static readonly DateTime T0 = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TheFirstTryGoesAtOnceAndIsLogged()
    {
        var gate = new RetryGate(TimeSpan.FromSeconds(30));
        Assert.True(gate.Due(T0));
        Assert.True(gate.Tried(T0));
    }

    [Fact]
    public void LaterTriesWaitTheirTurnAndAreNotLogged()
    {
        var gate = new RetryGate(TimeSpan.FromSeconds(30));
        gate.Tried(T0);
        Assert.False(gate.Due(T0.AddSeconds(1)));
        Assert.False(gate.Due(T0.AddSeconds(29)));
        Assert.True(gate.Due(T0.AddSeconds(30)));
        Assert.False(gate.Tried(T0.AddSeconds(30)));
        Assert.False(gate.Due(T0.AddSeconds(31)));
    }

    [Fact]
    public void ASettledMatterStartsAfresh()
    {
        var gate = new RetryGate(TimeSpan.FromSeconds(30));
        gate.Tried(T0);
        gate.Reset();
        Assert.True(gate.Due(T0.AddSeconds(1)));
        Assert.True(gate.Tried(T0.AddSeconds(1)));
    }
}
