namespace Provenance.Core.Logic.Nav.Ground;

public sealed partial class GroundTileBuilder
{
    private static readonly string[] Stages = ["erode", "regions", "contours", "polygons", "detail", "detour"];
    private static readonly long[] Bytes = new long[Stages.Length];
    private static readonly long[] Calls = new long[Stages.Length];
    [ThreadStatic] private static long before;
    internal static bool ProfileEnabled { get; set; }

    static partial void StartSample()
    {
        if (ProfileEnabled) before = GC.GetAllocatedBytesForCurrentThread();
    }

    static partial void EndSample(int stage)
    {
        if (!ProfileEnabled) return;
        Interlocked.Add(ref Bytes[stage], GC.GetAllocatedBytesForCurrentThread() - before);
        Interlocked.Increment(ref Calls[stage]);
    }

    internal static void PrintProfile()
    {
        for (var i = 0; i < Stages.Length; i++)
            Console.Error.WriteLine($"{Stages[i]}: {Calls[i]} calls, {Bytes[i]} bytes, mean {Bytes[i] / Math.Max(1, Calls[i])} bytes");
    }
}
