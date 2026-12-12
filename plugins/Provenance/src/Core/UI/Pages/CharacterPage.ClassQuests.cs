using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.UI.Theme;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.UI.Pages;

internal sealed partial class CharacterPage
{
    private sealed record JournalReading(ulong Character, uint Job, GuildQuestProgress Progress, string Missing, bool HasItem);

    private static readonly uint[] GuildJobs = [.. ClassJobs.Crafters, .. ClassJobs.Gatherers];
    private List<DropdownItem>? guildJobItems;
    private uint guildJob = 8;
    private ulong guildCharacter;
    private bool journalUnavailable;
    private JournalReading? journal;
    private Task<JournalReading?>? pendingJournal;
    private DateTime nextJournal;

    private void DrawGuildQuests(CharacterProfile profile, GameCatalog catalog)
    {
        if (guildCharacter != profile.ContentId)
        {
            guildCharacter = profile.ContentId;
            guildJob = GuildQuestProgress.DefaultJob(profile.CheckedClassJob);
            journal = null;
            nextJournal = default;
        }
        SectionTitle(L("Crafting and gathering class quests"));
        if (Ui.DropdownField("##guildquestjob", SettingRows.JobName(guildJob), L("Choose a class"), Math.Min(ImGui.GetContentRegionAvail().X, 340 * Ui.S), job: guildJob))
            guildJobItems = GuildJobs.Select(j => new DropdownItem(SettingRows.JobName(j), Job: j)).ToList();
        var pick = Ui.DropdownList("##guildquestjob", guildJobItems, Array.IndexOf(GuildJobs, guildJob), L("Choose a class"));
        if (pick >= 0)
        {
            guildJob = GuildJobs[pick];
            nextJournal = default;
        }

        if (pendingJournal is { IsCompleted: true } read)
        {
            journal = read.IsCompletedSuccessfully ? read.Result : null;
            journalUnavailable = journal == null;
            if (read.IsFaulted) Services.Log.Debug(read.Exception, "Could not read the class quest journal");
            pendingJournal = null;
        }
        if (pendingJournal == null && DateTime.UtcNow >= nextJournal)
        {
            var job = guildJob;
            nextJournal = DateTime.UtcNow.AddSeconds(1);
            pendingJournal = Services.Framework.RunOnFrameworkThread(() => ReadJournal(profile.ContentId, job, catalog));
        }
        if (journal is not { } entry || entry.Character != profile.ContentId || entry.Job != guildJob)
        {
            Ui.Wrapped(journalUnavailable ? L("Log in and choose Check character to read your class quests.") : L("Waiting for the quest journal."), Palette.TextMuted);
            return;
        }
        if (entry.Progress.Quest is not { } quest)
        {
            Ui.Wrapped(L("You have completed this class quest line."), Palette.Accent);
            return;
        }
        using (Ui.F.Strong.Push()) Ui.Wrapped(quest.Name, Palette.Text);
        var next = entry.Progress.State switch
        {
            GuildQuestState.NeedsLevel => L($"Reach level {quest.Level} on this class."),
            GuildQuestState.NeedsQuest => L($"Complete {entry.Missing} first."),
            GuildQuestState.Available => L($"Speak to {quest.Giver} in {quest.Area}."),
            _ when quest.StarterItem != 0 => L($"Deliver one {catalog.ItemName(quest.StarterItem)} to {quest.Giver} in {quest.Area}."),
            _ => L("Follow the current objective in your in-game Journal."),
        };
        Ui.Wrapped(next, Palette.TextMuted);
        if (entry.Progress.State != GuildQuestState.Accepted || quest.StarterItem == 0 || entry.HasItem) return;
        var recipe = catalog.RecipesFor(quest.StarterItem).FirstOrDefault(r => r.Job.ClassJobId() == entry.Job);
        if (recipe != null && !Config.Order.Lines.Any(l => l.ItemId == quest.StarterItem && l.Quantity > 0)
            && Ui.LinkButton(L("Add to the order"), Palette.Accent, FontAwesomeIcon.Plus))
        {
            Config.Order.Add(quest.StarterItem, 1, recipe.RecipeId, false);
            Config.Save();
            Plans.Invalidate();
        }
    }

    private static JournalReading? ReadJournal(ulong owner, uint job, GameCatalog catalog)
    {
        if (owner == 0 || !Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId != owner
            || Services.Objects.LocalPlayer == null || catalog.GuildQuests.Read(job, GameState.JobLevel(job)) is not { } progress) return null;
        var missing = progress.MissingQuest == 0 ? "" : Services.Data.GetExcelSheet<Quest>().GetRowOrDefault(progress.MissingQuest)?.Name.ExtractText() ?? "";
        var hasItem = progress.Quest?.StarterItem is > 0 and var item && GameState.BagCount(item) > 0;
        return new(owner, job, progress, missing, hasItem);
    }
}
