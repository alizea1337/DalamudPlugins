using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Provenance.Core.Logic.Nav.Maps;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// The processor's logical cores and which of them are efficiency cores (Windows' CPU sets: on a hybrid processor
/// the efficiency cores have the lowest efficiency class), and keeping a map builder on them for "gentle". Both are
/// hints: on a processor without efficiency cores, under Wine (where pinning does nothing) or when Windows says
/// nothing, the builders simply run anywhere at their low priority.
/// </summary>
internal static class CpuCores
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CpuSet
    {
        public uint Size;
        public uint Type;
        public uint Id;
        public ushort Group;
        public byte LogicalProcessorIndex;
        public byte CoreIndex;
        public byte LastLevelCacheIndex;
        public byte NumaNodeIndex;
        public byte EfficiencyClass;
        public byte Flags;
        public uint Reserved;
        public ulong AllocationTag;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemCpuSetInformation(IntPtr information, uint bufferLength, out uint returnedLength, IntPtr process, uint flags);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetThreadSelectedCpuSets(IntPtr thread, uint[]? cpuSetIds, uint cpuSetIdCount);

    private static readonly Lazy<(int Logical, uint[] Efficiency)> Info = new(Read);

    /// <summary>How many logical cores the PC has.</summary>
    public static int Logical => Info.Value.Logical;

    /// <summary>How many of them are efficiency cores (0 when the processor has none or Windows doesn't say).</summary>
    public static int Efficiency => Info.Value.Efficiency.Length;

    /// <summary>The plan for a speed on this PC.</summary>
    public static WorkerPlan Plan(MapBuildSpeed speed) => WorkerPlan.For(speed, Logical, Efficiency);

    /// <summary>On a builder's own thread: keeps it on the efficiency cores when the plan says so, else lets it run anywhere.</summary>
    public static void Apply(WorkerPlan plan)
    {
        try
        {
            var sets = Info.Value.Efficiency;
            if (plan.EfficiencyCoresOnly && sets.Length > 0) SetThreadSelectedCpuSets(GetCurrentThread(), sets, (uint)sets.Length);
            else SetThreadSelectedCpuSets(GetCurrentThread(), null, 0);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    private static (int, uint[]) Read()
    {
        var logical = Math.Max(1, Environment.ProcessorCount);
        try
        {
            GetSystemCpuSetInformation(IntPtr.Zero, 0, out var length, IntPtr.Zero, 0);
            if (length == 0) return (logical, Array.Empty<uint>());
            var buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!GetSystemCpuSetInformation(buffer, length, out length, IntPtr.Zero, 0)) return (logical, Array.Empty<uint>());
                var sets = new List<(uint Id, byte Class)>();
                for (var at = 0; at + 24 <= length;)
                {
                    var set = Marshal.PtrToStructure<CpuSet>(buffer + at);
                    if (set.Size == 0) break;
                    if (set.Type == 0) sets.Add((set.Id, set.EfficiencyClass));
                    at += (int)set.Size;
                }
                if (sets.Count == 0) return (logical, Array.Empty<uint>());
                byte low = 255, high = 0;
                foreach (var (_, c) in sets)
                {
                    low = Math.Min(low, c);
                    high = Math.Max(high, c);
                }
                // One class for every core: not a hybrid processor.
                if (low == high) return (logical, Array.Empty<uint>());
                var efficiency = new List<uint>();
                foreach (var (id, c) in sets)
                    if (c == low) efficiency.Add(id);
                return (logical, efficiency.ToArray());
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ArgumentException)
        {
            return (logical, Array.Empty<uint>());
        }
    }
}
