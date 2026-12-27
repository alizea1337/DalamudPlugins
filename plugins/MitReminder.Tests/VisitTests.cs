namespace MitReminder.Tests;

public class VisitTests
{
    [Theory]
    [InlineData(1321, 1069, "M9S", 100)]
    [InlineData(1323, 1071, "M10S", 100)]
    [InlineData(1325, 1073, "M11S", 100)]
    [InlineData(1327, 1075, "M12S", 100)]
    [InlineData(733, 280, "UCOB", 70)]
    [InlineData(777, 539, "UWU", 70)]
    [InlineData(887, 694, "TEA", 80)]
    [InlineData(968, 788, "DSR", 90)]
    [InlineData(1122, 908, "TOP", 90)]
    [InlineData(1238, 1006, "FRU", 100)]
    [InlineData(1363, 1094, "DMU", 100)]
    public void Asks_once_per_visit_and_requires_fresh_confirmation_after_leaving(int territory, int duty, string fight, int level)
    {
        var visit = new Visit();
        Assert.True(visit.Enter(territory, duty));
        Assert.Equal(fight, visit.Fight!.Code);
        Assert.Equal(level, visit.Fight.Level);
        Assert.True(visit.AwaitingRole);
        Assert.Null(visit.Slot);
        visit.Confirm("M1");
        Assert.False(visit.Enter(territory, duty));
        Assert.Equal("M1", visit.Slot);
        Assert.False(visit.Enter(1326, 1074)); // Normal
        Assert.Null(visit.Slot);
        Assert.Null(visit.Fight);
        Assert.True(visit.Enter(territory, duty));
        Assert.Null(visit.Slot);
        visit.Skip();
        Assert.False(visit.AwaitingRole);
        Assert.False(visit.Enter(territory, duty));
        Assert.Null(visit.Slot);
        visit.Confirm("OT");
        Assert.Equal("OT", visit.Slot);
    }

    [Fact]
    public void The_duty_must_match_and_fake_melee_is_local_to_this_visit()
    {
        var visit = new Visit();
        Assert.False(visit.Enter(1327, 1074));
        Assert.False(visit.Enter(1327, 0));
        Assert.True(visit.Enter(1327, 1075));
        Assert.Throws<InvalidOperationException>(() => visit.Confirm("FM"));
        visit.Confirm("M2", fakeMelee: true);
        Assert.True(visit.FakeMelee);
        Assert.Equal("M2", visit.Slot);
        Assert.False(visit.Enter(1327, 1075)); // Same duty after a wipe.
        Assert.True(visit.FakeMelee);
        visit.Confirm("R1");
        Assert.False(visit.FakeMelee);
        visit.Confirm("M1", fakeMelee: true);
        visit.Leave();
        Assert.False(visit.FakeMelee);
        Assert.True(visit.Enter(1327, 1075));
        Assert.Null(visit.Slot);
        visit.Confirm("M1", fakeMelee: true);
        visit.Skip();
        Assert.False(visit.FakeMelee);
        Assert.Null(visit.Slot);
        Assert.False(visit.AwaitingRole);
    }
}
