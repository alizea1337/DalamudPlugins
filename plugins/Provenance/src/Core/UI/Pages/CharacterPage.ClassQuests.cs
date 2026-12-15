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
    private sealed record JournalReading(ulong Character, uint Job, GuildQuestProgress Progress, string Missing, bool HasItem, int Level, int Cap, IReadOnlyList<ExperienceActivity> Experience);

    private static readonly uint[] GuildJobs = [.. ClassJobs.Crafters, .. ClassJobs.Gatherers];
    private List<DropdownItem>? guildJobItems;
    private ulong guildCharacter;
    private bool journalUnavailable;
    private JournalReading? journal;
    private Task<JournalReading?>? pendingJournal;
    private DateTime nextJournal;

    private void DrawGuildQuests(CharacterProfile profile, GameCatalog catalog)
    {
        var goal = profile.LevelPlan;
        var guildJob = GuildJobs.Contains(goal.Job) ? goal.Job : GuildQuestProgress.DefaultJob(profile.CheckedClassJob);
        if (guildCharacter != profile.ContentId)
        {
            guildCharacter = profile.ContentId;
            journal = null;
            nextJournal = default;
        }
        SectionTitle(L("Crafting and gathering class quests"));
        if (Ui.DropdownField("##guildquestjob", SettingRows.JobName(guildJob), L("Choose a class"), Math.Min(ImGui.GetContentRegionAvail().X, 340 * Ui.S), job: guildJob))
            guildJobItems = GuildJobs.Select(j => new DropdownItem(SettingRows.JobName(j), Job: j)).ToList();
        var pick = Ui.DropdownList("##guildquestjob", guildJobItems, Array.IndexOf(GuildJobs, guildJob), L("Choose a class"));
        if (pick >= 0)
        {
            goal.Job = guildJob = GuildJobs[pick];
            Config.Save();
            nextJournal = default;
        }

        var enabled = goal.Target > 0;
        if (Ui.Checkbox(L("Plan a target level"), ref enabled))
        {
            goal.Job = guildJob;
            goal.Target = enabled ? ClassLevelPlan.LevelCap : 0;
            Config.Save();
            nextJournal = default;
        }
        if (enabled)
        {
            var target = Math.Clamp(goal.Target, 1, ClassLevelPlan.LevelCap);
            Ui.Text(L("Target level"));
            ImGui.SameLine();
            if (Ui.Stepper("##classquesttarget", ref target, 1, ClassLevelPlan.LevelCap, 150))
            {
                goal.Target = target;
                Config.Save();
                nextJournal = default;
            }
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
            var plannedTarget = goal.Target;
            nextJournal = DateTime.UtcNow.AddSeconds(1);
            pendingJournal = Services.Framework.RunOnFrameworkThread(() => ReadJournal(profile.ContentId, job, catalog, plannedTarget));
        }
        if (journal is not { } entry || entry.Character != profile.ContentId || entry.Job != guildJob)
        {
            Ui.Wrapped(journalUnavailable ? L("Log in and choose Check character to read your class quests.") : L("Waiting for the quest journal."), Palette.TextMuted);
            return;
        }
        if (enabled)
        {
            DrawLevelStep(goal, entry);
            if (!goal.ShowQuest(entry.Level, entry.Cap, entry.Progress.State)) return;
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

    private void DrawLevelStep(ClassLevelPlan goal, JournalReading entry)
    {
        Ui.Wrapped(L($"Level {entry.Level} of {goal.Target}"), Palette.Text);
        var step = goal.Next(entry.Level, entry.Progress.State, entry.Experience.Count > 0, entry.Cap);
        var next = step switch
        {
            LevelPlanStep.Done => L("Target level reached."),
            LevelPlanStep.Expansion => L($"Your expansions allow this class to reach level {entry.Cap}. A later expansion is needed for the target."),
            LevelPlanStep.UnlockClass => L("Unlock this class at its guild to start earning experience."),
            LevelPlanStep.GuildQuest => L("Complete the class quest below on this class for experience."),
            LevelPlanStep.Activity => "",
            _ when ClassJobs.IsCrafter(entry.Job) => L("Craft a recipe near your level in the Crafting Log for experience."),
            _ when entry.Job == 18 => L("Fish at a hole near your level in the Fishing Log for experience."),
            _ => L("Gather an item near your level in the Gathering Log for experience."),
        };
        if (step != LevelPlanStep.Activity)
        {
            Ui.Wrapped(next, step == LevelPlanStep.Done ? Palette.Accent : Palette.Text);
            return;
        }
        // Every source of experience for the class, one line each, the daily ones first.
        for (var i = 0; i < entry.Experience.Count; i++)
        {
            var activity = entry.Experience[i];
            ImGui.PushID(i);
            Ui.Wrapped(activity.Description, Palette.Text);
            if (Ui.LinkButton(activity.Page.Title, Palette.Accent, activity.Page.Icon)) Context.Main.Select(activity.Page);
            ImGui.PopID();
        }
    }

    private JournalReading? ReadJournal(ulong owner, uint job, GameCatalog catalog, int target)
    {
        if (owner == 0 || !Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId != owner
            || Services.Objects.LocalPlayer == null) return null;
        var level = GameState.JobLevel(job);
        if (catalog.GuildQuests.Read(job, level) is not { } progress) return null;
        var missing = progress.MissingQuest == 0 ? "" : Services.Data.GetExcelSheet<Quest>().GetRowOrDefault(progress.MissingQuest)?.Name.ExtractText() ?? "";
        var hasItem = progress.Quest?.StarterItem is > 0 and var item && GameState.BagCount(item) > 0;
        var cap = GameState.CraftingAndGatheringLevelCap;
        var experience = level < target && level < cap && level > 0 && progress.State is not (GuildQuestState.Available or GuildQuestState.Accepted)
            ? ExperienceOrder.DailyFirst(Context.ExperienceSources.Select(source => source.ForClass(job, level)).OfType<ExperienceActivity>(), a => a.Daily)
            : (IReadOnlyList<ExperienceActivity>)[];
        return new(owner, job, progress, missing, hasItem, level, cap, experience);
    }
}
