using System.Collections.Generic;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.UI;

namespace Provenance.Modules.Ocean.Data;

internal static class VoyageAchievements
{
    // Achievement sheet groups for the original grounds, Cieldalaes, wildlife, Ruby route and Thavnair.
    private static readonly (uint First, uint Last)[] Groups =
        [(2553, 2566), (2603, 2606), (2748, 2759), (2888, 2889), (3256, 3269), (3970, 3976)];

    public static IReadOnlyList<AchievementEntry> Read()
    {
        var list = new List<AchievementEntry>();
        var sheet = Services.Data.GetExcelSheet<Achievement>();
        foreach (var group in Groups)
            for (var id = group.First; id <= group.Last; id++)
                if (sheet.GetRowOrDefault(id) is { } row)
                    list.Add(new(row.Name.ExtractText(), row.Description.ExtractText(), AchievementWatch.Done(id), row.Icon,
                        row.Title.ValueNullable?.Masculine.ExtractText() ?? "", row.Item.ValueNullable?.Name.ExtractText() ?? ""));
        return list;
    }
}
