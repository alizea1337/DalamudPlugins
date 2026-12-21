using System.Collections.Generic;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

public class VoyageWatchTests
{
    private const long Start = 1_766_297_700;
    private static readonly OceanRoute Route = new(12, 900, 0, "Bloodbrine Sea",
    [
        new OceanStop(101, 1, 2, "Galadion Bay", VoyageTime.Day),
        new OceanStop(102, 3, 4, "The Southern Strait of Merlthor", VoyageTime.Sunset),
        new OceanStop(103, 5, 6, "The Bloodbrine Sea", VoyageTime.Night),
    ]);
    private static readonly VoyageMission[] Missions = [new(4, 13), new(7, 2), new(9, 0)];
    private static readonly VoyageOutcome Window = new(VoyageResultSource.Window, new VoyageResultRead(13_171, 412_000, 151, 82), [3, 9], 52, 10_420);
    private static readonly VoyageOutcome Director = new(VoyageResultSource.Director, new VoyageResultRead(13_171, 412_000, 151, 82), [3, 9], 52);

    private readonly VoyageWatch watch = new(id => id == Route.Id ? Route : null);
    private double clock;

    private static VoyageSighting Waiting => new(12, 0, false, false, false, 0, 420, []);
    private static VoyageSighting Fishing(int stop, bool spectral = false, int left = 400) => new(12, stop, true, false, spectral, left, 420, Missions);
    private static VoyageSighting Sailing(int stop) => new(12, stop, false, false, false, 0, 420, Missions);
    private static VoyageSighting Finished(VoyageOutcome? outcome) => new(12, -1, false, true, false, 0, 420, Missions, outcome);

    private VoyageRecord? See(VoyageSighting? ship, bool provenance = true, bool loading = false, bool inDuty = true, double step = 0.5)
    {
        clock += step;
        return watch.Observe(ship, loading, inDuty, provenance, Start + (long)clock, clock);
    }

    /// <summary>Boards, fishes all three stops (a current at the first and the last), and reaches the results.</summary>
    private void SailAll(bool provenanceAtSecond = true)
    {
        Assert.Null(See(Waiting));
        Assert.Null(See(Fishing(0)));
        Assert.Null(See(Fishing(0, spectral: true)));
        Assert.Null(See(Fishing(0)));
        Assert.Null(See(null, loading: true));
        Assert.Null(See(Sailing(1)));
        Assert.Null(See(Fishing(1), provenance: provenanceAtSecond));
        Assert.Null(See(Sailing(2)));
        Assert.Null(See(Fishing(2, spectral: true)));
    }

    [Fact]
    public void A_voyage_watched_from_boarding_is_recorded_once_its_result_window_holds_still()
    {
        SailAll();
        Assert.Null(See(Finished(null)));
        Assert.Null(See(Finished(Window)));
        var record = See(Finished(Window), step: 1.1);
        Assert.NotNull(record);
        Assert.Equal(12u, record!.Route);
        Assert.Equal(new uint[] { 101, 102, 103 }, record.Stops);
        Assert.Equal(new[] { VoyageTime.Day, VoyageTime.Sunset, VoyageTime.Night }, record.Times);
        Assert.Equal(13_171u, record.Points);
        Assert.Equal(10_420u, record.FishPoints);
        Assert.Equal(52, record.Caught);
        Assert.Equal(new uint[] { 3, 9 }, record.Bonuses);
        Assert.Equal(new[] { 1, 0, 1 }, record.Currents);
        Assert.Equal(Missions, record.Missions);
        Assert.Equal(VoyagePlayer.Provenance, record.Played);
        Assert.Equal(412_000u, record.Experience);
        Assert.Equal(151, record.PurpleScrips);
        Assert.Equal(82, record.OrangeScrips);
        // Once: the window staying up, or the records being cleared while still aboard, doesn't add it again.
        Assert.Null(See(Finished(Window), step: 5));
        Assert.Null(See(null));
    }

    [Fact]
    public void The_directors_result_waits_a_little_for_the_window_and_is_kept_without_the_fish_points_when_it_never_comes()
    {
        SailAll();
        Assert.Null(See(Finished(Director)));
        Assert.Null(See(Finished(Director), step: 1.1));
        Assert.Null(See(Finished(Director), step: VoyageWatch.WindowWait - 2));
        var record = See(Finished(Director), step: 2);
        Assert.NotNull(record);
        Assert.Equal(13_171u, record!.Points);
        Assert.Null(record.FishPoints);
        Assert.Equal(52, record.Caught);
    }

    [Fact]
    public void The_window_coming_up_during_the_wait_is_used()
    {
        SailAll();
        Assert.Null(See(Finished(Director)));
        Assert.Null(See(Finished(Director), step: 1.1));
        Assert.Null(See(Finished(Window), step: 1));
        var record = See(Finished(Window), step: 1.1);
        Assert.Equal(10_420u, record!.FishPoints);
    }

    [Fact]
    public void Leaving_with_a_settled_directors_result_keeps_it()
    {
        SailAll();
        Assert.Null(See(Finished(Director)));
        Assert.Null(See(Finished(Director), step: 1.1));
        Assert.Null(See(null, loading: true));
        var record = See(null, inDuty: false);
        Assert.Equal(13_171u, record!.Points);
    }

    [Fact]
    public void Leaving_a_finished_voyage_before_its_result_could_be_read_records_it_without_points()
    {
        SailAll();
        Assert.Null(See(Finished(null)));
        Assert.Null(See(null, loading: true));
        var record = See(null, inDuty: false);
        Assert.NotNull(record);
        Assert.Null(record!.Points);
        Assert.Null(record.Caught);
        Assert.Equal(new[] { 1, 0, 1 }, record.Currents);
        Assert.Equal(Missions, record.Missions);
    }

    [Fact]
    public void A_voyage_left_before_it_finished_is_not_recorded_and_the_next_one_starts_afresh()
    {
        Assert.Null(See(Waiting));
        Assert.Null(See(Fishing(0, spectral: true)));
        Assert.Null(See(null, inDuty: false));
        SailAll();
        Assert.Null(See(Finished(Window)));
        var record = See(Finished(Window), step: 1.1);
        Assert.Equal(new[] { 1, 0, 1 }, record!.Currents);
    }

    [Fact]
    public void A_voyage_joined_part_way_keeps_its_result_but_not_its_currents_or_who_fished()
    {
        Assert.Null(See(Fishing(0, left: 200)));
        Assert.Null(See(Fishing(1, spectral: true)));
        Assert.Null(See(Finished(Window)));
        var record = See(Finished(Window), step: 1.1);
        Assert.Equal(13_171u, record!.Points);
        Assert.Null(record.Currents);
        Assert.Null(record.Played);
    }

    [Fact]
    public void A_voyage_first_seen_sailing_away_from_its_first_stop_counts_as_joined_part_way()
    {
        Assert.Null(See(Sailing(0)));
        Assert.Null(See(Fishing(1, spectral: true)));
        Assert.Null(See(Finished(Window)));
        var record = See(Finished(Window), step: 1.1);
        Assert.Null(record!.Currents);
        Assert.Null(record.Played);
    }

    [Fact]
    public void A_voyage_seen_only_at_its_results_is_still_recorded()
    {
        Assert.Null(See(Finished(Window)));
        var record = See(Finished(Window), step: 1.1);
        Assert.Equal(13_171u, record!.Points);
        Assert.Null(record.Currents);
    }

    [Fact]
    public void A_stop_the_player_fished_makes_it_a_shared_voyage()
    {
        SailAll(provenanceAtSecond: false);
        Assert.Null(See(Finished(Window)));
        Assert.Equal(VoyagePlayer.Both, See(Finished(Window), step: 1.1)!.Played);
    }

    [Fact]
    public void A_voyage_the_player_fished_alone_says_so()
    {
        Assert.Null(See(Waiting, provenance: false));
        Assert.Null(See(Fishing(0), provenance: false));
        Assert.Null(See(Finished(Window), provenance: false));
        Assert.Equal(VoyagePlayer.Player, See(Finished(Window), provenance: false, step: 1.1)!.Played);
    }

    [Fact]
    public void Catches_and_fish_points_that_cant_be_real_are_left_unknown()
    {
        var odd = Window with { Caught = 40_000, FishPoints = 20_000 };
        Assert.Null(See(Finished(odd)));
        var record = See(Finished(odd), step: 1.1);
        Assert.Equal(13_171u, record!.Points);
        Assert.Null(record.Caught);
        Assert.Null(record.FishPoints);
    }

    [Fact]
    public void An_unknown_route_still_records_the_voyage_without_its_stops()
    {
        var other = new VoyageWatch(_ => null);
        Assert.Null(other.Observe(Finished(Window), false, true, true, Start, 0));
        var record = other.Observe(Finished(Window), false, true, true, Start + 2, 1.1);
        Assert.Equal(12u, record!.Route);
        Assert.Empty(record.Stops);
        Assert.Empty(record.Times);
    }

    [Fact]
    public void A_new_character_forgets_the_voyage_being_watched()
    {
        SailAll();
        watch.Forget();
        Assert.Null(See(Finished(Window)));
        var record = See(Finished(Window), step: 1.1);
        Assert.Null(record!.Currents);
    }

    [Fact]
    public void A_current_still_flagged_after_its_stop_ended_is_not_counted_for_the_next_stop()
    {
        Assert.Null(See(Waiting));
        Assert.Null(See(Fishing(0)));
        Assert.Null(See(Fishing(0, spectral: true)));
        Assert.Null(See(new VoyageSighting(12, 1, false, false, true, 0, 420, Missions)));
        Assert.Null(See(Fishing(1, spectral: true)));
        Assert.Null(See(Fishing(1)));
        Assert.Null(See(Sailing(2)));
        Assert.Null(See(Fishing(2)));
        Assert.Null(See(Finished(Window)));
        var record = See(Finished(Window), step: 1.1);
        Assert.Equal(new[] { 1, 0, 0 }, record!.Currents);
    }

    [Fact]
    public void A_current_already_running_when_the_watch_first_sees_a_stop_counts_once()
    {
        Assert.Null(See(Fishing(0, spectral: true)));
        Assert.Null(See(Fishing(0, spectral: true)));
        Assert.Null(See(Fishing(0)));
        Assert.Null(See(Sailing(1)));
        Assert.Null(See(Fishing(1)));
        Assert.Null(See(Sailing(2)));
        Assert.Null(See(Fishing(2)));
        Assert.Null(See(Finished(Window)));
        var record = See(Finished(Window), step: 1.1);
        Assert.Equal(new[] { 1, 0, 0 }, record!.Currents);
    }
}
