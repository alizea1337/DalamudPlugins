using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using Provenance.Core.Logic.Character;

namespace Provenance.Core.Data;

/// <summary>The game's crafting and gathering guild quest lines, in journal order (genres 165–175, jobs 8–18).</summary>
internal sealed class GuildQuests
{
    private readonly Dictionary<uint, GuildQuest[]> quests;

    internal GuildQuests()
    {
        var names = Services.Data.GetExcelSheet<ENpcResident>();
        GuildQuest Read(Quest q)
        {
            var name = names.GetRowOrDefault(q.IssuerStart.RowId)?.Singular.ExtractText() ?? "";
            var place = q.IssuerLocation.ValueNullable?.Territory.ValueNullable?.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
            // The eight "My First..." crafter quests each ask for exactly one ordinary item in RITEM0.
            var starterItem = GuildQuestProgress.SingleDelivery(q.RowId, q.IssuerStart.RowId, q.TargetEnd.RowId)
                ? q.QuestParams.Where(p => p.ScriptInstruction.ExtractText() == "RITEM0").Select(p => p.ScriptArg).FirstOrDefault() : 0;
            return new(q.RowId, q.Name.ExtractText(), q.ClassJobLevel[0], q.PreviousQuest.Where(p => p.RowId != 0).Select(p => p.RowId).ToArray(),
                name, place, starterItem, q.ClassJobCategory0.RowId == 1);
        }
        quests = Services.Data.GetExcelSheet<Quest>().Where(q => GuildQuestProgress.JobForGenre(q.JournalGenre.RowId) != 0 && !q.Name.IsEmpty)
            .GroupBy(q => GuildQuestProgress.JobForGenre(q.JournalGenre.RowId)).ToDictionary(g => g.Key, g => g.OrderBy(q => q.SortKey).ThenBy(q => q.RowId).Select(Read).ToArray());
    }

    internal unsafe GuildQuestProgress? Read(uint job, int level)
    {
        if (QuestManager.Instance() == null || !quests.TryGetValue(job, out var line)) return null;
        return GuildQuestProgress.Read(line, level, id => QuestManager.Instance()->IsQuestAccepted(id), id => QuestManager.IsQuestComplete(id));
    }
}
