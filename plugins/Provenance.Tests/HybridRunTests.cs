using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Estimating;
using Xunit;

namespace Provenance.Tests;

public class HybridRunTests
{
    [Fact]
    public void Reopening_an_unreadable_gathering_row_keeps_the_cancelled_item_while_the_picker_is_open()
    {
        var item = new SimulationSelection(true, 4869);
        Assert.True(item.KeepsPartial(new(true, 0), 0));
        Assert.True(item.KeepsPartial(new(true, 0), 5000));
        Assert.True(item.KeepsPartial(item, 0));
        Assert.False(item.KeepsPartial(item, 5000));
        Assert.False(item.KeepsPartial(new(true, 4870), 0));
        Assert.False(item.KeepsPartial(new(false, 4869), 0));
        Assert.False(new SimulationSelection(false, 4869).KeepsPartial(new(true, 0), 0));
        Assert.False(new SimulationSelection(false, 4869).KeepsPartial(new(false, 0), 0));
    }

    [Theory]
    [InlineData(5000, true, 57)]
    [InlineData(5000, false, 58)]
    [InlineData(58, false, 58)]
    public async Task Cancelling_keeps_every_completed_trial_and_never_appends_an_unfinished_one(
        int requested, bool sampleChecksCancellation, int expectedResults)
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        Task<Func<Random, int>> Prepare(CancellationToken token) => Task.FromResult<Func<Random, int>>(_ =>
        {
            if (++calls == 58)
            {
                held.SetResult();
                if (!token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30))) throw new TimeoutException();
                if (sampleChecksCancellation) token.ThrowIfCancellationRequested();
            }
            return calls;
        });
        using var run = new SimulationRun<int>(requested, Prepare);
        // A busy test pool can delay startup. Measure cancellation only once the worker is in a trial.
        await held.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(57, run.Results.Length);
        Assert.Equal(SimulationState.Running, run.State);
        run.Cancel();
        run.Cancel();
        await run.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(SimulationState.Cancelled, run.State);
        Assert.Equal(58, calls);
        Assert.Equal(Enumerable.Range(1, expectedResults), run.Results.ToArray());
    }

    [Fact]
    public async Task Preparing_a_node_can_be_cancelled_before_the_first_sample()
    {
        var preparing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<Func<Random, int>> Wait(CancellationToken token)
        {
            preparing.SetResult();
            await Task.Delay(TimeSpan.FromSeconds(10), token);
            return _ => 99;
        }
        using var run = new SimulationRun<int>(5000, Wait);
        await preparing.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(SimulationState.Preparing, run.State);
        run.Cancel();
        await run.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(SimulationState.Cancelled, run.State);
        Assert.True(run.Results.IsEmpty);
    }

    [Fact]
    public async Task Every_run_owns_its_samples_and_a_failed_run_cannot_report_success()
    {
        using var run = new SimulationRun<int>(5000, r => r.Next(100), 66);
        using var other = new SimulationRun<int>(5000, r => r.Next(100), 66);
        var count = 0;
        using var fault = new SimulationRun<int>(5000, (Random _) => ++count == 4 ? throw new InvalidOperationException() : count);
        await Task.WhenAll(run.Completion, other.Completion, fault.Completion);
        Assert.Equal(5000, run.Results.Length);
        Assert.Equal(run.Results.ToArray(), other.Results.ToArray());
        run.Cancel();
        Assert.Equal(SimulationState.Complete, run.State);
        Assert.Equal(SimulationState.Failed, fault.State);
        Assert.IsType<InvalidOperationException>(fault.Error);
        Assert.Equal(new[] { 1, 2, 3 }, fault.Results.ToArray());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5001)]
    public void The_window_cannot_launch_an_unbounded_run(int count)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationRun<int>(count, r => r.Next()));

    [Theory]
    [InlineData("", 0, false)]
    [InlineData(" 5000 ", 5000, false)]
    [InlineData("1", 1, false)]
    [InlineData("CANCEL", 0, true)]
    public void The_command_distinguishes_open_start_and_cancel(string argument, int count, bool cancel)
        => Assert.Equal(new SimulationCommand(count, cancel), SimulationCommand.Parse(argument));

    [Theory]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("5001")]
    [InlineData("5,000")]
    [InlineData("cancel 5")]
    [InlineData("not a number")]
    public void A_typo_never_runs_cancels_or_silently_truncates_a_batch(string argument)
        => Assert.Null(SimulationCommand.Parse(argument));
}
