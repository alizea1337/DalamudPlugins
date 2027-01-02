using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace Provenance.Core.Logic.Estimating;

internal readonly record struct SimulationSelection(bool Gathering, uint Id)
{
    public bool KeepsPartial(SimulationSelection next, int count)
        => Id != 0 && (this == next && count == 0 || Gathering && next.Gathering && next.Id == 0);
}

internal readonly record struct SimulationCommand(int Count, bool Cancel)
{
    internal const int Maximum = 5000;

    internal static SimulationCommand? Parse(string argument)
    {
        argument = argument.Trim();
        if (argument.Length == 0) return new(0, false);
        if (argument.Equals("cancel", StringComparison.OrdinalIgnoreCase)) return new(0, true);
        return int.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            && n is >= 1 and <= Maximum ? new(n, false) : null;
    }
}

internal interface ISimulationRun : IDisposable
{
    SimulationState State { get; }
    int Requested { get; }
    int Completed { get; }
    Exception? Error { get; }
    void Cancel();
}

internal enum SimulationState { Preparing, Running, Complete, Cancelled, Failed }

/// <summary>
/// One background calculation over a snapshot. The single writer publishes completed samples in
/// order. Once published a sample is immutable, including on cancellation or a failed preparation.
/// </summary>
internal sealed class SimulationRun<T> : ISimulationRun where T : struct
{
    private readonly T[] samples;
    private readonly CancellationTokenSource stop = new();
    private volatile SimulationState state;
    private int count;
    private bool disposed;

    public Task Completion { get; }
    public SimulationState State => state;
    public int Requested => samples.Length;
    public int Completed => Volatile.Read(ref count);
    public ReadOnlySpan<T> Results => samples.AsSpan(0, Completed);
    public Exception? Error { get; private set; }

    public SimulationRun(int count, Func<Random, T> sample, int seed = 0)
        : this(count, _ => Task.FromResult(sample), seed) { }

    public SimulationRun(int count, Func<CancellationToken, Task<Func<Random, T>>> prepare, int seed = 0)
    {
        if (count is < 1 or > SimulationCommand.Maximum) throw new ArgumentOutOfRangeException(nameof(count));
        samples = new T[count];
        Completion = Task.Run(async () =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(1));
            try
            {
                var token = timeout.Token;
                token.ThrowIfCancellationRequested();
                var sample = await prepare(token).ConfigureAwait(false);
                var rng = new Random(seed);
                state = SimulationState.Running;
                for (var i = 0; i < samples.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    samples[i] = sample(rng);
                    Volatile.Write(ref this.count, i + 1);
                }
                // Keep a final sample that returned, but honour a cancellation requested while it ran.
                token.ThrowIfCancellationRequested();
                state = SimulationState.Complete;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                state = SimulationState.Cancelled;
            }
            catch (Exception ex)
            {
                Error = timeout.IsCancellationRequested ? new TimeoutException("Simulation time limit exceeded.", ex) : ex;
                state = SimulationState.Failed;
            }
        });
    }

    public void Cancel()
    {
        if (!disposed && !Completion.IsCompleted) stop.Cancel();
    }

    public void Dispose()
    {
        if (disposed) return;
        Cancel();
        disposed = true;
        // Never block a draw or framework tick on the gatherer's search.
        if (Completion.IsCompleted) stop.Dispose();
        else _ = Completion.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
    }
}
