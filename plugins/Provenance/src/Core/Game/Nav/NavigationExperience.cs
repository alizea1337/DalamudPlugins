using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Nav.Ground;
using Provenance.Core.Logic.Nav.Maps;
using Provenance.Core.Logic.Nav.Move;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game.Nav;

/// <summary>Local evidence from trips driven by Provenance. Only snapshots of plain numbers go to map workers.</summary>
internal sealed class NavigationExperience
{
    private readonly string path = Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "learned_stuck.json");
    private readonly LearnedStuck store;
    private readonly Stopwatch saveClock = Stopwatch.StartNew();
    private readonly object saveSchedule = new();
    private TimeSpan nextSaveCheck = TimeSpan.FromSeconds(1);
    private Task<string?>? saving;
    private bool reportedSaveError;
    private bool unloading;
    public TripLearning Trips { get; }

    public NavigationExperience()
    {
        var version = "";
        try
        {
            if (Services.Data.GameData.DataPath.Parent is { } game)
                version = File.ReadAllText(Path.Combine(game.FullName, "ffxivgame.ver")).Trim();
        }
        catch (Exception e) { DebugLog.Write("map", $"couldn't read the game version ({e.GetType().Name})"); }
        store = LearnedStuck.Load(path, version, Now, out var warning);
        Trips = new TripLearning(store, () => Now);
        if (warning != null) DebugLog.Write("map", warning);
    }

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public StuckRouteCosts? Costs(uint territory)
    {
        var now = Now;
        var spots = store.For(territory, now);
        return spots.Length == 0 ? null : new StuckRouteCosts(spots, now);
    }

    public void Tick()
    {
        lock (saveSchedule)
        {
            var now = saveClock.Elapsed;
            if (unloading || now < nextSaveCheck) return;
            nextSaveCheck = now + TimeSpan.FromSeconds(1);
            if (saving is { IsCompleted: false }) return;
            if (saving != null)
            {
                var warning = saving.GetAwaiter().GetResult();
                saving = null;
                if (warning != null)
                {
                    if (!reportedSaveError) DebugLog.Write("map", warning);
                    reportedSaveError = true;
                    nextSaveCheck = now + TimeSpan.FromSeconds(30);
                    return;
                }
                reportedSaveError = false;
            }
            if (store.Dirty) saving = Task.Run(Save);
        }
    }

    // A timed-out write may still be cleaning up its private file after unload. The worker only uses the store.
    private string? Save()
    {
        try { store.TrySave(path, out var warning); return warning; }
        catch (Exception e) { return L($"The learned stuck file could not be saved ({e.GetType().Name})."); }
    }

    public void Flush()
    {
        lock (saveSchedule)
        {
            if (unloading) return;
            unloading = true;
            var until = saveClock.Elapsed + TimeSpan.FromSeconds(1);
            try
            {
                if (saving is { IsCompleted: false } pending && !pending.Wait(TimeSpan.FromSeconds(1))) return;
                var left = until - saveClock.Elapsed;
                if (left > TimeSpan.Zero && store.Dirty) Task.Run(Save).Wait(left);
            }
            finally { store.Close(); }
        }
    }

    public void Write(ReportWriter report, NavMaps maps)
    {
        var territory = Services.ClientState.TerritoryType;
        var now = Now;
        var spots = store.For(territory, now);
        report.Section("Navigation observations");
        report.Line($"Territory {territory}, {spots.Length} learned stuck spots.");
        var ids = maps.Territory == territory ? maps.AppliedFixIds : Array.Empty<string>();
        report.Line(ids.Count == 0 ? "No map corrections applied." : $"Applied map corrections {string.Join(", ", ids)}.");
        foreach (var s in spots)
            report.Line(FormattableString.Invariant($"({s.X:F1}, {s.Y:F1}, {s.Z:F1}) heading {s.Heading:F2}, {s.Cause}, tried {s.Tried}, count {s.Count}, first {s.First}, last {s.Last} ({Math.Max(0, now - s.Last) / 3600} h ago), link {s.Link}."));
    }
}
