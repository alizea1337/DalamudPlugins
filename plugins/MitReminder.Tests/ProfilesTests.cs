namespace MitReminder.Tests;

public sealed class ProfilesTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("MitReminder-").FullName;

    [Fact]
    public void Repeated_profile_names_get_local_numbers_in_their_duty_without_renaming_exports()
    {
        var store = new Profiles(dir);
        var plan = Exchange.Read(ExchangeTests.Example()) with { Profile = "Sunday" };
        var first = store.Add(plan);
        var other = store.Create("TOP", plan.Profile);
        Assert.Equal("Sunday", store.DisplayName(first, plan.Profile));
        var second = store.Add(plan);
        var again = new Profiles(dir);
        Assert.Equal("1 · Sunday", again.DisplayName(first, plan.Profile));
        Assert.Equal("2 · Sunday", again.DisplayName(second, plan.Profile));
        Assert.Equal("Sunday", again.DisplayName(other.Id, plan.Profile));
        Assert.Equal("Sunday", again.DisplayName(null, plan.Profile));
        Assert.Equal(Exchange.Write(plan), Exchange.Write(again.Copy(second)));
        again.Replace(second, plan with { Profile = "Saturday" });
        Assert.Equal("Sunday", again.DisplayName(first, plan.Profile));
        again.Replace(second, plan with { Profile = "sunday" });
        Assert.Equal("2 · sunday", again.DisplayName(second, "sunday"));
        again.Delete(first);
        Assert.Equal("sunday", again.DisplayName(second, "sunday"));
    }

    [Fact]
    public void Copies_and_local_preferences_survive_reload_but_do_not_leak_into_exports()
    {
        var store = new Profiles(dir);
        var original = Exchange.Read(ExchangeTests.Example());
        var first = store.Add(original);
        var next = store.Add(original with { Profile = "Strategy B" });
        var edit = store.Copy(next);
        edit.Uses.Clear();
        store.Replace(next, edit);
        store.Remember("M12S", first, "M1", true);
        Assert.False(store.Display.UseAct);
        store.SetDisplay(new Display(UseAct: true, Popup: true, ButtonTime: true, X: 0.9f, Y: 0.5f));

        var again = new Profiles(dir);
        Assert.Equal(2, again.For("M12S").Count());
        Assert.Empty(again.For("TOP"));
        Assert.Equal(3, again.Copy(first).Uses.Count);
        Assert.Empty(again.Copy(next).Uses);
        Assert.Equal(new Choice(first, "M1", true), again.Last("M12S"));
        Assert.Equal(0.9f, again.Display.X);
        Assert.True(again.Display.UseAct);
        Assert.DoesNotContain("useAct", Exchange.Write(again.Copy(first)), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Exchange.Write(original), Exchange.Write(again.Copy(first)));
        Assert.Throws<InvalidDataException>(() => again.Remember("TOP", first, "MT", false));
        Assert.Throws<InvalidDataException>(() => again.Replace(first, original with { Fight = "TOP" }));
    }

    [Fact]
    public void The_overlay_port_is_local_and_preserves_existing_archives_and_exports()
    {
        var store = new Profiles(dir);
        Assert.Equal(10501, store.ActPort);
        var original = Exchange.Read(ExchangeTests.Example());
        var id = store.Add(original);
        store.SetDisplay(new Display(UseAct: true));
        var archive = Path.Combine(dir, "plans-v1.json");
        var before = File.ReadAllBytes(archive);

        store.SetActPort(10502);
        foreach (var invalid in new[] { -1, 0, 65536 })
            Assert.Throws<InvalidDataException>(() => store.SetActPort(invalid));
        Assert.Equal(before, File.ReadAllBytes(archive));
        var again = new Profiles(dir);
        Assert.Equal(10502, again.ActPort);
        Assert.True(again.Display.UseAct);
        Assert.Equal(Exchange.Write(original), Exchange.Write(again.Copy(id)));
        again.SetActPort(65535);
        Assert.Equal(65535, new Profiles(dir).ActPort);
        again.SetActPort(1);
        Assert.Equal(1, new Profiles(dir).ActPort);
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("65536")]
    [InlineData("123456")]
    [InlineData("-42")]
    [InlineData("0")]
    [InlineData("1e3")]
    [InlineData("ws://example.org/ws")]
    public void A_bad_port_disables_the_connection_without_locking_profiles(string invalid)
    {
        new Profiles(dir).SetDisplay(new Display(UseAct: true));
        File.WriteAllText(Path.Combine(dir, "websocket-port.txt"), invalid);
        var store = new Profiles(dir);
        Assert.False(store.ReadOnly);
        Assert.True(store.Display.UseAct);
        Assert.Equal(0, store.ActPort);
        store.SetActPort(OverlaySocket.DefaultPort);
        Assert.Equal(10501, new Profiles(dir).ActPort);
    }

    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public void The_longest_alert_countdown_round_trips_and_longer_values_leave_the_file_intact()
    {
        var store = new Profiles(dir);
        store.SetDisplay(new Display(Popup: true, LeadMs: 10_000));
        var saved = new Profiles(dir).Display;
        Assert.Equal("Press in 10 seconds", Popup.Cue(saved.LeadMs));
        Assert.Throws<InvalidDataException>(() => store.SetDisplay(saved with { LeadMs = 10_001 }));
        Assert.Equal(saved, new Profiles(dir).Display);
    }

    [Theory]
    [InlineData("{broken")]
    [InlineData("{\"version\":1,\"profiles\":[null],\"last\":{},\"display\":{}}")]
    [InlineData("{\"version\":1,\"profiles\":[],\"last\":{},\"display\":{\"x\":-2}}")]
    [InlineData("{\"version\":2,\"profiles\":[],\"last\":{},\"display\":{}}")]
    public void Corrupt_data_is_locked_until_an_explicit_restore_and_preserved(string bad)
    {
        var store = new Profiles(dir);
        var id = store.Add(Exchange.Read(ExchangeTests.Example()));
        store.SetDisplay(new Display(Popup: true));
        var file = Path.Combine(dir, "plans-v1.json");
        File.WriteAllText(file, bad);
        var locked = new Profiles(dir);
        Assert.True(locked.ReadOnly);
        Assert.Throws<InvalidDataException>(() => locked.SetActPort(10502));
        Assert.Throws<InvalidDataException>(() => locked.SetDisplay(new Display(Frame: false)));
        Assert.Equal(bad, File.ReadAllText(file));
        locked.RestoreBackup();
        Assert.False(locked.ReadOnly);
        Assert.Equal(3, locked.Copy(id).Uses.Count);
        Assert.Equal(new Display(), new Profiles(dir).Display);
        Assert.Equal(bad, File.ReadAllText(Assert.Single(Directory.GetFiles(dir, "*.damaged"))));
    }

    [Fact]
    public void A_failed_save_preserves_the_previous_profile_and_leaves_no_temporary_file()
    {
        var store = new Profiles(dir);
        var id = store.Add(Exchange.Read(ExchangeTests.Example()));
        Assert.Throws<InvalidDataException>(() => store.SetDisplay(new Display(Y: 2)));
        Assert.Equal(new Display(), store.Display);
        Assert.Single(Directory.GetFiles(dir));
        Assert.Equal(3, new Profiles(dir).Copy(id).Uses.Count);
    }

    [Fact]
    public void Creating_a_named_profile_starts_from_the_fight_and_preserves_the_active_plan()
    {
        var store = new Profiles(dir);
        var original = Exchange.Read(ExchangeTests.Example());
        var id = store.Add(original);
        store.Remember("M12S", id, "MT", false);
        var second = store.Create("M12S", "  Weekend group  ");
        var third = store.Create("M12S", "Team two");
        Assert.NotEqual(id, second.Id);
        Assert.NotEqual(third.Id, second.Id);
        Assert.Equal("Weekend group", second.Plan.Profile);
        Assert.Equal(EncounterData.For("M12S").Template().Events, second.Plan.Events);
        Assert.Empty(second.Plan.Uses);
        Assert.Empty(second.Plan.Review);
        Assert.Null(second.Plan.Jobs);
        Assert.Throws<InvalidDataException>(() => store.Create("M12S", "WEEKEND GROUP"));
        Assert.Throws<InvalidDataException>(() => store.Create("M12S", "   "));
        Assert.Throws<InvalidDataException>(() => store.Create("M12S", new string('a', 121)));
        Assert.Equal("Weekend group", store.Create("TOP", "Weekend group").Plan.Profile);
        var reloaded = new Profiles(dir);
        Assert.Equal(3, reloaded.For("M12S").Count());
        Assert.Equal("Team two", reloaded.Copy(third.Id).Profile);
        Assert.Equal(id, reloaded.Last("M12S")?.ProfileId);
        Assert.Equal(Exchange.Write(original), Exchange.Write(reloaded.Copy(id)));
    }

    [Fact]
    public void Delete_uses_the_saved_id_and_preserves_other_fights_and_preferences()
    {
        var store = new Profiles(dir);
        var plan = Exchange.Read(ExchangeTests.Example());
        var first = store.Add(plan);
        var second = store.Add(plan);
        var top = store.Create("TOP", plan.Profile);
        store.Remember("M12S", first, "M1", true);
        store.Remember("TOP", top.Id, "OT", false);
        var display = new Display(UseAct: true, ButtonTime: true);
        store.SetDisplay(display);

        store.Delete(second);
        Assert.Throws<InvalidDataException>(() => store.Delete(second));
        var again = new Profiles(dir);
        Assert.False(again.ReadOnly);
        Assert.Equal(first, Assert.Single(again.For("M12S")).Id);
        Assert.Equal(Exchange.Write(plan), Exchange.Write(again.Copy(first)));
        Assert.Equal(new Choice(first, "M1", true), again.Last("M12S"));
        Assert.Equal(top.Id, Assert.Single(again.For("TOP")).Id);
        Assert.Equal(new Choice(top.Id, "OT", false), again.Last("TOP"));
        Assert.Equal(display, again.Display);
    }

    [Fact]
    public void Deleting_a_remembered_profile_clears_the_choice_without_promoting_a_replacement()
    {
        var store = new Profiles(dir);
        var selected = store.Create("TOP", "Weekly");
        var other = store.Create("TOP", "Weekend");
        store.Remember("TOP", selected.Id, "OT", false);
        store.Delete(selected.Id);
        Assert.Null(store.Last("TOP"));
        Assert.Throws<InvalidDataException>(() => store.Copy(selected.Id));
        var again = new Profiles(dir);
        Assert.False(again.ReadOnly);
        Assert.Null(again.Last("TOP"));
        Assert.Equal(other.Id, Assert.Single(again.For("TOP")).Id);
        Assert.False(again.NameTaken("TOP", selected.Plan.Profile));
        again.Delete(other.Id);
        Assert.Empty(new Profiles(dir).For("TOP"));
        Assert.False(new Profiles(dir).ReadOnly);
    }

    [Fact]
    public void Failed_delete_preserves_the_saved_profile_and_choice()
    {
        var store = new Profiles(dir);
        var entry = store.Create("TOP", "Weekly");
        store.Remember("TOP", entry.Id, "MT", false);
        var file = Path.Combine(dir, "plans-v1.json");
        var before = File.ReadAllBytes(file);
        // A directory in the backup location prevents atomic replacement.
        File.Delete(file + ".bak");
        Directory.CreateDirectory(file + ".bak");
        var error = Record.Exception(() => store.Delete(entry.Id));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.Equal(entry.Id, Assert.Single(store.For("TOP")).Id);
        Assert.Equal(entry.Id, store.Last("TOP")?.ProfileId);
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }
}
