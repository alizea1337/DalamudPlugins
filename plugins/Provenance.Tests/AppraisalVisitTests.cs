using System.Collections.Generic;
using Provenance.Core.Logic.Scrips;
using Xunit;

namespace Provenance.Tests;

public class AppraisalVisitTests
{
    [Fact]
    public void Recheck_before_travel_and_talk_and_report_reserved_items_only_once()
    {
        var saved = new HashSet<uint>();
        var notes = new List<string>();
        var visit = new AppraisalVisit(saved.Contains, notes.Add);
        var queue = new List<uint> { 1, 2 };
        Assert.True(visit.StillNeeded(queue));
        Assert.Empty(notes);
        saved.Add(1);
        Assert.True(visit.StillNeeded(queue));
        Assert.Equal([2u], queue);
        Assert.Single(notes);
        saved.Add(2);
        Assert.False(visit.StillNeeded(queue));
        Assert.Empty(queue);
        Assert.Single(notes);
        Assert.Equal(notes[0], visit.Problem);
        if (!visit.Reported(visit.Problem!)) notes.Add(visit.Problem!);
        Assert.Single(notes);
        Assert.False(visit.Reported("A different stop."));
    }

    [Fact]
    public void An_order_edit_does_not_remove_the_item_waiting_for_a_receipt()
    {
        var notes = new List<string>();
        var visit = new AppraisalVisit(_ => true, notes.Add);
        var queue = new List<uint> { 3 };
        Assert.True(visit.StillNeeded(queue, pending: true));
        Assert.Equal([3u], queue);
        Assert.Empty(notes);
        Assert.False(visit.StillNeeded(queue));
        var why = Assert.Single(notes);
        visit.Report("Another item was too low.");
        Assert.Equal(why + " Another item was too low.", visit.Problem);
        Assert.Equal(2, notes.Count);
        Assert.True(visit.Reported(visit.Problem!));
        visit.Reset();
        Assert.False(visit.Reported(why));
        Assert.Null(visit.Problem);
        Assert.True(visit.KeepForOrder(3));
        Assert.Equal(3, notes.Count);
    }
}
