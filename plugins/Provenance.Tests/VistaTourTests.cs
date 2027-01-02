using System;
using System.Collections.Generic;
using System.Numerics;
using Provenance.Modules.Sightseeing.Logic;
using Xunit;

namespace Provenance.Tests;

public class VistaTourTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private static VistaEntry Entry(uint id, VistaState state, uint territory = 100, int minutes = 0)
    {
        var spot = new Vista(id, (int)id, "A Realm Reborn", $"Vista {id}", "Zone", territory, 1, Vector3.Zero, 1, "", false, "Look",
            0, 0, new VistaWindow(0xFFFFFF, []), "", 1, VistaVolume.FromLevel(Vector3.Zero, 1));
        DateTimeOffset? next = state switch
        {
            VistaState.Ready => Now,
            VistaState.Later => Now.AddMinutes(minutes),
            _ => null,
        };
        return new VistaEntry(spot, state, next);
    }

    private static uint? Pick(IReadOnlyList<VistaEntry> entries, uint here = 100, HashSet<uint>? done = null, Func<uint, bool>? leftToPlayer = null)
        => VistaTour.Next(entries, Now, 10, here, done ?? new HashSet<uint>(), leftToPlayer ?? (_ => false))?.Spot.Id;

    [Fact]
    public void A_vista_ready_in_this_area_comes_before_one_ready_elsewhere()
    {
        var entries = new[] { Entry(1, VistaState.Ready, territory: 200), Entry(2, VistaState.Ready, territory: 100) };
        Assert.Equal(2u, Pick(entries, here: 100));
    }

    [Fact]
    public void Ready_vistas_come_before_ones_that_open_soon_and_the_soonest_opening_comes_first()
    {
        var entries = new[] { Entry(1, VistaState.Later, minutes: 8), Entry(2, VistaState.Later, minutes: 3), Entry(3, VistaState.Ready, territory: 300) };
        Assert.Equal(3u, Pick(entries));
        Assert.Equal(2u, Pick(entries, done: new HashSet<uint> { 3 }));
    }

    [Fact]
    public void Recorded_locked_far_off_tried_and_player_only_vistas_are_never_picked()
    {
        var entries = new[]
        {
            Entry(1, VistaState.Recorded), Entry(2, VistaState.NeedsQuest), Entry(3, VistaState.NoRoute),
            Entry(4, VistaState.Later, minutes: 30), Entry(5, VistaState.Ready), Entry(6, VistaState.Ready),
        };
        Assert.Null(Pick(entries, done: new HashSet<uint> { 5 }, leftToPlayer: id => id == 6));
    }

    [Fact]
    public void The_puzzles_a_tour_left_out_are_named_unless_recorded_or_still_locked()
    {
        var entries = new[]
        {
            Entry(1, VistaState.Ready), Entry(2, VistaState.Ready), Entry(3, VistaState.Later, minutes: 300), Entry(4, VistaState.NoForecast),
            Entry(5, VistaState.Recorded), Entry(6, VistaState.NeedsQuest), Entry(7, VistaState.NeedsFirst), Entry(8, VistaState.NoRoute),
        };
        // All but the first are puzzles: three the player could climb to, one done, three not open to the character yet.
        Assert.Equal(["Vista 2", "Vista 3", "Vista 4"], VistaTour.LeftOut(entries, id => id != 1));
        Assert.Empty(VistaTour.LeftOut(entries, _ => false));
    }

    [Fact]
    public void With_only_a_ready_puzzle_left_it_is_named_and_not_said_that_no_vista_is_ready()
    {
        const string nothing = "No vista the tour can visit is ready now or opens within the trip limit.";
        var entries = new[] { Entry(1, VistaState.Ready), Entry(2, VistaState.Recorded) };

        Assert.Null(Pick(entries, leftToPlayer: id => id == 1));
        Assert.Equal(nothing + " This vista sits at the top of a jump puzzle, so it's left to you: Vista 1.", VistaTour.Nothing(entries, id => id == 1));
        Assert.Equal(nothing, VistaTour.Nothing(entries, _ => false));
    }

    [Fact]
    public void Ties_go_by_area_then_log_order()
    {
        var entries = new[] { Entry(9, VistaState.Ready, territory: 300), Entry(4, VistaState.Ready, territory: 300), Entry(7, VistaState.Ready, territory: 200) };
        Assert.Equal(7u, Pick(entries, here: 1));
        Assert.Equal(4u, Pick(entries, here: 1, done: new HashSet<uint> { 7 }));
    }
}

public class VistaWaitTests
{
    [Theory]
    [InlineData(0.2, "In 1 min")]
    [InlineData(17, "In 17 min")]
    [InlineData(59.5, "In 1 h")]
    [InlineData(61, "In 1 h 1 min")]
    [InlineData(119, "In 1 h 59 min")]
    [InlineData(600, "In 10 h")]
    [InlineData(1239, "In 21 h")]
    [InlineData(2880, "In 2 days")]
    [InlineData(3000, "In 3 days")]
    public void Waits_read_in_minutes_hours_or_days(double minutes, string expected)
        => Assert.Equal(expected, Provenance.Modules.Sightseeing.Logic.VistaWait.Text(System.TimeSpan.FromMinutes(minutes)));
}
