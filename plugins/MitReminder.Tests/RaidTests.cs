namespace MitReminder.Tests;

public class RaidTests
{
    [Fact]
    public void Role_wipe_death_late_entry_and_departure_follow_separate_lifetimes()
    {
        var raid = new Raid();
        var plan = new Saved(Guid.NewGuid(), Exchange.Read(ExchangeTests.Example()));
        Assert.True(raid.Observe(1327, 1075, "DRG", 100));
        Assert.False(raid.Observe(1327, 1075, "DRG", 100));
        Assert.Null(raid.Update(0, false, true, []));
        Assert.Null(raid.Update(1000, true, true, []));
        Assert.Null(raid.Update(11600, true, true, [TimelineTests.Fixer]));
        raid.Confirm(plan, "M1", false, 2000);
        Assert.Null(raid.Update(11700, true, true, [TimelineTests.Fixer]));
        raid.Wipe();
        Assert.Null(raid.Update(12000, true, true, [TimelineTests.Fixer]));
        Assert.Null(raid.Update(13000, false, true, []));
        Assert.Null(raid.Update(14000, true, true, []));
        Assert.NotNull(raid.Update(24600, true, true, [TimelineTests.Fixer]));
        Assert.Null(raid.Update(24700, true, false, []));
        Assert.Null(raid.Update(24800, true, true, [TimelineTests.Fixer]));
        Assert.False(raid.Visit.AwaitingRole);
        Assert.Equal("M1", raid.Visit.Slot);
        raid.Leave();
        Assert.True(raid.Observe(1327, 1075, "RDM", 100));
        Assert.True(raid.Visit.AwaitingRole);
        raid.Confirm(plan, "M1", false, 2000);
        Assert.True(raid.Visit.FakeMelee);
        raid.Update(30000, false, true, []);
        raid.Update(31000, true, true, []);
        Assert.Null(raid.Update(41600, true, true, [TimelineTests.Fixer]));
        Assert.True(raid.Observe(1327, 1075, "DRG", 100));
        Assert.Null(raid.Visit.Slot);
        Assert.False(raid.Observe(1326, 1074, "DRG", 100));
        Assert.Null(raid.Visit.Fight);
    }

    [Fact]
    public void Changing_slot_or_skipping_stops_the_current_notice()
    {
        var raid = new Raid();
        var plan = new Saved(Guid.NewGuid(), Exchange.Read(ExchangeTests.Example()));
        raid.Observe(1327, 1075, "DRG", 100);
        raid.Confirm(plan, "M1", false, 2000);
        raid.Update(0, false, true, []);
        raid.Update(1000, true, true, []);
        Assert.NotNull(raid.Update(11600, true, true, [TimelineTests.Fixer]));
        raid.Confirm(plan, "M2", false, 2000);
        Assert.Null(raid.Update(11700, true, true, []));
        raid.Skip();
        Assert.Null(raid.Update(11800, true, true, []));
        Assert.Null(raid.Visit.Slot);
    }
}
