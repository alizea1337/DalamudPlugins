using System;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;
using Provenance.Modules.GrandCompany.Logic;

namespace Provenance.Modules.GrandCompany.Game;

/// <summary>Reads the current company's daily requests from the open personnel officer window.</summary>
internal static unsafe class CompanyMissions
{
    private static readonly CompanyMissionBoard Board = new();

    public static void ForgetWindow() => Board.Closed();

    public static byte CurrentCompany
    {
        get
        {
            if (!Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded)
                return 0;
            var company = Services.PlayerState.GrandCompany.RowId;
            return company is >= 1 and <= 3 ? (byte)company : (byte)0;
        }
    }

    public static CompanyLevel Progress(uint job)
    {
        var level = GameState.JobLevel(job);
        var cap = GameState.CraftingAndGatheringLevelCap;
        var fullLevel = level > 0 && level < cap
            ? Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ParamGrow>().GetRowOrDefault((uint)level)?.ExpToNext ?? 0 : 0;
        return new(level, cap, fullLevel);
    }

    public static CompanyDay? Read()
    {
        if (!Services.Framework.IsInFrameworkUpdateThread) return null;
        var company = CurrentCompany;
        var addon = Services.GameGui.GetAddonByName<AtkUnitBase>("GrandCompanySupplyList");
        if (company == 0 || addon == null || !addon->IsVisible)
        {
            Board.Closed();
            return null;
        }
        if (!addon->IsReady) return Board.Unreadable();

        var agent = AgentGrandCompanySupply.Instance();
        if (agent == null || !agent->IsAgentActive() || agent->GetAddonId() != addon->Id || agent->SupplyProvisioningData == null ||
            agent->ItemArray == null || agent->NumItems < CompanyMissionBoard.Slots) return Board.Unreadable();
        var serverTime = Framework.GetServerTime();
        if (serverTime <= 0) return Board.Unreadable();

        // FFXIVClientStructs documents the fixed positions. Later entries belong to Expert Delivery.
        Span<CompanyMissionRow> rows = stackalloc CompanyMissionRow[CompanyMissionBoard.Slots];
        for (var i = 0; i < rows.Length; i++)
        {
            ref readonly var row = ref agent->ItemArray[i];
            var unlocked = row.ItemId != 0 && (uint)row.Position < CompanyMissionBoard.Slots &&
                           GameState.JobLevel((uint)(row.Position + 8)) > 0;
            // Newer FFXIVClientStructs marks NumRequested obsolete ("Type too big. Use NumRequestedShort for now."); the version this builds against
            // has no NumRequestedShort yet, so the warning is silenced until the dev hooks catch up everywhere.
#pragma warning disable CS0618
            rows[i] = new(row.Position, row.ItemId, row.NumRequested, row.IsTurnInAvailable, row.IsBonusReward,
                row.SealReward, row.ExpReward, unlocked);
#pragma warning restore CS0618
            if (!unlocked || !row.IsTurnInAvailable) continue;
            ref readonly var detail = ref (row.Position < 8
                ? ref agent->SupplyProvisioningData->SupplyData[row.Position]
                : ref agent->SupplyProvisioningData->ProvisioningData[row.Position - 8]);
            if (rows[i].NormalQualitySeals(detail.ItemId, detail.NumRequested, detail.SealReward) is not { } seals) return Board.Unreadable();
            rows[i] = rows[i] with { Seals = seals };
        }
        var framework = Framework.Instance();
        if (framework == null) return Board.Unreadable();
        return Board.ReadStable(company, DateTimeOffset.FromUnixTimeSeconds(serverTime), rows,
            Services.PlayerState.ContentId, addon->Id, framework->FrameCounter, Environment.TickCount64);
    }

    /// <summary>How many company seals this character can receive before reaching the current rank's limit.</summary>
    public static uint? SealRoom()
    {
        var company = CurrentCompany;
        if (company == 0) return null;
        var inventory = InventoryManager.Instance();
        if (inventory == null) return null;
        var cap = inventory->GetMaxCompanySeals(company);
        var held = inventory->GetCompanySeals(company);
        return cap > 0 && held <= cap ? cap - held : null;
    }
}
