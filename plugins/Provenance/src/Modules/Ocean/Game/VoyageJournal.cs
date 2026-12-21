using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Modules.Ocean.Logic;
using Provenance.Modules.Ocean.Run;

namespace Provenance.Modules.Ocean.Game;

/// <summary>
/// Keeps every finished voyage of the logged-in character, whether Provenance or the player fished it, in
/// <c>ocean/&lt;content id&gt;.jsonl</c> in the plugin's config folder (<see cref="VoyageBook"/>). Watches the ship every
/// frame through <see cref="VoyageWatch"/>. Framework thread only; the page reads <see cref="Records"/>, which is only
/// ever replaced, never changed.
/// </summary>
internal sealed class VoyageJournal
{
    private readonly VoyageWatch watch;
    private ulong character;

    public VoyageJournal(CoreContext core)
        => watch = new VoyageWatch(id => core.Plans.Catalog?.Part<OceanCatalog>()?.Route(id));

    /// <summary>The character's voyages, oldest first; empty while nobody is logged in.</summary>
    public IReadOnlyList<VoyageRecord> Records { get; private set; } = [];

    private static string PathFor(ulong id) => Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "ocean", $"{id}.jsonl");

    /// <param name="provenance">Provenance's voyage run is under way.</param>
    public void Observe(bool provenance)
    {
        if (!Services.ClientState.IsLoggedIn)
        {
            if (character != 0) { character = 0; Records = []; watch.Forget(); }
            return;
        }
        var loading = Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51]
            || !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null;
        // Between areas the voyage carries on: nothing to look at until the character has loaded.
        if (loading) return;
        var who = Services.PlayerState.ContentId;
        if (who == 0) return;
        if (who != character)
        {
            character = who;
            Records = VoyageBook.Load(PathFor(who));
            watch.Forget();
        }

        var ship = OceanDuty.Read();
        var seen = ship == null ? null : new VoyageSighting(ship.RouteId, ship.StopIndex, ship.Fishing, ship.Finished, ship.Spectral,
            ship.SecondsLeft, ship.StopSeconds, ship.Missions.Where(m => m.Id != 0).Select(m => new VoyageMission(m.Id, m.Count)).ToArray(),
            ship.Result is { } r ? new VoyageOutcome(r.Source, r.Read, r.Bonuses, r.Caught, r.FishPoints) : null);
        if (watch.Observe(seen, false, GameState.InDuty, provenance, GameState.ServerTime(), Environment.TickCount64 / 1000.0) is not { } record)
            return;
        var summary = $"route {record.Route}, points {record.Points?.ToString() ?? "unread"}, fish points {record.FishPoints?.ToString() ?? "unread"}, "
                      + $"caught {record.Caught?.ToString() ?? "unread"}, currents {(record.Currents == null ? "unwatched" : string.Join("/", record.Currents))}, "
                      + $"played {record.Played?.ToString() ?? "unknown"}";
        if (VoyageBook.Has(Records, record.At))
        {
            DebugLog.Write(OceanRun.Key, $"voyage already recorded for this sailing, not added again: {summary}");
            return;
        }
        if (!VoyageBook.Append(PathFor(character), record))
        {
            DebugLog.Write(OceanRun.Key, $"[!] couldn't save the voyage record: {summary}");
            return;
        }
        Records = [.. Records, record];
        DebugLog.Write(OceanRun.Key, $"voyage recorded: {summary}");
    }

    /// <summary>Deletes the character's voyage records. A voyage still on screen isn't recorded again.</summary>
    public bool Clear()
    {
        if (character == 0) return false;
        if (!VoyageBook.Clear(PathFor(character))) return false;
        Records = [];
        DebugLog.Write(OceanRun.Key, "voyage records cleared");
        return true;
    }
}
