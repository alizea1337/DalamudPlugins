using System;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

public sealed class FishGuideLandingTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [Fact]
    public void The_Merchant_Visit_Starts_Once_After_Disembarking_And_Finishes_The_Voyage()
    {
        var catches = new Catches();
        var landing = new FishGuideLanding(catches, Now.AddHours(1));
        Assert.True(landing.ReturnForSale(Now, true, 9));
        landing.Tick(Now, LandingPlace.Aboard, true, 9);
        landing.Tick(Now.AddSeconds(1), LandingPlace.Loading, true, 0);
        Assert.Equal(0, catches.Visits);
        landing.Tick(Now.AddSeconds(2), LandingPlace.Ashore, true, 9);
        Assert.Equal("At the merchant", landing.Status);
        catches.Finished = true;
        landing.Tick(Now.AddSeconds(3), LandingPlace.Ashore, true, 12);
        Assert.True(landing.Finished);
        Assert.Equal(1, catches.Visits);
        Assert.Null(landing.Failure);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("disabled")]
    [InlineData("run limit")]
    [InlineData("other duty")]
    public void Interruptions_Close_An_Open_Visit_And_Keep_An_Unconfirmed_Sale_From_Repeating(string cause)
    {
        var catches = new Catches { CloseProblem = "Check your last sale." };
        var landing = new FishGuideLanding(catches, Now.AddMinutes(2));
        landing.ReturnForSale(Now, true, 9);
        landing.Tick(Now, LandingPlace.Ashore, true, 9);
        if (cause == "stop") landing.Close();
        else landing.Tick(cause == "run limit" ? Now.AddMinutes(2) : Now,
            cause == "other duty" ? LandingPlace.OtherDuty : LandingPlace.Ashore, cause != "disabled", 9);
        landing.Tick(Now.AddMinutes(3), LandingPlace.Ashore, true, 9);
        landing.Close();
        Assert.True(landing.Finished);
        Assert.Equal("Check your last sale.", landing.Failure);
        Assert.Equal((1, 1, 1), (catches.Visits, catches.Ticks, catches.Closed));
    }

    [Fact]
    public void Waiting_For_The_Player_To_Disembark_Has_A_Bound_Even_Without_A_Security_Limit()
    {
        var catches = new Catches();
        var landing = new FishGuideLanding(catches, Now.AddHours(1));
        landing.ReturnForSale(Now, true, 2);
        landing.Tick(Now.AddMinutes(35), LandingPlace.Aboard, true, 2);
        Assert.False(landing.Finished);
        landing.Tick(Now.AddMinutes(40), LandingPlace.Loading, true, 0);
        Assert.True(landing.Finished);
        Assert.Contains("disembark", landing.Failure);
        Assert.Equal(0, catches.Visits);
    }

    [Theory]
    [InlineData(true, false, false, 129, LandingPlace.Loading)]
    [InlineData(false, false, false, 0, LandingPlace.Loading)]
    [InlineData(false, true, true, 900, LandingPlace.Aboard)]
    [InlineData(false, false, false, 900, LandingPlace.Aboard)]
    [InlineData(false, false, true, 777, LandingPlace.OtherDuty)]
    [InlineData(false, false, false, 129, LandingPlace.Ashore)]
    public void The_Director_Disappearing_Before_The_Territory_Changes_Cannot_Start_A_Sale(
        bool loading, bool ship, bool inDuty, uint territory, object expected)
        => Assert.Equal(expected, FishGuideLanding.Place(loading, ship, inDuty, territory, 900));

    [Theory]
    [InlineData(false, 9, true)]
    [InlineData(true, 10, true)]
    [InlineData(true, 9, false)]
    public void A_Voyage_With_No_Reason_To_Visit_Ends_Without_Waiting(bool enabled, int freeSlots, bool catchesInBags)
    {
        var catches = new Catches { Candidates = catchesInBags };
        var landing = new FishGuideLanding(catches, Now.AddHours(1));
        Assert.False(landing.ReturnForSale(Now, enabled, freeSlots));
        landing.Close();
        Assert.Equal(0, catches.Visits);
    }

    [Fact]
    public void Making_Space_Or_Using_The_Catches_Aboard_Cancels_The_Planned_Shop_Visit()
    {
        var catches = new Catches();
        var landing = new FishGuideLanding(catches, Now.AddHours(1));
        landing.ReturnForSale(Now, true, 2);
        landing.Tick(Now.AddMinutes(2), LandingPlace.Ashore, true, 10);
        Assert.True(landing.Finished);
        Assert.Equal(0, catches.Visits);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void The_First_Catch_Hitting_The_Reserve_Can_Arrive_After_The_Owned_Rod_Stops(bool receipt, int visits)
    {
        var catches = new Catches { Candidates = false };
        var landing = new FishGuideLanding(catches, Now.AddHours(1));
        Assert.True(landing.ReturnForSale(Now, true, 2, windingDownCast: true));
        // The last bag gain precedes the owned catch receipt. Wind down with no further casts.
        landing.Tick(Now.AddSeconds(1), LandingPlace.Aboard, true, 2);
        Assert.False(landing.Finished);
        catches.Candidates = receipt;
        landing.Tick(Now.AddSeconds(3), LandingPlace.Aboard, true, 2);
        Assert.Equal(!receipt, landing.Finished);
        landing.Tick(Now.AddMinutes(2), LandingPlace.Ashore, true, 2);
        Assert.Equal(visits, catches.Visits);
    }

    [Fact]
    public void The_First_Ashore_Frame_Cannot_Lose_Catches_While_Bags_Still_Load()
    {
        var catches = new Catches();
        var landing = new FishGuideLanding(catches, Now.AddHours(1));
        landing.ReturnForSale(Now, true, 9);
        catches.InventoryReady = catches.Candidates = false;
        landing.Tick(Now.AddSeconds(3), LandingPlace.Ashore, true, 9);
        Assert.False(landing.Finished);
        Assert.Equal(0, catches.Visits);
        catches.InventoryReady = catches.Candidates = true;
        landing.Tick(Now.AddSeconds(4), LandingPlace.Ashore, true, 9);
        Assert.Equal(1, catches.Visits);
    }

    private sealed class Catches : IFishGuideCatches
    {
        public int Visits, Ticks, Closed;
        public bool Candidates = true;
        public bool InventoryReady { get; set; } = true;
        public bool Finished { get; set; }
        public string Status => "At the merchant";
        public string? Failure { get; set; }
        public string? CloseProblem;
        public void Observe() { }
        public bool WantsVisit(int freeSlots, bool awaitingCatch = false) => (Candidates || awaitingCatch) && freeSlots < 10;
        public bool TryBegin() { Visits++; return Candidates; }
        public void Tick() => Ticks++;
        public void Close() { Closed++; Failure ??= CloseProblem; }
    }
}
