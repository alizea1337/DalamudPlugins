using System;
using System.Collections.Generic;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public class LogbookProgressTests
{
    private static readonly LogEntry First = new(115, 500, 8, 3, "Maple Wand");
    private static readonly LogEntry OtherJob = new(215, 500, 10, 4, "Maple Wand");
    private static readonly LogEntry Unread = new(556, 700, 10, 12, "Ash Staff");

    [Fact]
    public void Reads_the_game_in_slices_and_keeps_unread_entries_out_of_missing_and_completed()
    {
        var scan = new LogScan([First, OtherJob, Unread]);
        var read = new List<uint>();
        bool? Recorded(LogEntry row)
        {
            read.Add(row.Id);
            return row.Id == First.Id ? true : row.Id == OtherJob.Id ? false : null;
        }
        Assert.Null(scan.Advance(1, Recorded));
        Assert.Equal(new[] { First.Id }, read);
        var page = Assert.IsType<LogProgress>(scan.Advance(2, Recorded));
        Assert.Equal(3, page.Total);
        Assert.Equal(1, page.Completed);
        Assert.Equal(1, page.Unread);
        Assert.Equal(new[] { OtherJob }, page.Missing);
    }
}
