using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Crafting;

namespace Provenance.Core.Game;

/// <summary>
/// Runs raphael-cli (raphael-rs by KonaeAkira, Apache-2.0) to get a crafting rotation. The executable
/// ships next to Provenance; for local builds without it, the copy GatherBuddy Reborn ships is used.
/// Solutions are cached per recipe and stats, and the ones found are kept on disk (next to the settings), so a later
/// session has them at once until the stats change. A new raphael-cli starts the kept ones afresh.
/// </summary>
internal sealed class Raphael : IDisposable
{
    /// <summary>The one raphael-cli in serve mode, for re-planning during synthesis.</summary>
    public RaphaelServer Server { get; } = new(ExecutablePath, line => DebugLog.Write("raphael", line));

    /// <summary>Cancelled when Provenance unloads (one per load of the plugin): solver processes still running are ended, not left behind.</summary>
    private static readonly CancellationTokenSource unloading = new();
    private volatile bool disposed;

    public void Dispose()
    {
        unloading.Cancel();
        // Rotations kept in the last seconds are written now; a late write after a reload would overwrite the new file.
        bool flush;
        lock (keptLock) flush = saveScheduled;
        if (flush) SaveKept();
        disposed = true;
        Server.Dispose();
    }

    /// <summary>The longest a plan waits for rotations to be worked out; then the best found so far is taken and kept.</summary>
    public const int ThinkSeconds = 60;

    private const string ExeName = "raphael-cli.exe";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    private readonly ConcurrentDictionary<string, Task<RaphaelSolution>> cache = new();
    /// <summary>Estimates and the Cosmic plan ask for many recipes at once; three solver processes at a time.</summary>
    private static readonly SemaphoreSlim Gate = new(3);
    /// <summary>
    /// Work nobody waits for (solving kept rotations again, HQ chances): one at a time, and only while no crafter's solve
    /// waits for <see cref="Gate"/>.
    /// </summary>
    private static readonly SemaphoreSlim BackgroundGate = new(1);
    private static readonly SemaphoreSlim EstimateGate = new(1);
    /// <summary>Crafter solves waiting for <see cref="Gate"/>.</summary>
    private static int craftWaiting;

    private enum Lane { Normal, Craft, Background }

    /// <summary>Kept rotations at most (the least recently used go first).</summary>
    private const int KeptMost = 6000;

    private sealed class Kept
    {
        public uint[] Actions { get; set; } = Array.Empty<uint>();
        public int Final { get; set; }
        public int Max { get; set; }
        /// <summary>The quality HQ ingredients start the craft with (-1: kept before it was asked for).</summary>
        public int Initial { get; set; } = -1;
        /// <summary>The numbers the rotation was worked out for (null: kept before they were asked for).</summary>
        public SimSettings? Sim { get; set; }
        /// <summary>raphael-cli was asked for <see cref="Initial"/> and <see cref="Sim"/> (false: kept before that; solved again once).</summary>
        public bool Asked { get; set; }
        public DateTime Used { get; set; }
    }

    private readonly object keptLock = new();
    private Dictionary<string, Kept>? kept;
    private string keptVersion = "";
    private bool saveScheduled;

    private static string KeptFile => Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "raphael-rotations.json");

    /// <summary>Reads the kept rotations once (they're only good for the raphael-cli they came from).</summary>
    private Dictionary<string, Kept> KeptRotations()
    {
        lock (keptLock)
        {
            if (kept != null) return kept;
            kept = new Dictionary<string, Kept>();
            try
            {
                var exe = ExecutablePath();
                keptVersion = exe == null ? "" : $"{new FileInfo(exe).Length}-{File.GetLastWriteTimeUtc(exe).Ticks}";
                if (File.Exists(KeptFile))
                {
                    var file = System.Text.Json.JsonSerializer.Deserialize<KeptFileData>(File.ReadAllText(KeptFile));
                    if (file != null && file.Version == keptVersion && file.Rotations != null) kept = file.Rotations;
                }
            }
            catch (Exception e)
            {
                Services.Log.Warning("The kept rotations couldn't be read; starting afresh: {Message}", e.Message);
            }
            return kept;
        }
    }

    private sealed class KeptFileData
    {
        public string Version { get; set; } = "";
        public Dictionary<string, Kept>? Rotations { get; set; }
    }

    private void Keep(string key, RaphaelSolution solution)
    {
        lock (keptLock)
        {
            KeptRotations()[key] = new Kept
            {
                Actions = solution.Actions.ToArray(), Final = solution.FinalQuality, Max = solution.MaxQuality, Initial = solution.InitialQuality,
                Sim = solution.Sim, Asked = true, Used = DateTime.UtcNow,
            };
            if (saveScheduled) return;
            saveScheduled = true;
        }
        // A few seconds later, so a burst of solves is written once.
        Task.Delay(TimeSpan.FromSeconds(5)).ContinueWith(_ => SaveKept());
    }

    private void SaveKept()
    {
        if (disposed) return;
        try
        {
            string json;
            lock (keptLock)
            {
                saveScheduled = false;
                var rotations = kept ?? new Dictionary<string, Kept>();
                if (rotations.Count > KeptMost)
                    foreach (var old in rotations.OrderBy(r => r.Value.Used).Take(rotations.Count - KeptMost).Select(r => r.Key).ToList())
                        rotations.Remove(old);
                json = System.Text.Json.JsonSerializer.Serialize(new KeptFileData { Version = keptVersion, Rotations = rotations });
            }
            var temp = KeptFile + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, KeptFile, true);
        }
        catch (Exception e)
        {
            Services.Log.Warning("The rotations couldn't be kept: {Message}", e.Message);
        }
    }

    /// <param name="asked">raphael-cli was asked what the rotation was worked out for (even when it didn't say).</param>
    private RaphaelSolution? FromKept(RaphaelRequest request, out bool asked)
    {
        lock (keptLock)
        {
            asked = false;
            if (!KeptRotations().TryGetValue(request.CacheKey, out var k)) return null;
            k.Used = DateTime.UtcNow;
            asked = k.Asked;
            var solution = new RaphaelSolution(k.Actions, k.Final, k.Max, k.Initial, k.Sim);
            return solution.ReusableFor(request) ? solution : null;
        }
    }

    /// <summary>Where raphael-cli was found, or null.</summary>
    public static string? ExecutablePath()
    {
        var own = Path.Combine(Services.PluginInterface.AssemblyLocation.DirectoryName!, ExeName);
        if (File.Exists(own)) return own;
        try
        {
            // Dalamud keeps installed plugins in XIVLauncher\installedPlugins\<name>\<version>\
            // (plugin assemblies are loaded from memory, so their own Location is empty).
            var launcher = new DirectoryInfo(Services.PluginInterface.ConfigDirectory.FullName).Parent?.Parent;
            var gbrDir = launcher == null ? null : new DirectoryInfo(Path.Combine(launcher.FullName, "installedPlugins", "GatherBuddyReborn"));
            if (gbrDir is { Exists: true })
            {
                var loaded = Services.PluginInterface.InstalledPlugins.FirstOrDefault(p => p.InternalName == "GatherBuddyReborn")?.Version?.ToString();
                var candidates = gbrDir.GetDirectories()
                    .OrderByDescending(d => d.Name == loaded)
                    .ThenByDescending(d => d.LastWriteTimeUtc)
                    .Select(d => Path.Combine(d.FullName, ExeName));
                var theirs = candidates.FirstOrDefault(File.Exists);
                if (theirs != null) return theirs;
            }
        }
        catch (Exception e)
        {
            Services.Log.Debug("Looking for GatherBuddy Reborn's raphael-cli failed: {Message}", e.Message);
        }
        return null;
    }

    /// <summary>
    /// Cached per request for the session (failures too, so a broken recipe isn't retried every second); rotations
    /// found are kept on disk for later sessions.
    /// </summary>
    /// <param name="forCraft">The crafter waits for it: background work makes way.</param>
    public Task<RaphaelSolution> Solve(RaphaelRequest request, bool forCraft = false)
        => cache.GetOrAdd(request.CacheKey, key => FromKept(request, out var asked) is { } known
            ? Task.FromResult(asked || !Refreshable(request) || !refreshing.TryAdd(key, 0) ? known : Refresh(key, request, known))
            : Task.Run(async () =>
            {
                var solution = await Run(request, forCraft ? Lane.Craft : Lane.Normal).ConfigureAwait(false);
                Keep(key, solution);
                return solution;
            }));

    /// <summary>Kept rotations solved again this session (GetOrAdd can call its factory twice).</summary>
    private readonly ConcurrentDictionary<string, byte> refreshing = new();

    /// <summary>
    /// Worth solving again for the simulator's numbers: a rotation that wants quality, on a normal recipe as the sheet has it
    /// (not a fastest one, a Cosmic Exploration mission's with Stellar Steady Hand, or the game's adjusted numbers).
    /// </summary>
    private static bool Refreshable(RaphaelRequest r) => r.TargetQuality != 0 && r.SteadyHand == 0 && r.Live == null;

    /// <summary>
    /// A rotation kept from before raphael-cli was asked what it worked the rotation out for: used as it is, and solved again
    /// once in the background so the simulator (reacting to conditions, the HQ chance) gets those numbers.
    /// </summary>
    private RaphaelSolution Refresh(string key, RaphaelRequest request, RaphaelSolution known)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var solution = await Run(request, Lane.Background).ConfigureAwait(false);
                Keep(key, solution);
                cache[key] = Task.FromResult(solution);
            }
            catch (Exception e)
            {
                Services.Log.Debug("Solving a kept rotation again for recipe {Recipe} failed: {Message}", request.RecipeId, e.Message);
            }
        });
        return known;
    }

    private readonly ConcurrentDictionary<string, Task<HqEstimate?>> hqEstimates = new();

    /// <summary>
    /// A realistic HQ chance for a solved rotation (<see cref="HqChance"/>: about 2,000 crafts with random conditions, with
    /// the reactions to Good, Excellent and Poor steps or without), worked out in the background once per rotation. Null until
    /// it's ready, or when the simulator can't follow the rotation.
    /// </summary>
    public HqEstimate? HqEstimateFor(RaphaelRequest request, RaphaelSolution solution, bool react, bool enhancedGood)
    {
        if (!solution.Simulable) return null;
        var key = $"{request.CacheKey}|{enhancedGood}|{(react ? "react" : "plain")}|{solution.FinalQuality}|{string.Join(",", solution.Actions)}";
        var task = hqEstimates.GetOrAdd(key, _ => Task.Run(async () =>
        {
            await EstimateGate.WaitAsync().ConfigureAwait(false);
            try
            {
                await MakeWayForCraft().ConfigureAwait(false);
                return Estimate(solution, react, enhancedGood);
            }
            finally { EstimateGate.Release(); }
        }));
        return task.IsCompletedSuccessfully ? task.Result : null;
    }

    /// <summary>Waits while a crafter's solve waits for a solver slot.</summary>
    private static async Task MakeWayForCraft()
    {
        while (Volatile.Read(ref craftWaiting) > 0) await Task.Delay(250).ConfigureAwait(false);
    }

    private static HqEstimate? Estimate(RaphaelSolution solution, bool react, bool enhancedGood)
    {
        if (solution.Sim is not { } s || RaphaelSim.FromIds(solution.Actions) is not { } plan) return null;
        if (CraftWatch.For(s, solution.InitialQuality, solution.MaxQuality, solution.Actions, solution.FinalQuality, out var why) == null)
        {
            Services.Log.Debug("No HQ chance for this rotation: {Why}", why);
            return null;
        }
        return HqChance.Estimate(s with { EnhancedGood = enhancedGood }, solution.InitialQuality, solution.MaxQuality, plan, react);
    }

    /// <summary>The finished answer for a request, without starting one.</summary>
    public RaphaelSolution? Known(RaphaelRequest request)
        => cache.TryGetValue(request.CacheKey, out var t) ? t.IsCompletedSuccessfully ? t.Result : null : FromKept(request, out _);

    /// <summary>Drops a cached failure so the next solve tries again (the crafter does this before a real craft).</summary>
    public void ForgetFailure(RaphaelRequest request)
    {
        if (cache.TryGetValue(request.CacheKey, out var t) && (t.IsFaulted || t.IsCanceled)) cache.TryRemove(request.CacheKey, out _);
    }

    private static async Task<RaphaelSolution> Run(RaphaelRequest request, Lane lane)
    {
        if (lane == Lane.Background) await BackgroundGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (lane == Lane.Background) await MakeWayForCraft().ConfigureAwait(false);
            if (lane == Lane.Craft) Interlocked.Increment(ref craftWaiting);
            try { await Gate.WaitAsync().ConfigureAwait(false); }
            finally
            {
                if (lane == Lane.Craft) Interlocked.Decrement(ref craftWaiting);
            }
            try
            {
                // raphael-cli sometimes fails with an internal error for some option sets: try again with
                // fewer options (no specialist actions, then no Manipulation) before giving up.
                try { return await RunOne(request).ConfigureAwait(false); }
                catch (RaphaelInternalError) when (request.Specialist)
                {
                    request = request with { Specialist = false };
                }
                try { return await RunOne(request).ConfigureAwait(false); }
                catch (RaphaelInternalError) when (request.Manipulation)
                {
                    return await RunOne(request with { Manipulation = false }).ConfigureAwait(false);
                }
            }
            finally { Gate.Release(); }
        }
        finally
        {
            if (lane == Lane.Background) BackgroundGate.Release();
        }
    }

    /// <summary>raphael-cli failed for a reason other than "no solution" (it crashed or rejected the options).</summary>
    public sealed class RaphaelInternalError(string message) : Exception(message);

    private static async Task<RaphaelSolution> RunOne(RaphaelRequest request)
    {
        // One that waited for its turn while Provenance unloaded starts no process.
        unloading.Token.ThrowIfCancellationRequested();
        var exe = ExecutablePath() ?? throw new FileNotFoundException("raphael-cli.exe wasn't found next to Provenance.");
        var args = RaphaelCli.Arguments(request);
        Services.Log.Debug("Raphael: {Args}", args);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(unloading.Token);
        timeout.CancelAfter(Timeout);
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch { /* already gone */ }
            if (unloading.IsCancellationRequested) throw new OperationCanceledException("Provenance is unloading.");
            throw new TimeoutException("Raphael took longer than two minutes for this recipe.");
        }
        var output = await stdout.ConfigureAwait(false);
        var solution = RaphaelCli.ParseSolution(output);
        if (solution == null)
        {
            var error = (await stderr.ConfigureAwait(false)).Trim();
            // The useful line is "Failed to solve: <reason>"; the last line is only Rust's backtrace hint.
            var lines = error.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            var reason = lines.FirstOrDefault(l => l.Contains("Failed to solve", StringComparison.OrdinalIgnoreCase))
                         ?? lines.FirstOrDefault(l => !l.StartsWith("note:", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("thread ", StringComparison.OrdinalIgnoreCase))
                         ?? "";
            Services.Log.Warning("Raphael failed for {Args}: {Error}", args, error);
            if (reason.Contains("NoSolution", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Raphael found no rotation.");
            throw new RaphaelInternalError("Raphael couldn't plan this craft" + (reason.Length > 0 ? " (" + reason + ")" : "") + ".");
        }
        Services.Log.Information("Raphael solved recipe {Recipe} in {Steps} steps, quality {Quality} of {Max}", request.RecipeId, solution.Actions.Count, solution.FinalQuality, solution.MaxQuality);
        return solution;
    }
}
