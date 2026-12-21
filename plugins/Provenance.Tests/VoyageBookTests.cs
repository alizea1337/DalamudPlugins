using System.IO;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using Provenance.Modules.Ocean.Logic;
using Xunit;

namespace Provenance.Tests;

public class VoyageBookTests
{
    private static readonly VoyageRecord Full = new(1_766_300_400, 12, [101, 102, 103], [VoyageTime.Day, VoyageTime.Sunset, VoyageTime.Night],
        13_171, 10_420, [3, 9], 52, [1, 0, 1], [new VoyageMission(4, 13), new VoyageMission(7, 2)], VoyagePlayer.Provenance, 412_000, 151, 82);

    [Fact]
    public void A_voyage_written_as_a_line_reads_back_the_same()
    {
        var line = VoyageBook.Line(Full);
        Assert.DoesNotContain('\n', line);
        var back = VoyageBook.Parse(line);
        Assert.NotNull(back);
        Assert.Equal(Full.At, back!.At);
        Assert.Equal(Full.Route, back.Route);
        Assert.Equal(Full.Stops, back.Stops);
        Assert.Equal(Full.Times, back.Times);
        Assert.Equal(Full.Points, back.Points);
        Assert.Equal(Full.FishPoints, back.FishPoints);
        Assert.Equal(Full.Bonuses, back.Bonuses);
        Assert.Equal(Full.Caught, back.Caught);
        Assert.Equal(Full.Currents, back.Currents);
        Assert.Equal(Full.Missions, back.Missions);
        Assert.Equal(VoyagePlayer.Provenance, back.Played);
        Assert.Equal(Full.Experience, back.Experience);
        Assert.Equal(Full.PurpleScrips, back.PurpleScrips);
        Assert.Equal(Full.OrangeScrips, back.OrangeScrips);
    }

    [Fact]
    public void Values_that_could_not_be_read_stay_unknown()
    {
        var bare = new VoyageRecord(1_766_300_400, 12, [], [], null, null, [], null, null, [], null, null, null, null);
        var back = VoyageBook.Parse(VoyageBook.Line(bare));
        Assert.NotNull(back);
        Assert.Null(back!.Points);
        Assert.Null(back.Caught);
        Assert.Null(back.Currents);
        Assert.Null(back.Played);
        Assert.Empty(back.Missions);
    }

    [Fact]
    public void A_damaged_line_or_one_from_a_later_format_is_skipped_and_the_rest_are_read()
    {
        var lines = new[]
        {
            VoyageBook.Line(Full),
            "{\"v\":1,\"at\":17663",
            "not json",
            "",
            "{\"v\":99,\"at\":1766300400,\"route\":12}",
            "{\"v\":1,\"route\":12}",
            "{\"v\":1,\"at\":1766307600,\"route\":14,\"points\":9000,\"someLaterField\":true}",
        };
        var read = VoyageBook.Read(lines);
        Assert.Equal(new long[] { 1_766_300_400, 1_766_307_600 }, read.Select(r => r.At));
        Assert.Equal(9000u, read[1].Points);
    }

    [Fact]
    public void A_voyage_is_kept_once_per_sailing()
    {
        // Registration opens on the even UTC hours: 1,766,296,800 is one, the voyage ends within the same two hours.
        Assert.Equal(VoyageBook.Sailing(1_766_296_800 + 2_700), VoyageBook.Sailing(1_766_296_800 + 7_199));
        Assert.NotEqual(VoyageBook.Sailing(1_766_296_800 + 7_199), VoyageBook.Sailing(1_766_296_800 + 7_200));
        var kept = new[] { Full with { At = 1_766_296_800 + 3_000 } };
        Assert.True(VoyageBook.Has(kept, 1_766_296_800 + 4_000));
        Assert.False(VoyageBook.Has(kept, 1_766_296_800 + 7_300));
    }

    [Fact]
    public void Voyages_are_appended_to_the_file_and_cleared_with_it()
    {
        var dir = Path.Combine(Path.GetTempPath(), "prov-voyages-" + System.Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "1234.jsonl");
        try
        {
            Assert.Empty(VoyageBook.Load(path)!);
            Assert.True(VoyageBook.Append(path, Full));
            Assert.True(VoyageBook.Append(path, Full with { At = Full.At + 7_200, Points = 9_000 }));
            Assert.Equal(new uint?[] { 13_171, 9_000 }, VoyageBook.Load(path)!.Select(r => r.Points));
            Assert.True(VoyageBook.Clear(path));
            Assert.Empty(VoyageBook.Load(path)!);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_voyage_appended_after_a_line_cut_short_by_a_crash_starts_on_its_own_line()
    {
        var dir = Path.Combine(Path.GetTempPath(), "prov-voyages-" + System.Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "1234.jsonl");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, VoyageBook.Line(Full) + "\n" + "{\"v\":1,\"at\":17663");
            Assert.True(VoyageBook.Append(path, Full with { At = Full.At + 7_200, Points = 9_000 }));
            Assert.Equal(new uint?[] { 13_171, 9_000 }, VoyageBook.Load(path)!.Select(r => r.Points));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_line_with_a_time_no_calendar_can_show_is_skipped()
    {
        Assert.Null(VoyageBook.Parse("{\"v\":1,\"at\":999999999999999,\"route\":12}"));
        Assert.Null(VoyageBook.Parse("{\"v\":1,\"at\":-999999999999999,\"route\":12}"));
        Assert.NotNull(VoyageBook.Parse("{\"v\":1,\"at\":1766300400,\"route\":12}"));
    }

    [Fact]
    public void An_empty_mission_entry_is_dropped_and_the_others_kept()
    {
        var back = VoyageBook.Parse("{\"v\":1,\"at\":1766300400,\"route\":12,\"missions\":[null,{\"id\":4,\"count\":13}]}");
        Assert.NotNull(back);
        Assert.Equal(new[] { new VoyageMission(4, 13) }, back!.Missions);
    }

    [Fact]
    public void A_file_another_program_holds_shut_is_not_read_as_an_empty_book()
    {
        var dir = Path.Combine(Path.GetTempPath(), "prov-voyages-" + System.Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "1234.jsonl");
        try
        {
            Assert.True(VoyageBook.Append(path, Full));
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.Null(VoyageBook.Load(path));
            Assert.Single(VoyageBook.Load(path)!);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
