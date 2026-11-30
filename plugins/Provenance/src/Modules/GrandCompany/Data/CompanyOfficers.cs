using System.Collections.Generic;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Diagnostics;

namespace Provenance.Modules.GrandCompany.Data;

/// <summary>Game data shared by officer visits and the patch-day check.</summary>
internal sealed class CompanyOfficers : ISelfCheckPart
{
    internal const uint QualityQuestion = 102434;
    internal const uint SealLimitQuestion = 4605;

    public static Level? Location(byte company)
    {
        (uint npc, uint territory, uint row) = company switch
        {
            1 => (1002388u, 128u, 4058244u),
            2 => (1002394u, 132u, 3975025u),
            3 => (1002391u, 130u, 3643460u),
            _ => (0u, 0u, 0u),
        };
        if (row == 0 || Services.Data.GetExcelSheet<Level>().GetRowOrDefault(row) is not { } location) return null;
        return location.Object.RowId == npc && location.Territory.RowId == territory ? location : null;
    }

    public static string MenuText()
    {
        var sheet = Services.Data.Excel.GetSheet<RawRow>(Dalamud.Utility.ClientLanguageExtensions.ToLumina(Services.Data.Language),
            "custom/000/ComDefGrandCompanyOfficer_00073");
        return sheet.GetRowOrDefault(69)?.ReadStringColumn(1).ExtractText().Trim() ?? "";
    }

    public string Feature => "Grand Company";

    public IEnumerable<CheckItem> Check()
    {
        foreach (var item in GameChecks.AddonTexts(Feature, "delivery confirmations", "the hand-in stops at that question",
                     QualityQuestion, SealLimitQuestion))
            yield return item;
        yield return MenuText().Length > 0
            ? CheckItem.Ok(Feature, CheckKind.Data, "Supply and provisioning menu entry")
            : CheckItem.Broken(Feature, CheckKind.Data, "Supply and provisioning menu entry",
                "the officer's menu text is missing", "the expedition cannot open the mission list");
        for (byte company = 1; company <= 3; company++)
        {
            var officer = $"Personnel officer for company {company}";
            yield return Location(company) != null ? CheckItem.Ok(Feature, CheckKind.Data, officer)
                : CheckItem.Broken(Feature, CheckKind.Data, officer, "the officer's location changed", "the expedition cannot visit that company");
        }
    }
}
