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
    /// <summary>One store per character for the plugin's life, so a voyage not saved yet and a cleared sailing outlast a relog.</summary>
    private readonly Dictionary<ulong, VoyageStore> stores = [];
    private VoyageStore? store;

    public VoyageJournal(CoreContext core)
        => watch = new VoyageWatch(id => core.Plans.Catalog?.Part<OceanCatalog>()?.Route(id));

    /// <summary>The character's voyages, oldest first; empty while nobody is logged in or the file isn't read yet.</summary>
    public IReadOnlyList<VoyageRecord> Records => store?.Records ?? [];

    /// <summary>What the card should warn about: the file couldn't be read, or a voyage couldn't be saved.</summary>
    public VoyageTrouble Trouble => store?.Trouble ?? VoyageTrouble.None;

    private static string PathFor(ulong id) => Path.Combine(Services.PluginInterface.ConfigDirectory.FullName, "ocean", $"{id}.jsonl");

    private static double Seconds => Environment.TickCount64 / 1000.0;

    /// <param name="provenance">Provenance's voyage run is under way.</param>
    public void Observe(bool provenance)
    {
        if (!Services.ClientState.IsLoggedIn)
        {
            if (character != 0) Drop();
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
            if (character != 0) Drop();
            character = who;
            if (!stores.TryGetValue(who, out store))
            {
                var path = PathFor(who);
                stores[who] = store = new VoyageStore(() => VoyageBook.Load(path), r => VoyageBook.Append(path, r), () => VoyageBook.Clear(path),
                    line => DebugLog.Write(OceanRun.Key, line));
            }
        }
        var seconds = Seconds;
        store!.Tick(seconds);

        var ship = OceanDuty.Read();
        var seen = ship == null ? null : new VoyageSighting(ship.RouteId, ship.StopIndex, ship.Fishing, ship.Finished, ship.Spectral,
            ship.SecondsLeft, ship.StopSeconds, ship.Missions.Where(m => m.Id != 0).Select(m => new VoyageMission(m.Id, m.Count)).ToArray(),
            ship.Result is { } r ? new VoyageOutcome(r.Source, r.Read, r.Bonuses, r.Caught, r.FishPoints) : null);
        if (watch.Observe(seen, false, GameState.InDuty, provenance, GameState.ServerTime(), seconds) is not { } record)
            return;
        DebugLog.Write(OceanRun.Key, $"voyage finished: route {record.Route}, points {record.Points?.ToString() ?? "unread"}, "
                                     + $"fish points {record.FishPoints?.ToString() ?? "unread"}, caught {record.Caught?.ToString() ?? "unread"}, "
                                     + $"currents {(record.Currents == null ? "unwatched" : string.Join("/", record.Currents))}, "
                                     + $"played {record.Played?.ToString() ?? "unknown"}");
        store.Add(record, seconds);
        store.Tick(seconds);
    }

    /// <summary>Leaves the character (logged out, or another logged in); its store, with anything not saved yet, stays for its return.</summary>
    private void Drop()
    {
        if (store is { Pending.Count: > 0 } left)
            DebugLog.Write(OceanRun.Key, $"{left.Pending.Count} voyage record(s) not saved yet, kept until the character is back");
        character = 0;
        store = null;
        watch.Forget();
    }

    /// <summary>Deletes the character's voyage records. A voyage still on screen isn't recorded again.</summary>
    public bool Clear() => store?.Clear() == true;
}
