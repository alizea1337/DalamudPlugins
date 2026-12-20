using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Character;
using Xunit;

namespace Provenance.Tests;

public sealed class CharacterSwitchTests
{
    /// <summary>Stands in for the settings kept per character: a value, a set and a choice where none is a value, as the real ones have.</summary>
    private sealed class Picks
    {
        public uint? Job { get; set; }
        public HashSet<uint>? LeftOut { get; set; }
        public DayOfWeek? Goal { get; set; }
    }

    /// <summary>The live settings the rest of the plugin reads.</summary>
    private sealed class Settings
    {
        public uint Job;
        public HashSet<uint> LeftOut = new();
        public DayOfWeek? Goal;
    }

    private static readonly CharacterValues<Settings, Picks> Values = new CharacterValues<Settings, Picks>()
        .Value(s => s.Job, (s, v) => s.Job = v, p => p.Job, (p, v) => p.Job = v)
        .Set(s => s.LeftOut, (s, v) => s.LeftOut = v, p => p.LeftOut, (p, v) => p.LeftOut = v)
        .Optional(s => s.Goal, (s, v) => s.Goal = v, p => p.Goal, (p, v) => p.Goal = v);

    /// <summary>The live settings, the values kept per character, and the switch over them.</summary>
    private sealed class Live
    {
        public readonly Settings Now = new();
        public readonly Dictionary<string, Picks> Saved;
        public readonly CharacterSwitch<Picks> Switch;

        public uint Job { get => Now.Job; set => Now.Job = value; }
        public HashSet<uint> LeftOut => Now.LeftOut;

        public Live(uint job, Dictionary<string, Picks>? saved = null, string? owner = null)
        {
            Now.Job = job;
            Saved = saved ?? new();
            Switch = new(Saved, owner, () => Values.Read(Now), p => Values.Write(p, Now), Values.Same);
        }
    }

    private static Picks Kept(uint job) => new() { Job = job, LeftOut = new() };

    [Fact]
    public void The_first_load_keeps_the_values_from_before_as_what_new_characters_start_with()
    {
        var live = new Live(job: 16);

        Assert.Equal(16u, live.Saved[CharacterSwitch<Picks>.NewCharacters].Job);
    }

    [Fact]
    public void A_later_load_leaves_what_new_characters_start_with_alone()
    {
        var saved = new Dictionary<string, Picks> { [CharacterSwitch<Picks>.NewCharacters] = Kept(16) };

        var live = new Live(job: 18, saved);

        Assert.Equal(16u, live.Saved[CharacterSwitch<Picks>.NewCharacters].Job);
    }

    [Fact]
    public void A_character_seen_for_the_first_time_starts_with_the_values_from_before()
    {
        var saved = new Dictionary<string, Picks> { [CharacterSwitch<Picks>.NewCharacters] = new Picks { Job = 16, LeftOut = [3] }, ["Z"] = Kept(18) };
        var live = new Live(job: 18, saved, owner: "Z");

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
    public void Edits_while_logged_out_belong_to_the_character_who_was_last_logged_in()
    {
        var live = new Live(job: 8);
        live.Switch.Observe("A");
        live.Job = 16;
        live.Switch.Observe(null);
        live.Job = 20;
        live.Switch.Observe("B");
        live.Switch.Observe("A");

        Assert.Equal(20u, live.Job);
        Assert.Equal(8u, live.Saved[CharacterSwitch<Picks>.NewCharacters].Job);
    }

    [Fact]
    public void After_a_restart_the_last_character_from_the_file_owns_edits_made_before_the_login()
    {
        var saved = new Dictionary<string, Picks> { [CharacterSwitch<Picks>.NewCharacters] = Kept(8), ["A"] = Kept(16), ["B"] = Kept(16) };
        var live = new Live(job: 16, saved, owner: "A");
        live.Job = 20;

        live.Switch.Observe("B");

        Assert.Equal(20u, live.Saved["A"].Job);
        Assert.Equal(16u, live.Job);
    }

    [Fact]
    public void A_file_from_before_the_owner_was_saved_finds_it_by_the_live_values()
    {
        var saved = new Dictionary<string, Picks> { [CharacterSwitch<Picks>.NewCharacters] = Kept(8), ["A"] = Kept(16), ["B"] = Kept(18) };

        var live = new Live(job: 18, saved);

        Assert.Equal("B", live.Switch.Owner);
    }

    [Fact]
    public void Two_characters_with_the_live_values_leave_the_owner_unknown_and_edits_before_a_login_keep_nobody_else_s()
    {
        var saved = new Dictionary<string, Picks> { [CharacterSwitch<Picks>.NewCharacters] = Kept(8), ["A"] = Kept(16), ["B"] = Kept(16) };
        var live = new Live(job: 16, saved);
        live.Job = 20;
        live.Switch.Capture();

        Assert.Null(live.Switch.Owner);
        Assert.Equal(16u, live.Saved["A"].Job);
        Assert.Equal(16u, live.Saved["B"].Job);
        Assert.Equal(8u, live.Saved[CharacterSwitch<Picks>.NewCharacters].Job);
    }

    [Fact]
    public void On_a_first_install_edits_before_the_first_login_are_what_characters_start_with()
    {
        var live = new Live(job: 8);
        live.Job = 16;

        live.Switch.Observe("A");

        Assert.Equal(16u, live.Job);
        Assert.Equal(16u, live.Saved[CharacterSwitch<Picks>.NewCharacters].Job);
    }

    [Fact]
    public void Characters_never_share_one_set()
    {
        var live = new Live(job: 8);
        live.Switch.Observe("A");
        live.Switch.Observe("B");
        live.LeftOut.Add(9);
        live.Switch.Capture();

        var first = live.Saved["A"].LeftOut;
        var defaults = live.Saved[CharacterSwitch<Picks>.NewCharacters].LeftOut;
        Assert.NotNull(first);
        Assert.Empty(first);
        Assert.NotNull(defaults);
        Assert.Empty(defaults);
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
    public void Values_not_kept_yet_are_filled_from_the_live_settings_and_none_stays_a_choice()
    {
        // An entry saved before Job and LeftOut were kept per character, with no goal picked.
        var old = DalamudConfigJson.Read<Picks>("{ \"Goal\": null }");
        var now = new Settings { Job = 16, LeftOut = [4], Goal = DayOfWeek.Friday };

        Values.Fill(old, now);

        Assert.Equal(16u, old.Job);
        Assert.Equal([4u], old.LeftOut);
        Assert.Null(old.Goal);
        Assert.NotSame(now.LeftOut, old.LeftOut);
    }

    [Fact]
    public void Writing_an_entry_leaves_values_it_does_not_keep_as_they_are()
    {
        var now = new Settings { Job = 16, LeftOut = [4], Goal = DayOfWeek.Friday };

        Values.Write(new Picks { Goal = null }, now);

        Assert.Equal(16u, now.Job);
        Assert.Equal([4u], now.LeftOut);
        Assert.Null(now.Goal);
    }

    [Fact]
    public void Entries_are_the_same_when_every_value_is_even_with_sets_in_another_order()
    {
        Assert.True(Values.Same(new Picks { Job = 1, LeftOut = [1, 2] }, new Picks { Job = 1, LeftOut = [2, 1] }));
        Assert.False(Values.Same(new Picks { Job = 1, LeftOut = [1] }, new Picks { Job = 1, LeftOut = [2] }));
        Assert.False(Values.Same(new Picks { Job = 1, Goal = DayOfWeek.Monday }, new Picks { Job = 1 }));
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
