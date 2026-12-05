using Provenance.Modules.Deliveries.Logic;
using Xunit;

namespace Provenance.Tests;

public class DeliveryTitleHistoryTests
{
    [Theory]
    [InlineData(DeliveryGoal.Achievements, true, true, "Unlock to track 150 deliveries")]
    [InlineData(DeliveryGoal.Achievements, true, false, "Unlock to track 150 deliveries")]
    [InlineData(DeliveryGoal.Achievements, false, false, "Include to read progress (150 deliveries needed)")]
    [InlineData(DeliveryGoal.Achievements, false, true, "Live · Title not yet earned (150 deliveries needed, count unknown)")]
    [InlineData(DeliveryGoal.Scrips, true, false, "Unlock to track 150 deliveries")]
    [InlineData(DeliveryGoal.Scrips, false, false, "Choose the Achievement goal to read progress (150 deliveries needed)")]
    [InlineData(DeliveryGoal.RankUp, false, true, "Choose the Achievement goal to read progress (150 deliveries needed)")]
    [InlineData(DeliveryGoal.Gil, false, false, "Choose the Achievement goal to read progress (150 deliveries needed)")]
    [InlineData(null, false, false, "Choose the Achievement goal to read progress (150 deliveries needed)")]
    public void Incomplete_title_without_a_count_explains_how_to_track_it(DeliveryGoal? goal, bool locked, bool included, string expected)
    {
        var title = new DeliveryTitle(1, "Achievement", "Reward", 150);
        var incomplete = new DeliveryTitleRecord(null, false);
        Assert.Equal(expected, title.ProgressText(incomplete, null, goal, locked, included, reading: true));
        Assert.Equal(expected.Replace("Live ·", "Saved ·"), title.ProgressText(null, incomplete, goal, locked, included, reading: true));
        if (goal != DeliveryGoal.Achievements)
            Assert.Equal(expected, title.ProgressText(null, null, goal, locked, included, reading: false));
    }

    [Theory]
    [InlineData(DeliveryGoal.Achievements)]
    [InlineData(DeliveryGoal.Scrips)]
    public void A_known_count_still_shows_for_a_left_out_client(DeliveryGoal goal)
    {
        var title = new DeliveryTitle(1, "Achievement", "Reward", 150);
        Assert.Equal("Saved · 0 of 150 deliveries", title.ProgressText(new(null, false), new(0, false), goal, locked: false, included: false, reading: false));
    }

    [Fact]
    public void Missing_data_and_a_confirmed_zero_are_distinct_after_restart_and_between_characters()
    {
        var history = new DeliveryTitleHistory();
        Assert.False(history.Remember(0, 1, 23, false));
        Assert.False(history.Remember(41, 1, null, null));
        Assert.True(history.Remember(41, 1, 0, false));
        Assert.True(history.Remember(55, 1, 71, null));
        var stored = DalamudConfigJson.Reload(history);
        Assert.Equal(new DeliveryTitleRecord(0, false), stored.For(41, 1));
        Assert.Equal(new DeliveryTitleRecord(71, null), stored.For(55, 1));
        Assert.Null(stored.For(41, 2));
        Assert.Null(stored.For(0, 1));
    }

    [Fact]
    public void Reads_a_delivery_title_written_by_the_plugin_assembly()
    {
        var history = DalamudConfigJson.Read<DeliveryTitleHistory>("""
            {"$type":"Provenance.Modules.Deliveries.Logic.DeliveryTitleHistory, Provenance","Characters":{
              "$type":"System.Collections.Generic.Dictionary`2[[System.UInt64, System.Private.CoreLib],[System.Collections.Generic.Dictionary`2[[System.UInt32, System.Private.CoreLib],[Provenance.Modules.Deliveries.Logic.DeliveryTitleRecord, Provenance]], System.Private.CoreLib]], System.Private.CoreLib",
              "41":{"$type":"System.Collections.Generic.Dictionary`2[[System.UInt32, System.Private.CoreLib],[Provenance.Modules.Deliveries.Logic.DeliveryTitleRecord, Provenance]], System.Private.CoreLib",
                "1":{"$type":"Provenance.Modules.Deliveries.Logic.DeliveryTitleRecord, Provenance","Count":137,"Complete":false}}}}
            """);
        Assert.Equal(new DeliveryTitleRecord(137, false), history.For(41, 1));
    }

    [Fact]
    public void Only_new_confirmations_advance_a_lifetime_record()
    {
        var history = new DeliveryTitleHistory();
        Assert.True(history.Remember(41, 1, null, false));
        Assert.True(history.Remember(41, 1, 137, null));
        Assert.False(history.Remember(41, 1, null, false)); // awaiting a new week or hand-in reply
        Assert.True(history.Remember(41, 1, 140, false));
        Assert.True(history.Remember(41, 1, 150, true));
        Assert.False(history.Remember(41, 1, 140, false));
        Assert.Equal(new DeliveryTitleRecord(150, true), history.For(41, 1));
    }
}
