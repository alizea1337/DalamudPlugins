using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Modules.Logbook.Data;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Run;

internal sealed class CraftingLog(CoreContext core) : ILogDiscipline
{
    public static CatalogPart GameData { get; } = CatalogPart.Of(CraftingCatalog.Read);
    public IReadOnlyList<LogEntry> Entries(GameCatalog catalog) => catalog.Part<CraftingBook>().Entries;

    public unsafe bool? Recorded(LogEntry entry)
    {
        if (!LogbookCharacter.Ready || !CraftingBook.HasCompletionMark(entry.Id) || QuestManager.Addresses.Instance.Value == 0
            || QuestManager.Instance() == null || QuestManager.MemberFunctionPointers.IsRecipeComplete == null) return null;
        return QuestManager.IsRecipeComplete(entry.Id);
    }

    private readonly Dictionary<uint, (int Level, bool Gear)> jobs = new();
    private DateTimeOffset jobRefresh;
    private ulong character;
    private string? failure;

    public LogOpportunity Inspect(LogEntry entry, DateTimeOffset now)
    {
        if (!Services.PlayerState.IsLoaded || core.Plans.Catalog?.Recipe(entry.Id) is not { } recipe)
            return new(Blocked: L("The character or recipe details are unavailable."));
        if (now >= jobRefresh || character != Services.PlayerState.ContentId)
        {
            character = Services.PlayerState.ContentId;
            jobs.Clear();
            jobRefresh = now.AddSeconds(3);
        }
        if (!jobs.TryGetValue(entry.JobId, out var job))
            jobs[entry.JobId] = job = (PlanService.JobLevel(entry.JobId), GameState.BestGearset(entry.JobId) >= 0);
        var abbr = ClassJobs.Abbreviation(entry.JobId);
        if (job.Level < entry.Level) return new(Blocked: L($"Needs {abbr} level {entry.Level}."));
        if (!job.Gear && GameState.CurrentJob != entry.JobId) return new(Blocked: L($"Save a gearset for {abbr}."));
        if (recipe.MasterBook != 0 && !PlanService.IsBookLearned(recipe.MasterBook))
            return new(Blocked: L($"Read {core.Plans.Catalog.MasterBookName(recipe.MasterBook)}."));
        // A ready recipe can be made without travelling for its materials.
        var missing = 0;
        foreach (var material in recipe.Ingredients)
            if (core.Plans.Owned.GetValueOrDefault(material.ItemId) < material.Amount) missing++;
        return new(TravelCost: missing);
    }

    public void StartSession(int startingGil) => core.RecipeProduction.StartSession();

    public void Begin(LogEntry entry, int startingGil)
    {
        failure = null;
        if (core.Plans.Catalog?.Recipe(entry.Id) is not { } recipe || recipe.ItemId != entry.ItemId || recipe.Job.ClassJobId() != entry.JobId)
        {
            failure = L("The selected recipe is unavailable.");
            return;
        }
        core.RecipeProduction.Begin(recipe);
    }

    public void Tick() => core.RecipeProduction.Tick();
    public bool OwnsOutput(LogOutputAction action, uint itemId)
        => action == LogOutputAction.Craft && core.RecipeProduction.OwnsSynthesis(itemId);
    public string Status => failure ?? core.RecipeProduction.Status;
    public bool Finished => failure != null || core.RecipeProduction.Finished;
    public string? Failure => failure ?? core.RecipeProduction.Failure;
    public bool NeedsReview => failure == null && core.RecipeProduction.NeedsReview;
    public bool PausedAfterHunt => core.RecipeProduction.PausedAfterHunt;
    public void ResumeHuntCheck() => core.RecipeProduction.ResumeHuntCheck();
    public void RequestStop() => core.RecipeProduction.RequestStop(resumeAfterHunt: true);
    public void Cancel() => core.RecipeProduction.Cancel();
}
