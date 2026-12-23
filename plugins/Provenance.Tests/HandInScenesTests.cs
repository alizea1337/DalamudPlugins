using System;
using Provenance.Core.Logic.Quests;
using Xunit;

namespace Provenance.Tests;

public class HandInScenesTests
{
    private static readonly DateTime Start = new(2026, 12, 23, 20, 0, 0, DateTimeKind.Utc);
    private const uint Ender = 1000, Other = 2000;

    private static HandInScenes HandedIn()
    {
        var scenes = new HandInScenes();
        scenes.Begin(Start, Ender, Ender);
        return scenes;
    }

    [Fact]
    public void Nothing_is_skipped_before_a_hand_in()
    {
        var scenes = new HandInScenes();
        scenes.Observe(Start, 0, inCutscene: true, loading: false);
        Assert.False(scenes.Ours);
    }

    [Fact]
    public void A_cutscene_that_starts_soon_after_the_hand_in_is_its_own_for_as_long_as_it_plays()
    {
        var scenes = HandedIn();
        Assert.True(scenes.Ours);
        scenes.Observe(Start + HandInScenes.StartWithin / 2, Ender, inCutscene: false, loading: false);
        for (var s = 8; s < 120; s++) scenes.Observe(Start.AddSeconds(s), 0, inCutscene: true, loading: false);
        Assert.True(scenes.Ours);
    }

    [Fact]
    public void A_second_cutscene_after_a_loading_screen_is_still_the_hand_ins()
    {
        var scenes = HandedIn();
        scenes.Observe(Start.AddSeconds(5), 0, inCutscene: true, loading: false);
        scenes.Observe(Start.AddSeconds(30), 0, inCutscene: false, loading: true);
        scenes.Observe(Start.AddSeconds(30) + HandInScenes.StartWithin / 2, 0, inCutscene: false, loading: false);
        Assert.True(scenes.Ours);
    }

    [Fact]
    public void A_cutscene_long_after_the_hand_in_is_the_players()
    {
        var scenes = HandedIn();
        scenes.Observe(Start + HandInScenes.StartWithin, 0, inCutscene: false, loading: false);
        Assert.False(scenes.Ours);
        scenes.Observe(Start + HandInScenes.StartWithin * 2, 0, inCutscene: true, loading: false);
        Assert.False(scenes.Ours);
    }

    [Fact]
    public void Talking_to_someone_else_makes_what_follows_the_players()
    {
        var scenes = HandedIn();
        scenes.Observe(Start.AddSeconds(2), Other, inCutscene: false, loading: false);
        Assert.False(scenes.Ours);
        scenes.Observe(Start.AddSeconds(3), Ender, inCutscene: true, loading: false);
        Assert.False(scenes.Ours);
    }

    [Fact]
    public void It_ends_after_the_longest_time_even_if_the_game_keeps_saying_cutscene()
    {
        var scenes = HandedIn();
        for (var at = Start; at < Start + HandInScenes.AtMost; at += TimeSpan.FromSeconds(1)) scenes.Observe(at, 0, inCutscene: true, loading: false);
        Assert.True(scenes.Ours);
        scenes.Observe(Start + HandInScenes.AtMost, 0, inCutscene: true, loading: false);
        Assert.False(scenes.Ours);
    }

    [Fact]
    public void Stopped_it_is_over_until_the_next_hand_in()
    {
        var scenes = HandedIn();
        scenes.End();
        scenes.Observe(Start.AddSeconds(1), Ender, inCutscene: true, loading: false);
        Assert.False(scenes.Ours);
        scenes.Begin(Start.AddSeconds(60), Other, 0);
        scenes.Observe(Start.AddSeconds(61), Other, inCutscene: true, loading: false);
        Assert.True(scenes.Ours);
    }
}
