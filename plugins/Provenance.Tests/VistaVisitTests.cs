using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Provenance.Modules.Sightseeing.Logic;
using Xunit;

namespace Provenance.Tests;

public class VistaVolumeTests
{
    [Fact]
    public void A_box_turned_a_quarter_holds_points_along_its_long_side()
    {
        var box = new VistaVolume(new Vector3(10, 0, 10), new Vector3(4, 1, 1), MathF.PI / 2, false);
        Assert.True(box.Contains(new Vector3(10, 0, 13)));
        Assert.False(box.Contains(new Vector3(13, 0, 10)));
        Assert.False(box.Contains(new Vector3(10, 1.5f, 10)));
    }

    [Fact]
    public void The_turn_matches_the_layout_rotation_about_the_vertical()
    {
        const float yaw = 0.5f;
        var box = new VistaVolume(new Vector3(3, 2, -5), new Vector3(2, 1, 0.5f), yaw, false);
        var local = new Vector3(1.5f, 0.2f, 0.3f);
        var expected = Vector3.Transform(local, Matrix4x4.CreateRotationY(yaw)) + box.Centre;
        Assert.True(Vector3.Distance(expected, box.ToWorld(local)) < 1e-4f);
        Assert.True(box.Contains(expected));
        Assert.False(box.Contains(Vector3.Transform(local, Matrix4x4.CreateRotationY(-yaw)) + box.Centre));
    }

    [Fact]
    public void Local_and_world_points_round_trip()
    {
        var box = new VistaVolume(new Vector3(3, 2, -5), new Vector3(2, 1, 3), 0.7f, false);
        var p = new Vector3(4.2f, 2.5f, -3.1f);
        var back = box.ToWorld(box.ToLocal(p));
        Assert.True(Vector3.Distance(p, back) < 1e-4f);
    }

    [Fact]
    public void A_cylinder_margin_shrinks_towards_its_edge()
    {
        var cylinder = new VistaVolume(Vector3.Zero, new Vector3(2, 1, 2), 0, true);
        Assert.Equal(2, cylinder.HorizontalMargin(Vector3.Zero), 3);
        Assert.Equal(0.5f, cylinder.HorizontalMargin(new Vector3(1.5f, 0, 0)), 3);
        Assert.False(cylinder.Contains(new Vector3(1.5f, 0, 1.5f)));
    }

    [Fact]
    public void A_level_without_a_volume_becomes_a_small_cylinder()
    {
        var v = VistaVolume.FromLevel(new Vector3(1, 2, 3), 0);
        Assert.True(v.Cylinder);
        Assert.Equal(0.5f, v.Half.X);
        Assert.Equal(1f, v.Half.Y);
    }

    [Fact]
    public void The_stand_is_the_level_point_when_it_lies_well_inside()
    {
        var box = new VistaVolume(new Vector3(0, 0, 0), new Vector3(3, 2, 3), 0, false);
        Assert.Equal(new Vector3(1, -1, 1), box.Stand(new Vector3(1, -1, 1)));
    }

    [Fact]
    public void The_stand_moves_to_the_middle_when_the_level_point_is_near_the_edge()
    {
        var box = new VistaVolume(new Vector3(0, 0, 0), new Vector3(3, 2, 3), 0, false);
        var stand = box.Stand(new Vector3(2.9f, -1, 0));
        Assert.Equal(0, stand.X, 3);
        Assert.Equal(-1, stand.Y, 3);
        Assert.Equal(0, stand.Z, 3);
    }

    [Fact]
    public void The_shipped_table_reads_back_what_was_written()
    {
        var rows = new Dictionary<uint, VistaVolume> { [7] = new(new Vector3(1, 2, 3), new Vector3(4, 5, 6), 0.25f, true) };
        var read = VistaVolumes.Parse(VistaVolumes.Write(rows));
        Assert.Equal(rows[7], read[7]);
    }

    [Fact]
    public void The_shipped_table_has_a_volume_for_most_vistas()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir.FullName, "plugins", "Provenance"))) dir = dir.Parent;
        var path = System.IO.Path.Combine(dir!.FullName, "plugins", "Provenance", "Resources", "vista-spots.json");
        var read = VistaVolumes.Parse(System.IO.File.ReadAllText(path));
        Assert.Equal(340, read.Count);
        Assert.All(read.Values, v => Assert.True(v.Half.X > 0 && v.Half.Y > 0 && v.Half.Z > 0));
        // Wherever the walk stops on its range circle round the stand, it stops inside: also for the narrowest volumes.
        foreach (var v in read.Values)
        foreach (var offset in new[] { Vector3.Zero, new Vector3(0.3f, 0, 0), new Vector3(0, 0, -0.4f), new Vector3(1, 0, 1) })
        {
            var stand = v.Stand(v.ToWorld(offset));
            Assert.True(v.HorizontalMargin(stand) >= v.WalkRange(stand), $"volume at {v.Centre}: stand margin {v.HorizontalMargin(stand)} < range {v.WalkRange(stand)}");
        }
    }
}

public class VistaVisitTests
{
    private static readonly DateTime T0 = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);

    private static VisitSeen Ready(DateTime _) => new(Recorded: false, Inside: true, Mounted: false, Still: true, Busy: false,
        WindowOpen: true, EmoteUsable: true, Walking: false, Seated: false);

    private static (List<VisitDo> Actions, VistaVisit Visit) Run(Func<int, DateTime, VisitSeen> seen, int seconds, bool seat = false,
        int pressedBefore = 0)
    {
        var visit = new VistaVisit(seat, pressedBefore);
        var actions = new List<VisitDo>();
        for (var tick = 0; tick <= seconds * 10 && !visit.Finished; tick++)
        {
            var now = T0.AddMilliseconds(tick * 100);
            var act = visit.Next(seen(tick, now), now);
            if (act != VisitDo.Wait) actions.Add(act);
        }
        return (actions, visit);
    }

    [Fact]
    public void Standing_inside_and_still_presses_the_emote_after_two_seconds_and_finishes_when_recorded()
    {
        var pressedAt = -1;
        var visit = new VistaVisit(false);
        var actions = new List<VisitDo>();
        for (var tick = 0; tick < 200 && !visit.Finished; tick++)
        {
            var now = T0.AddMilliseconds(tick * 100);
            var act = visit.Next(Ready(now) with { Recorded = pressedAt >= 0 && tick > pressedAt + 10 }, now);
            if (act == VisitDo.Emote && pressedAt < 0) pressedAt = tick;
            if (act != VisitDo.Wait) actions.Add(act);
        }
        Assert.Equal([VisitDo.Emote], actions);
        Assert.True(visit.Succeeded);
        Assert.InRange(pressedAt, 20, 21);
    }

    [Fact]
    public void The_emote_waits_for_two_still_seconds()
    {
        var visit = new VistaVisit(false);
        Assert.Equal(VisitDo.Wait, visit.Next(Ready(T0), T0));
        Assert.Equal(VisitDo.Wait, visit.Next(Ready(T0), T0.AddSeconds(1.9)));
        Assert.Equal(VisitDo.Emote, visit.Next(Ready(T0), T0.AddSeconds(2.1)));
    }

    [Fact]
    public void Outside_the_volume_it_walks_first_and_gives_up_when_it_cannot_get_in()
    {
        var (actions, visit) = Run((_, now) => Ready(now) with { Inside = false }, 120);
        Assert.Equal([VisitDo.Walk, VisitDo.StepCloser], actions);
        Assert.True(visit.Finished);
        Assert.False(visit.Succeeded);
        Assert.Equal(VisitEnd.CantStand, visit.End);
    }

    [Fact]
    public void An_unrecorded_emote_is_tried_once_more_from_closer_then_left_to_the_player()
    {
        var (actions, visit) = Run((_, now) => Ready(now), 60);
        Assert.Equal([VisitDo.Emote, VisitDo.StepCloser, VisitDo.Emote], actions);
        Assert.Equal(VisitEnd.NotRecorded, visit.End);
    }

    [Fact]
    public void A_second_try_at_the_same_vista_presses_only_what_the_first_left_of_one_emote_and_one_retry()
    {
        var (once, afterOne) = Run((_, now) => Ready(now), 60, pressedBefore: 1);
        Assert.Equal([VisitDo.Emote], once);
        Assert.Equal(VisitEnd.NotRecorded, afterOne.End);
        Assert.Equal(2, afterOne.Presses);

        var (none, afterTwo) = Run((_, now) => Ready(now), 60, pressedBefore: 2);
        Assert.Empty(none);
        Assert.Equal(VisitEnd.NotRecorded, afterTwo.End);

        // A seat emote is pressed once in all: a second try after it presses nothing.
        var (seatNone, seat) = Run((_, now) => Ready(now), 60, seat: true, pressedBefore: 1);
        Assert.Empty(seatNone);
        Assert.Equal(VisitEnd.NotRecorded, seat.End);
    }

    [Fact]
    public void A_refused_emote_waits_without_using_a_press_and_gives_up_after_five_seconds()
    {
        var (actions, visit) = Run((_, now) => Ready(now) with { EmoteUsable = false }, 30);
        Assert.Empty(actions);
        Assert.Equal(VisitEnd.EmoteRefused, visit.End);
    }

    [Fact]
    public void Mounted_it_dismounts_before_the_emote()
    {
        var mounted = true;
        var visit = new VistaVisit(false);
        var first = visit.Next(Ready(T0) with { Mounted = mounted }, T0);
        Assert.Equal(VisitDo.Dismount, first);
        mounted = false;
        Assert.Equal(VisitDo.Wait, visit.Next(Ready(T0) with { Mounted = mounted }, T0.AddSeconds(1)));
        Assert.Equal(VisitDo.Emote, visit.Next(Ready(T0), T0.AddSeconds(3.1)));
    }

    [Fact]
    public void Movement_or_a_closed_window_restarts_the_still_wait()
    {
        var visit = new VistaVisit(false);
        visit.Next(Ready(T0), T0);
        visit.Next(Ready(T0) with { WindowOpen = false }, T0.AddSeconds(1.5));
        Assert.Equal(VisitDo.Wait, visit.Next(Ready(T0), T0.AddSeconds(2.5)));
        visit.Next(Ready(T0) with { Still = false }, T0.AddSeconds(3));
        Assert.Equal(VisitDo.Wait, visit.Next(Ready(T0), T0.AddSeconds(4.5)));
        Assert.Equal(VisitDo.Emote, visit.Next(Ready(T0), T0.AddSeconds(5.1)));
    }

    [Fact]
    public void Already_recorded_finishes_at_once()
    {
        var visit = new VistaVisit(false);
        Assert.Equal(VisitDo.Wait, visit.Next(Ready(T0) with { Recorded = true }, T0));
        Assert.True(visit.Succeeded);
    }

    [Fact]
    public void A_seat_emote_stands_up_once_after_it_is_recorded()
    {
        var pressedAt = -1;
        var visit = new VistaVisit(true);
        var actions = new List<VisitDo>();
        for (var tick = 0; tick < 200 && !visit.Finished; tick++)
        {
            var now = T0.AddMilliseconds(tick * 100);
            var recorded = pressedAt >= 0 && tick > pressedAt + 5;
            var act = visit.Next(Ready(now) with { Recorded = recorded, Seated = pressedAt >= 0 }, now);
            if (act == VisitDo.Emote && pressedAt < 0) pressedAt = tick;
            if (act != VisitDo.Wait) actions.Add(act);
        }
        Assert.Equal([VisitDo.Emote, VisitDo.StandUp], actions);
        Assert.True(visit.Succeeded);
    }

    [Fact]
    public void A_mount_that_will_not_let_go_ends_after_four_presses()
    {
        var (actions, visit) = Run((_, now) => Ready(now) with { Mounted = true }, 30);
        Assert.Equal(Enumerable.Repeat(VisitDo.Dismount, VistaVisit.MostDismounts), actions);
        Assert.Equal(VisitEnd.CantDismount, visit.End);
    }

    [Fact]
    public void Mounted_outside_the_volume_it_gets_off_before_walking()
    {
        var visit = new VistaVisit(false);
        Assert.Equal(VisitDo.Dismount, visit.Next(Ready(T0) with { Mounted = true, Inside = false }, T0));
        Assert.Equal(VisitDo.Walk, visit.Next(Ready(T0) with { Inside = false }, T0.AddSeconds(1)));
    }

    [Fact]
    public void A_seat_emote_that_is_not_recorded_is_pressed_once_and_stood_up_from()
    {
        var pressed = false;
        var visit = new VistaVisit(true);
        var actions = new List<VisitDo>();
        for (var tick = 0; tick < 300 && !visit.Finished; tick++)
        {
            var now = T0.AddMilliseconds(tick * 100);
            var act = visit.Next(Ready(now) with { Seated = pressed }, now);
            if (act == VisitDo.Emote) pressed = true;
            if (act == VisitDo.StandUp) pressed = false;
            if (act != VisitDo.Wait) actions.Add(act);
        }
        Assert.Equal([VisitDo.Emote, VisitDo.StandUp], actions);
        Assert.Equal(VisitEnd.NotRecorded, visit.End);
    }

    [Fact]
    public void Seated_by_the_player_it_stands_before_the_emote()
    {
        var seated = true;
        var visit = new VistaVisit(false);
        var actions = new List<VisitDo>();
        for (var tick = 0; tick < 100 && visit.Presses == 0; tick++)
        {
            var now = T0.AddMilliseconds(tick * 100);
            var act = visit.Next(Ready(now) with { Seated = seated }, now);
            if (act == VisitDo.StandUp) seated = false;
            if (act != VisitDo.Wait) actions.Add(act);
        }
        Assert.Equal([VisitDo.StandUp, VisitDo.Emote], actions);
    }

    [Fact]
    public void A_walk_that_keeps_going_is_cut_off_after_its_limit()
    {
        var (actions, visit) = Run((_, now) => Ready(now) with { Inside = false, Walking = true }, 90);
        Assert.Equal([VisitDo.Walk, VisitDo.StepCloser], actions);
        Assert.Equal(VisitEnd.CantStand, visit.End);
    }

    [Fact]
    public void Recorded_during_a_walk_finishes_at_once()
    {
        var visit = new VistaVisit(false);
        Assert.Equal(VisitDo.Walk, visit.Next(Ready(T0) with { Inside = false }, T0));
        visit.Next(Ready(T0) with { Recorded = true, Inside = false, Walking = true }, T0.AddSeconds(2));
        Assert.True(visit.Succeeded);
    }
}
