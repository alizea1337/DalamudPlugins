using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Gathering;
using Provenance.Core.Logic.Timing;

namespace Provenance.Core.Game;

/// <summary>
/// The last few gather spots found empty, with what the game showed at that moment, for the bug report
/// (<see cref="EmptySpotLog"/>). Written on the framework thread by the gatherer, read by the report on it too.
/// </summary>
internal static class EmptySpotEvidence
{
    public static readonly EmptySpotLog Log = new();

    /// <summary>Notes a spot called empty. Never throws: the evidence must not stop a run.</summary>
    public static unsafe void Record(EmptyHow how, GatherPoint node, uint itemId, Vector3 spot, IReadOnlyList<Vector3> knownSpots)
    {
        try
        {
            var me = Services.Objects.LocalPlayer;
            if (me == null) return;
            var now = DateTimeOffset.UtcNow;
            var nearby = Services.Objects.Where(o => o.ObjectKind == ObjectKind.GatheringPoint)
                .Select(o => new NearbyNode(o.BaseId, Vector3.Distance(o.Position, me.Position), o.IsTargetable))
                .OrderBy(n => n.Distance).Take(EmptySpotLog.MaxNearby).ToList();
            var weather = WeatherManager.Instance();
            var job = GameState.CurrentJob;
            Log.Add(new EmptySpotEvent(how, Services.ClientState.TerritoryType, itemId, node.BaseId, me.Position, spot, knownSpots, nearby,
                Eorzea.Hour(now), weather == null ? 0u : weather->GetCurrentWeather(),
                node.Timed ? (Eorzea.IsUp(node.Mask, now), AirCheck.WindowAge(node.Mask, now)) : null,
                ClassJobs.Abbreviation(job), GameState.JobLevel(job)));
        }
        catch (Exception e) { DebugLog.Write("gather", "empty-spot evidence not recorded: " + e.GetType().Name); }
    }
}
