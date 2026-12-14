using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Provenance.Core.Game;
using Provenance.Modules.Guilds.Logic;

namespace Provenance.Modules.Guilds.Game;

/// <summary>What the guild unlock plan reads from the game: class levels, the best combat level, the cities' aetherytes. Framework thread.</summary>
internal static unsafe class GuildState
{
    /// <summary>The Aetheryte rows of the three city plazas, the Town rows of their names.</summary>
    private static (uint Aetheryte, uint Town) Of(GuildCity city) => city switch
    {
        GuildCity.Gridania => (2, 2),
        GuildCity.LimsaLominsa => (8, 1),
        _ => (9, 3),
    };

    public static bool Unlocked(uint job) => GameState.JobLevel(job) > 0;

    public static GuildUnlockInput Read()
    {
        var combat = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>()
            .Where(j => j.ClassJobCategory.RowId is 30 or 31).Select(j => GameState.JobLevel(j.RowId)).DefaultIfEmpty(0).Max();
        var ui = UIState.Instance();
        var towns = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Town>();
        return new GuildUnlockInput(GameState.JobLevel, combat, city => ui != null && ui->IsAetheryteUnlocked(Of(city).Aetheryte),
            city => towns.GetRowOrDefault(Of(city).Town)?.Name.ExtractText() is { Length: > 0 } name ? name : city.ToString());
    }
}
