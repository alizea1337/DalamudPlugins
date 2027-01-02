using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Provenance.Tests;

/// <summary>
/// Many tests hold a thread while they wait for background work. With as many pool threads as cores, that work may not get one for seconds
/// on a busy machine, and a test that waits by the clock fails for no fault of the plugin.
/// </summary>
internal static class TestThreads
{
    private const int Least = 64;

    [ModuleInitializer]
    internal static void Widen()
    {
        ThreadPool.GetMinThreads(out var workers, out var ports);
        ThreadPool.SetMinThreads(Math.Max(workers, Least), ports);
    }
}
