namespace MitReminder.Tests;

public sealed class ProfilesTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("MitReminder-").FullName;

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

    public void Dispose() => Directory.Delete(dir, true);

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
}
