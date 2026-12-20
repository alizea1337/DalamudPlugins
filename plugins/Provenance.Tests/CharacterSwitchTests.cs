using System.Collections.Generic;
using Provenance.Core.Logic.Character;
using Xunit;

namespace Provenance.Tests;

public sealed class CharacterSwitchTests
{
    /// <summary>Stands in for the settings kept per character: a value and a set, as the real ones have.</summary>
    private sealed class Picks
    {
        public uint Job { get; set; }
        public HashSet<uint> LeftOut { get; set; } = new();
    }

    /// <summary>The live settings the rest of the plugin reads, and the switch over them.</summary>
    private sealed class Live
    {
        public uint Job;
        public HashSet<uint> LeftOut = new();
        public readonly Dictionary<string, Picks> Saved;
        public readonly CharacterSwitch<Picks> Switch;

        public Live(uint job, Dictionary<string, Picks>? saved = null)
        {
            Job = job;
            Saved = saved ?? new();
            Switch = new(Saved, () => new Picks { Job = Job, LeftOut = new(LeftOut) }, p => { Job = p.Job; LeftOut = new(p.LeftOut); });
        }
    }

    [Fact]
    public void The_first_load_keeps_the_values_from_before_as_what_new_characters_start_with()
    {
        var live = new Live(job: 16);

        Assert.Equal(16u, live.Saved[CharacterSwitch<Picks>.NewCharacters].Job);
    }

    [Fact]
    public void A_later_load_leaves_what_new_characters_start_with_alone()
    {
        var saved = new Dictionary<string, Picks> { [CharacterSwitch<Picks>.NewCharacters] = new Picks { Job = 16 } };

        var live = new Live(job: 18, saved);

        Assert.Equal(16u, live.Saved[CharacterSwitch<Picks>.NewCharacters].Job);
    }

    [Fact]
    public void A_character_seen_for_the_first_time_starts_with_the_values_from_before()
    {
        var saved = new Dictionary<string, Picks> { [CharacterSwitch<Picks>.NewCharacters] = new Picks { Job = 16, LeftOut = [3] } };
        var live = new Live(job: 18, saved);

        Assert.True(live.Switch.Observe("A"));

        Assert.Equal(16u, live.Job);
        Assert.Equal([3u], live.LeftOut);
    }

    [Fact]
    public void Each_character_keeps_its_own_values_across_logouts()
    {
        var live = new Live(job: 8);
        live.Switch.Observe("A");
        live.Job = 16;
        live.LeftOut.Add(5);
        live.Switch.Observe(null);
        live.Switch.Observe("B");

        // B starts from the values from before, not from A's.
        Assert.Equal(8u, live.Job);
        Assert.Empty(live.LeftOut);
        live.Job = 18;
        live.Switch.Observe(null);
        live.Switch.Observe("A");

        Assert.Equal(16u, live.Job);
        Assert.Equal([5u], live.LeftOut);
        Assert.Equal(18u, live.Saved["B"].Job);
        Assert.Equal(8u, live.Saved[CharacterSwitch<Picks>.NewCharacters].Job);
    }

    [Fact]
    public void A_save_keeps_the_changes_with_the_logged_in_character()
    {
        var live = new Live(job: 8);
        live.Switch.Observe("A");
        live.Job = 16;

        live.Switch.Capture();

        Assert.Equal(16u, live.Saved["A"].Job);
    }

    [Fact]
    public void Nothing_is_kept_while_nobody_is_logged_in()
    {
        var live = new Live(job: 8);
        live.Job = 16;
        live.Switch.Capture();
        live.Switch.Observe(null);
        live.Switch.Capture();

        Assert.Single(live.Saved);
        Assert.Equal(8u, live.Saved[CharacterSwitch<Picks>.NewCharacters].Job);
    }

    [Fact]
    public void Characters_never_share_one_set()
    {
        var live = new Live(job: 8);
        live.Switch.Observe("A");
        live.Switch.Observe("B");
        live.LeftOut.Add(9);
        live.Switch.Capture();

        Assert.Empty(live.Saved["A"].LeftOut);
        Assert.Empty(live.Saved[CharacterSwitch<Picks>.NewCharacters].LeftOut);
    }

    [Fact]
    public void The_same_character_frame_after_frame_switches_nothing()
    {
        var live = new Live(job: 8);
        live.Switch.Observe("A");
        live.Job = 16;

        Assert.False(live.Switch.Observe("A"));
        Assert.Equal(16u, live.Job);
    }

    [Fact]
    public void The_kept_values_survive_the_settings_file()
    {
        var live = new Live(job: 8);
        live.Switch.Observe("A");
        live.Job = 16;
        live.Switch.Capture();

        var reloaded = DalamudConfigJson.Reload(live.Saved);

        Assert.Equal(16u, reloaded["A"].Job);
        Assert.Equal(8u, reloaded[CharacterSwitch<Picks>.NewCharacters].Job);
    }

    [Fact]
    public void A_character_key_is_the_same_each_time_and_differs_between_characters_and_files()
    {
        const ulong id = 18014398509481984UL + 123456;
        var key = CharacterKey.For(id, "salt-1");

        Assert.Equal(key, CharacterKey.For(id, "salt-1"));
        Assert.NotEqual(key, CharacterKey.For(id + 1, "salt-1"));
        Assert.NotEqual(key, CharacterKey.For(id, "salt-2"));
        Assert.Equal(16, key.Length);
        Assert.DoesNotContain(id.ToString(), key);
        Assert.DoesNotContain(id.ToString("X"), key);
    }

    [Fact]
    public void Each_settings_file_gets_its_own_salt()
    {
        var salt = CharacterKey.NewSalt();

        Assert.False(string.IsNullOrEmpty(salt));
        Assert.NotEqual(salt, CharacterKey.NewSalt());
    }
}
