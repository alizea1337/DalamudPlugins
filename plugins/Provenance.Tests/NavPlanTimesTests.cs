using System;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Move;
using Xunit;

namespace Provenance.Tests;

public class NavPlanTimesTests
{
    [Fact]
    public async Task EveryMomentOfAPlanIsCountedOnceUnderItsPart()
    {
        var now = 0.0;
        var times = new PlanTimes(() => now);
        Assert.StartsWith("plan time 0.00 s", times.Line);

        // A walk searched for 3 s, 2 of them waiting for its tiles (on the search's own thread).
        using (times.Begin(PlanPart.Ground))
            await Task.Run(() =>
            {
                now += 1;
                now += 2;
                times.Waited(2);
            });
        // The flight map waited for, then a flight.
        now += 4;
        times.Waited(4);
        using (times.Begin(PlanPart.Flight)) now += 0.5;
        // The landing: a walk from it and a flight of its own are part of the check, the tiles it waits for are not.
        using (times.Begin(PlanPart.Landing))
        {
            using (times.Begin(PlanPart.Ground))
            {
                now += 1.25;
                times.Waited(1);
            }
            using (times.Begin(PlanPart.Flight)) now += 0.75;
        }
        // Shaping the way.
        now += 0.1;
        times.End();
        now += 60;

        Assert.Equal("plan time 9.60 s: tiles 7.00 (1.00 of it for the landing check), ground 1.00, flight 0.50, landing check 1.00, the rest 0.10", times.Line);
    }

    [Fact]
    public void WhatFollowsTheLandingCheckIsCountedOnItsOwnAgain()
    {
        var now = 0.0;
        var times = new PlanTimes(() => now);
        using (times.Begin(PlanPart.Landing)) now += 1;
        using (times.Begin(PlanPart.Ground)) now += 2;
        times.End();
        Assert.Contains("ground 2.00, flight 0.00, landing check 1.00, the rest 0.00", times.Line);
    }
}
