using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;

namespace Provenance.Modules.Ocean.Game;

internal readonly record struct OceanMissionProgress(uint Id, int Count);

internal sealed record OceanVoyageResult(uint Points, uint Experience, ushort PurpleScrips, ushort OrangeScrips,
    IReadOnlyList<byte> Bonuses);

internal sealed record OceanDutySnapshot(uint RouteId, int StopIndex, uint SpotId, byte TimeOfDay, bool Fishing,
    bool Finished, bool Spectral, uint WeatherId, int SecondsLeft, uint Points,
    IReadOnlyList<OceanMissionProgress> Missions, OceanVoyageResult? Result);

/// <summary>Copies the local player's voyage data before returning to the run. No game pointer leaves this read.</summary>
// https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/Game/InstanceContent/InstanceContentOceanFishing.cs
internal static unsafe class OceanDuty
{
    internal static bool CharacterReady => Services.Framework.IsInFrameworkUpdateThread && Services.ClientState.IsLoggedIn
        && Services.PlayerState.IsLoaded && Services.Objects.LocalPlayer != null && !Services.Condition[ConditionFlag.LoggingOut]
        && !Services.Condition[ConditionFlag.BetweenAreas] && !Services.Condition[ConditionFlag.BetweenAreas51];

    public static OceanDutySnapshot? Read()
    {
        if (!CharacterReady) return null;
        var events = EventFramework.Instance();
        var ship = events == null ? null : events->GetInstanceContentOceanFishing();
        if (ship == null) return null;

        var route = Services.Data.GetExcelSheet<IKDRoute>().GetRowOrDefault(ship->CurrentRoute);
        var stop = ship->CurrentZone < 3 ? (int)ship->CurrentZone : -1;
        var spot = stop >= 0 ? route?.Spot[stop].RowId ?? 0 : 0;
        var timeOfDay = stop >= 0 ? route?.Time[stop].ValueNullable?.TimeOfDay ?? (byte)0 : (byte)0;
        var fishing = ship->Status == InstanceContentOceanFishing.OceanFishingStatus.Fishing && spot != 0;
        var finished = ship->Status == InstanceContentOceanFishing.OceanFishingStatus.Finished;
        var seconds = fishing ? ship->ContentTimeLeft - ship->TimeOffset : 0;
        var remaining = float.IsFinite(seconds) ? (int)Math.Clamp(seconds, 0f, ship->Duration) : 0;

        OceanVoyageResult? result = null;
        if (finished)
        {
            ref var personal = ref ship->IndividualResult;
            var resultAgent = AgentIKDResult.Instance();
            if (personal.TotalPoints > 0 || personal.ExperiencePoints > 0 || resultAgent != null && resultAgent->IsAddonShown())
                result = new(personal.TotalPoints, personal.ExperiencePoints, personal.Scrip1Amount, personal.Scrip2Amount,
                    personal.Bonuses.ToArray().Where(b => b != 0).ToArray());
        }
        // The log agent has the personal score during the voyage. The director's result includes the bonuses.
        var log = AgentIKDFishingLog.Instance();
        var points = result?.Points ?? (ship->CurrentRoute != 0 && log != null && log->RouteId == ship->CurrentRoute ? log->Points : 0);
        OceanMissionProgress[] missions = [new(ship->Mission1Type, ship->Mission1Progress),
            new(ship->Mission2Type, ship->Mission2Progress), new(ship->Mission3Type, ship->Mission3Progress)];
        return new(ship->CurrentRoute, stop, spot, timeOfDay, fishing, finished, ship->SpectralCurrentActive,
            ship->WeatherId, remaining, points, missions, result);
    }
}
