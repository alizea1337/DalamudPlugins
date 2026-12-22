using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Data;

/// <summary>
/// The quests and achievements shops ask for: which of the ids in the shop sheets count (<see cref="KnownQuest"/>, any thread),
/// and what still closes a shop to the character being played (<see cref="Lock"/>, framework thread).
/// </summary>
internal static class ShopAccess
{
    /// <summary>
    /// The quest a shop sheet names, when whether it is done can be told; else 0, and the shop counts as open. Some rows hold
    /// ids that aren't quests, and the record of a repeatable quest isn't one of having done it once.
    /// </summary>
    public static uint KnownQuest(uint id)
        => Services.Data.GetExcelSheet<Quest>().GetRowOrDefault(id) is { IsRepeatable: false, Name.IsEmpty: false } ? id : 0;

    /// <summary>What still closes a shop to this character; null when it is open, and while no character is loaded.</summary>
    public static ShopLock? Lock(ShopGate gate)
        => gate.Lock(Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded, id => QuestManager.IsQuestComplete(id), Achieved);

    // The game has the achievements only once something asked for them. So ask, and count one as not earned until then.
    private static bool? Achieved(uint id)
    {
        if (!AchievementWatch.Readable) return null;
        if (AchievementWatch.Done(id) is { } done) return done;
        AchievementWatch.Need();
        return false;
    }

    /// <summary>What a closed shop asks for, for use in a sentence: "the quest "Inscrutable Tastes"".</summary>
    public static string Needs(ShopLock closed) => closed.Quest != 0
        ? closed.OrQuest == 0 ? L($"the quest \"{QuestName(closed.Quest)}\"") : L($"the quest \"{QuestName(closed.Quest)}\" or \"{QuestName(closed.OrQuest)}\"")
        : L($"the achievement \"{Services.Data.GetExcelSheet<Achievement>().GetRowOrDefault(closed.Achievement)?.Name.ExtractText()}\"");

    private static string? QuestName(uint id) => Services.Data.GetExcelSheet<Quest>().GetRowOrDefault(id)?.Name.ExtractText();
}
