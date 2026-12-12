using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Character;

internal sealed record GuildQuest(uint Id, string Name, int Level, uint[] Previous, string Giver, string Area,
    uint StarterItem, bool AnyClass = false);

internal enum GuildQuestState { Accepted, Available, NeedsLevel, NeedsQuest, Complete }

internal sealed record GuildQuestProgress(GuildQuestState State, GuildQuest? Quest = null, uint MissingQuest = 0)
{
    internal static uint DefaultJob(uint current) => ClassJobs.IsCrafter(current) || ClassJobs.IsGatherer(current) ? current : 8;

    internal static uint JobForGenre(uint genre) => genre is >= 165 and <= 175 ? genre - 157 : 0;

    // Each of these eight quests asks for one ordinary item, handed back to its giver.
    internal static bool SingleDelivery(uint quest, uint giver, uint recipient) => giver != 0 && giver == recipient &&
        quest is 65741 or 65745 or 65790 or 65810 or 65828 or 66071 or 66113 or 66146;

    internal static GuildQuestProgress Read(IReadOnlyList<GuildQuest> ordered, int level, Func<uint, bool> accepted, Func<uint, bool> done)
    {
        if (ordered.FirstOrDefault(q => accepted(q.Id)) is { } active) return new(GuildQuestState.Accepted, active);
        var next = ordered.FirstOrDefault(q => !done(q.Id));
        if (next == null) return new(GuildQuestState.Complete);
        if (!next.AnyClass && level < next.Level) return new(GuildQuestState.NeedsLevel, next);
        var missing = next.Previous.FirstOrDefault(id => !done(id));
        return missing != 0 ? new(GuildQuestState.NeedsQuest, next, missing) : new(GuildQuestState.Available, next);
    }
}
