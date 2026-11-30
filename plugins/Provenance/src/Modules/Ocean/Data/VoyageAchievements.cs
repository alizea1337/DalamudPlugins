using System.Collections.Generic;
using Lumina.Excel.Sheets;

namespace Provenance.Modules.Ocean.Data;

internal sealed record VoyageAchievement(string Name, string Requirement, string Reward, bool? Complete);

internal static class VoyageAchievements
{
    // Achievement sheet groups for the original grounds, Cieldalaes, wildlife, Ruby route and Thavnair.
    private static readonly (uint First, uint Last)[] Groups =
        [(2553, 2566), (2603, 2606), (2748, 2759), (2888, 2889), (3256, 3269), (3970, 3976)];

    public static IReadOnlyList<VoyageAchievement> Read()
    {
        var list = new List<VoyageAchievement>();
        var sheet = Services.Data.GetExcelSheet<Achievement>();
        var loaded = Services.ClientState.IsLoggedIn && Services.Unlocks.IsAchievementListLoaded;
        foreach (var group in Groups)
            for (var id = group.First; id <= group.Last; id++)
                if (sheet.GetRowOrDefault(id) is { } row)
                {
                    var reward = row.Item.RowId != 0 ? row.Item.Value.Name.ExtractText()
                        : row.Title.RowId != 0 ? row.Title.Value.Masculine.ExtractText() : "";
                    list.Add(new(row.Name.ExtractText(), row.Description.ExtractText(), reward,
                        loaded ? Services.Unlocks.IsAchievementComplete(row) : null));
                }
        return list;
    }
}
