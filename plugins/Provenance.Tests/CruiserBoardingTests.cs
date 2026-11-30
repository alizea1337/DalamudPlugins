using System;
using Provenance.Modules.Cosmic.Logic;
using Xunit;

namespace Provenance.Tests;

public class CruiserBoardingTests
{
    private static readonly DateTime Arrival = DateTime.UnixEpoch;
    private const ulong Cruiser = 123, Other = 456;

    [Fact]
    public void MountedArrivalSettlesAndGetsOffBeforeTalking()
    {
        var visit = Arrive();
        Assert.Equal(CruiserAction.Wait, Next(visit, 0, mounted: true));
        Assert.Equal(CruiserAction.Wait, Next(visit, 1, mounted: true, occupied: true));
        Assert.Equal(CruiserAction.Dismount, Next(visit, 2, mounted: true));
        Assert.Equal(CruiserAction.Wait, Next(visit, 2.2));
        Assert.Equal(CruiserAction.Interact, Next(visit, 4));
    }

    [Fact]
    public void WithheldInteractionsCanOutlastTheOldRetryLimit()
    {
        var visit = Arrive();
        for (var seconds = 1; seconds <= 15; seconds += 2)
        {
            Assert.Equal(CruiserAction.Interact, Next(visit, seconds));
            visit.Attempted(Arrival.AddSeconds(seconds), Cruiser, false);
        }
        Assert.Equal(CruiserAction.Interact, Next(visit, 17));
        visit.Attempted(Arrival.AddSeconds(17), Cruiser, true);
        Assert.Equal(CruiserAction.Wait, Next(visit, 19));
        Assert.Equal(CruiserAction.AdvanceTalk, Next(visit, 20, CruiserWindow.Talk, sceneBusy: true, sceneActor: Cruiser));
        Assert.Equal(CruiserAction.Wait, Next(visit, 22));
    }

    [Fact]
    public void LastAcceptedRequestStillGetsItsMenuAndSelectsTravelOnlyOnce()
    {
        var visit = Arrive();
        for (var i = 0; i < 6; i++)
        {
            var seconds = 0.5 + i * 4;
            Assert.Equal(CruiserAction.Interact, Next(visit, seconds));
            visit.Attempted(Arrival.AddSeconds(seconds), Cruiser, true);
        }
        Assert.Equal(CruiserAction.Wait, Next(visit, 24.5));
        Assert.Equal(CruiserAction.Wait, Next(visit, 24.75, CruiserWindow.Menu, sceneBusy: true, targetActor: Cruiser));
        Assert.False(visit.Expired(Arrival.AddSeconds(25.5)));
        Assert.Equal(CruiserAction.SelectTravel, Next(visit, 25.5, CruiserWindow.Menu, targetActor: Cruiser));
        Assert.Equal(CruiserAction.Wait, Next(visit, 26, CruiserWindow.Menu, targetActor: Cruiser));
        Assert.Equal(CruiserAction.AdvanceTalk, Next(visit, 27, CruiserWindow.Talk, sceneActor: Cruiser));
        Assert.Equal(CruiserAction.Wait, Next(visit, 28, CruiserWindow.Picker, sceneBusy: true));
        Assert.Equal(CruiserAction.SelectPlanet, Next(visit, 29, CruiserWindow.Picker));
    }

    [Fact]
    public void AConversationThatStartsLateHasTimeForItsDialogueAndPicker()
    {
        var visit = Arrive();
        visit.Attempted(Arrival.AddSeconds(24), Cruiser, true);
        Assert.False(visit.Expired(Arrival.AddSeconds(27)));
        Assert.Equal(CruiserAction.AdvanceTalk, Next(visit, 27, CruiserWindow.Talk, sceneActor: Cruiser));
        Assert.Equal(CruiserAction.SelectTravel, Next(visit, 39, CruiserWindow.Menu, targetActor: Cruiser));
        Assert.False(visit.Expired(Arrival.AddSeconds(52)));
        Assert.Equal(CruiserAction.Wait, Next(visit, 52, CruiserWindow.Menu, targetActor: Cruiser));
        Assert.True(visit.Expired(Arrival.AddSeconds(55)));
    }

    [Fact]
    public void PausingWithThePickerOpenPreservesTheFlightAndItsRemainingTime()
    {
        var visit = Arrive();
        visit.Attempted(Arrival.AddSeconds(1), Cruiser, true);
        Assert.Equal(CruiserAction.SelectTravel, Next(visit, 3, CruiserWindow.Menu, sceneActor: Cruiser));

        visit.ResumeAfter(TimeSpan.FromMinutes(1));
        Assert.False(visit.Expired(Arrival.AddSeconds(75)));
        Assert.Equal(CruiserAction.Wait, Next(visit, 75, CruiserWindow.Picker, sceneActor: Other));
        Assert.Equal(CruiserAction.SelectPlanet, Next(visit, 75, CruiserWindow.Picker));
        Assert.True(visit.Expired(Arrival.AddSeconds(78)));
    }

    [Fact]
    public void UnrelatedWindowsStayWithTheirOwner()
    {
        var visit = Arrive();
        Assert.Equal(CruiserAction.Wait, Next(visit, 1, CruiserWindow.Menu, targetActor: Cruiser));
        visit.Attempted(Arrival.AddSeconds(2), Cruiser, false);
        Assert.Equal(CruiserAction.Wait, Next(visit, 3, CruiserWindow.Talk, targetActor: Cruiser));
        visit.Attempted(Arrival.AddSeconds(4), Cruiser, true);
        Assert.Equal(CruiserAction.Wait, Next(visit, 4.5, CruiserWindow.Picker));
        Assert.Equal(CruiserAction.Wait, Next(visit, 4.5, CruiserWindow.Talk));
        Assert.Equal(CruiserAction.Wait, Next(visit, 5, CruiserWindow.Menu, sceneActor: Other, targetActor: Cruiser));
        Assert.Equal(CruiserAction.Wait, Next(visit, 5, CruiserWindow.Menu, sceneActor: 0xE0000000, targetActor: Other));
        Assert.Equal(CruiserAction.Wait, Next(visit, 6, CruiserWindow.Blocked));
        Assert.Equal(CruiserAction.SelectTravel, Next(visit, 7, CruiserWindow.Menu, sceneActor: Cruiser, targetActor: Other));
        Assert.Equal(CruiserAction.SelectPlanet, Next(visit, 8, CruiserWindow.Picker));
        visit.Arrive(Arrival.AddSeconds(10));
        Assert.Equal(CruiserAction.Wait, Next(visit, 11, CruiserWindow.Picker));
    }

    private static CruiserBoarding Arrive()
    {
        var visit = new CruiserBoarding();
        visit.Arrive(Arrival);
        return visit;
    }

    private static CruiserAction Next(CruiserBoarding visit, double seconds, CruiserWindow window = CruiserWindow.None,
        bool sceneBusy = false, bool occupied = false, bool mounted = false, ulong sceneActor = 0, ulong targetActor = 0)
        => visit.Next(Arrival.AddSeconds(seconds), window, sceneBusy, occupied, mounted, sceneActor, targetActor);
}
