using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Planning;
using Provenance.Modules.Logbook.Logic;
using Xunit;

namespace Provenance.Tests;

public partial class LogbookSessionTests
{
    private sealed class TourWorker : Worker, ITourLogWorker
    {
        public Vector3? Position { get; set; } = Vector3.Zero;
        public CancellationToken Token;
        public bool Wait;
        public VisitTour Compare(IReadOnlyList<LogEntry> entries, Vector3 start, DateTime now)
            => new(entries.Select(e => new TourStop(130, new(e.Id, 0, 0))).ToList(), 130, start, now, _ => new([], 10),
                (stop, _, token) =>
                {
                    Token = token;
                    if (Wait) return new TaskCompletionSource<IReadOnlyList<float?>?>().Task;
                    // Visit 1 is physically closer, but the only short way through both starts at 2.
                    return Task.FromResult<IReadOnlyList<float?>?>(stop.At.X == 1 ? [2, 1] : [5, 40]);
                });
    }

    [Fact]
    public void Whole_log_compares_the_route_to_both_marks_before_choosing_the_first()
    {
        var worker = new TourWorker();
        var run = Make(worker, Near, Far);
        for (var i = 0; i < 5; i++) run.Tick(Now, 130);
        Assert.Equal(Far.Id, Assert.Single(worker.Starts).Id);
        Assert.True(worker.Token.IsCancellationRequested);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("stop")]
    [InlineData("move")]
    [InlineData("zone")]
    [InlineData("timeout")]
    public void Waiting_for_a_hunting_route_is_bounded_and_can_be_interrupted(string action)
    {
        var worker = new TourWorker { Wait = true };
        var run = Make(worker, Near, Far);
        for (var i = 0; i < 5; i++) run.Tick(Now, 130);
        Assert.Empty(worker.Starts);
        var token = worker.Token;
        if (action == "pause") run.Pause(Now);
        if (action == "stop") run.Stop("Stop", false, false, Now);
        if (action == "move") worker.Position = new Vector3(10, 0, 0);
        run.Tick(action == "timeout" ? Now.AddSeconds(3) : Now, action == "zone" ? 140u : 130u);
        Assert.True(token.IsCancellationRequested);
        if (action is "timeout" or "move") Assert.Equal(Near.Id, Assert.Single(worker.Starts).Id);
        else Assert.Empty(worker.Starts);
    }
}
