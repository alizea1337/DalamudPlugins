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

/// <summary>
/// Local evidence from trips driven by Provenance: the learned stuck spots, the movement values measured on this PC
/// (<see cref="Measures"/>) and the riding and flying speeds per character and zone (<see cref="Speeds"/>). Only snapshots of
/// plain numbers go to map workers; the files are written off the framework thread.
/// </summary>
internal sealed class NavigationExperience
{
    private readonly string path = Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "learned_stuck.json");
    private readonly string measuresPath = Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "movement_values.json");
    private readonly string refusedPath = Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "refused_landings.json");
    private readonly string speedsPath = Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "movement_speeds.json");
    private readonly LearnedStuck store;
    private readonly Stopwatch saveClock = Stopwatch.StartNew();
    private readonly object saveSchedule = new();
    private TimeSpan nextSaveCheck = TimeSpan.FromSeconds(1);
    private Task<string?>? saving;
    private bool reportedSaveError;
    private bool unloading;
    public TripLearning Trips { get; }

    /// <summary>The movement values measured on this PC (per PC, not per character): trips and teleports add samples, plans read the time model.</summary>
    public MoveMeasures Measures { get; }

    /// <summary>The riding and flying speeds per character and zone, measured on trips: trips add their steady stretches, plans read them.</summary>
    public SpeedBook Speeds { get; }

    /// <summary>The landings the game refused the mount, kept between sessions: trips near them leave them out, and add to them.</summary>
    public RefusedLandings Refusals { get; }

    /// <summary>The logged-in character's content id (framework thread; 0: none), the speed book's key. Never logged.</summary>
    public static ulong Character => Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;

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
        Measures = MoveMeasures.Load(measuresPath, out var measuresWarning);
        if (measuresWarning != null) DebugLog.Write("nav", measuresWarning);
        Speeds = SpeedBook.Load(speedsPath, out var speedsWarning);
        if (speedsWarning != null) DebugLog.Write("nav", speedsWarning);
        Refusals = RefusedLandings.Load(refusedPath, version, Now, out var refusedWarning);
        if (refusedWarning != null) DebugLog.Write("nav", refusedWarning);
    }

    /// <summary>A sample taken outside a trip (a teleport's time): blended in at once and said in the debug log.</summary>
    public void Measured(MeasureSample sample)
        => DebugLog.Write("nav", $"measured {Measures.Record(new[] { sample })}");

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
            if (store.Dirty || Measures.Dirty || Speeds.Dirty || Refusals.Dirty) saving = Task.Run(Save);
        }
    }

    // A timed-out write may still be cleaning up its private file after unload. The worker only uses the stores.
    private string? Save()
    {
        string? warning = null;
        try { if (store.Dirty) store.TrySave(path, out warning); }
        catch (Exception e) { warning = L($"The learned stuck file could not be saved ({e.GetType().Name})."); }
        try
        {
            if (Measures.Dirty && !Measures.TrySave(measuresPath, out var measured)) warning ??= measured;
        }
        catch (Exception e) { warning ??= L($"The measured movement values file couldn't be saved ({e.GetType().Name})."); }
        try
        {
            if (Speeds.Dirty && !Speeds.TrySave(speedsPath, out var speeds)) warning ??= speeds;
        }
        catch (Exception e) { warning ??= L($"The riding and flying speeds file couldn't be saved ({e.GetType().Name})."); }
        try
        {
            if (Refusals.Dirty && !Refusals.TrySave(refusedPath, out var refused)) warning ??= refused;
        }
        catch (Exception e) { warning ??= L($"The refused landings file couldn't be saved ({e.GetType().Name})."); }
        return warning;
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
                if (left > TimeSpan.Zero && (store.Dirty || Measures.Dirty || Speeds.Dirty || Refusals.Dirty)) Task.Run(Save).Wait(left);
            }
            finally
            {
                store.Close();
                Measures.Close();
                Speeds.Close();
                Refusals.Close();
            }
        }
    }

    public void Write(ReportWriter report, NavMaps maps)
    {
        var territory = Services.ClientState.TerritoryType;
        var now = Now;
        var spots = store.For(territory, now);
        report.Section("Navigation observations");
        report.Line($"Territory {territory}, {spots.Length} learned stuck spots.");
        report.Line($"Measured movement values: {Measures.Line()}.");
        report.Line($"Riding and flying speeds here: {Speeds.Line(Character, territory)}.");
        var ids = maps.Territory == territory ? maps.AppliedFixIds : Array.Empty<string>();
        report.Line(ids.Count == 0 ? "No map corrections applied." : $"Applied map corrections {string.Join(", ", ids)}.");
        foreach (var s in spots)
            report.Line(FormattableString.Invariant($"({s.X:F1}, {s.Y:F1}, {s.Z:F1}) heading {s.Heading:F2}, {s.Cause}, tried {s.Tried}, count {s.Count}, first {s.First}, last {s.Last} ({Math.Max(0, now - s.Last) / 3600} h ago), link {s.Link}."));
    }
}
