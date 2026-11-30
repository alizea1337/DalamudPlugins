using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Nav.Maps;

namespace Provenance.Core.Game.Nav;

internal sealed unsafe partial class NavProbe
{
    private (YardVisit Visit, uint World) previousScope, workingScope;
    private WardFingerprint? previousWard;
    private YardRecord[]? previousSample, workingSample;
    private Task<WardFingerprint>? wardWork;
    private CancellationTokenSource? wardCancel;

    /// <summary>The framework has copied the furniture and layout. Only collision files and plain records reach the worker.</summary>
    private void StartWardProbe(YardVisit visit, uint world, YardRecord[] records, ZoneLayout layout)
    {
        FinishWardProbe();
        if (wardWork != null) { Log("ward comparison still working; take the next snapshot once it has finished"); return; }
        workingScope = (visit, world);
        workingSample = WardProbe.Sample(records);
        if (previousScope == workingScope && previousSample != null)
            foreach (var (before, after) in WardProbe.Match(previousSample, records))
            {
                if (after is not { } value) { Log($"ward precision row {before.Id} no longer at {Show(before.Position)}"); continue; }
                Log($"ward precision row {before.Id}: previous {Raw(before)}, now {Raw(value)}, same grid {before.Grid == value.Grid}");
            }
        else
            foreach (var sample in workingSample) Log($"ward precision baseline row {sample.Id}: {Raw(sample)}");

        var data = Services.Data;
        var fixes = MapWatch.ReadFixes().For(layout.Territory);
        wardCancel = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = wardCancel.Token;
        wardWork = Task.Run(() =>
        {
            var scene = SceneAssembler.Build(layout, path => data.GetFile(path)?.Data, token, []);
            return WardProbe.Fingerprints(layout, scene, fixes, token);
        }, token);
    }

    private static string Raw(YardRecord item)
        => $"{Show(item.Position)} bits {Bits(item.Position.X)} {Bits(item.Position.Y)} {Bits(item.Position.Z)} yaw {Bits(item.Rotation)}";

    private void FinishWardProbe()
    {
        if (wardWork is not { IsCompleted: true } work) return;
        wardWork = null;
        wardCancel?.Dispose();
        wardCancel = null;
        if (!work.IsCompletedSuccessfully)
        {
            Log(work.IsCanceled ? "ward tile comparison stopped" : $"ward tile comparison failed ({work.Exception?.GetBaseException().GetType().Name})");
            return;
        }
        var fresh = work.Result;
        if (previousWard != null && previousScope == workingScope)
        {
            var changes = WardProbe.Diff(previousWard, fresh);
            Log($"ward base map {workingScope.Visit.Ward}/{workingScope.Visit.Division}: {changes.Count} changed of {fresh.Tiles.Count} tiles; " +
                $"exterior geometry changed on {changes.Count(c => c.Exterior)}, other geometry on {changes.Count(c => c.Other)}");
            foreach (var tile in changes)
                Log($"ward base tile {tile.Tile.X},{tile.Tile.Z}: exterior {tile.Exterior}, other {tile.Other}");
        }
        else Log($"ward base map baseline: {fresh.Tiles.Count} tiles. Take another probe in the same ward and division after re-entry.");
        previousWard = fresh;
        previousScope = workingScope;
        previousSample = workingSample;
    }

    public void Dispose()
    {
        wardCancel?.Cancel();
        wardCancel?.Dispose();
        // Observe faults even if the plugin unloads before the next framework tick.
        if (wardWork != null) _ = wardWork.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
    }
}
