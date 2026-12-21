using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel.Sheets;
using Provenance.Modules.Ocean.Logic;

namespace Provenance.Modules.Ocean.Game;

internal readonly record struct OceanMissionProgress(uint Id, int Count);

/// <summary>A result that passed <see cref="VoyageResultCheck"/> on this read; the run still waits for it to hold still.</summary>
/// <param name="Caught">Fish caught, unchecked: the result window's counts, or the player's row of the results table.</param>
/// <param name="FishPoints">The fish's own points before bonuses, unchecked (the result window only).</param>
internal sealed record OceanVoyageResult(VoyageResultSource Source, VoyageResultRead Read, IReadOnlyList<uint> Bonuses,
    int? Caught = null, uint? FishPoints = null)
{
    public uint Points => Read.Points;
    public uint Experience => Read.Experience;
    public int PurpleScrips => Read.PurpleScrips;
    public int OrangeScrips => Read.OrangeScrips;
}

/// <summary>Every raw value a finished voyage's result is chosen from, unchecked, for the debug log only.</summary>
internal readonly record struct OceanResultRaw(uint DirectorPoints, uint DirectorExperience, ushort DirectorScrip1, ushort DirectorScrip2,
    byte TableRows, byte OwnRow, ushort TablePoints, bool WindowShown, uint WindowScore, uint WindowTotal, uint WindowExperience,
    VoyageResultSource Source);

/// <param name="Status">The director's raw status (0 waiting, 1 switching zone, 2 fishing, 3 new zone, 4 finished), for the debug log.</param>
/// <param name="ClockLeft">The duty clock (ContentTimeLeft) behind <paramref name="SecondsLeft"/>, for the debug log.</param>
/// <param name="ClockOffset">The director's TimeOffset behind <paramref name="SecondsLeft"/>, for the debug log.</param>
/// <param name="StopSeconds">The director's length of a stop (Duration, 420), for the stop's own clock.</param>
/// <param name="ResultRaw">Once finished: every raw value the result was chosen from, unchecked, for the debug log.</param>
internal sealed record OceanDutySnapshot(uint RouteId, int StopIndex, uint SpotId, byte TimeOfDay, bool Fishing,
    bool Finished, bool Spectral, uint WeatherId, int SecondsLeft, uint Points,
    IReadOnlyList<OceanMissionProgress> Missions, OceanVoyageResult? Result,
    uint Status = 0, float ClockLeft = 0, uint ClockOffset = 0, uint StopSeconds = 0, OceanResultRaw? ResultRaw = null);

/// <summary>Copies the local player's voyage data before returning to the run. No game pointer leaves this read.</summary>
// https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/Game/InstanceContent/InstanceContentOceanFishing.cs
// https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/UI/Agent/AgentIKDResult.cs
// https://github.com/aers/FFXIVClientStructs/blob/main/FFXIVClientStructs/FFXIV/Client/UI/Agent/AgentIKDFishingLog.cs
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
        OceanResultRaw? raw = null;
        if (finished)
        {
            // IndividualResult is "only valid when Status is Finished" and is filled a moment after the status turns: its first
            // frames can hold anything (0.52.1 showed 805,909,363 points). The result window's agent, once shown, holds what the
            // player sees. Neither is used unless every value looks like a voyage reward (VoyageResultCheck).
            ref var personal = ref ship->IndividualResult;
            var director = new VoyageResultRead(personal.TotalPoints, personal.ExperiencePoints, personal.Scrip1Amount, personal.Scrip2Amount);
            var resultAgent = AgentIKDResult.Instance();
            var data = resultAgent != null && resultAgent->IsAddonShown() ? resultAgent->Data : null;
            VoyageResultRead? window = data == null ? null
                : new VoyageResultRead(data->TotalScore, data->ExpReward, data->WhiteScripReward, data->PurpleScripReward);
            var source = VoyageResultCheck.Choose(director, window,
                (ship->AllResultSize, ship->LocalIndexInAllResult, ship->LocalPlayerAllResult.TotalPoints));
            if (source == VoyageResultSource.Director)
                result = new(source, director, personal.Bonuses.ToArray().Where(b => b != 0).Select(b => (uint)b).ToArray(),
                    ship->LocalPlayerAllResult.CaughtFish);
            else if (source == VoyageResultSource.Window)
            {
                // The agent's scrip names date from an older expansion: the first is the older scrip (purple), the second the newest (orange).
                var bonuses = new List<uint>();
                for (var i = 0; i < Math.Min((int)data->ContentBonusCount, data->ContentBonus.Length); i++)
                    if (data->ContentBonus[i].IKDContentBonusId is var id and not 0) bonuses.Add(id);
                // Score is the fish's points before the bonuses TotalScore adds (unverified in game: the recorder drops it above the total).
                result = new(source, window!.Value, bonuses, (int)(data->AvarageCaught + data->LargeCaught), data->Score);
            }
            raw = new(personal.TotalPoints, personal.ExperiencePoints, personal.Scrip1Amount, personal.Scrip2Amount, ship->AllResultSize,
                ship->LocalIndexInAllResult, ship->LocalPlayerAllResult.TotalPoints, data != null, data == null ? 0 : data->Score,
                data == null ? 0 : data->TotalScore, data == null ? 0 : data->ExpReward, source);
        }
        // The log agent has the personal score during the voyage. The final result (with bonuses) is the run's to settle.
        var log = AgentIKDFishingLog.Instance();
        var points = ship->CurrentRoute != 0 && log != null && log->RouteId == ship->CurrentRoute
            ? VoyageResultCheck.LivePoints(log->Points) : 0;
        OceanMissionProgress[] missions = [new(ship->Mission1Type, ship->Mission1Progress),
            new(ship->Mission2Type, ship->Mission2Progress), new(ship->Mission3Type, ship->Mission3Progress)];
        return new(ship->CurrentRoute, stop, spot, timeOfDay, fishing, finished, ship->SpectralCurrentActive,
            ship->WeatherId, remaining, points, missions, result, (uint)ship->Status, ship->ContentTimeLeft, ship->TimeOffset, ship->Duration, raw);
    }
}
