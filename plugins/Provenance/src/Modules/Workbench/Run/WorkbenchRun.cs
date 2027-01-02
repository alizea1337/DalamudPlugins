using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Scrips;
using Provenance.Core.Workers;
using Provenance.Modules.Workbench.Data;
using Provenance.Modules.Workbench.Game;
using Provenance.Modules.Workbench.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Workbench.Run;

/// <summary>
/// The Crafter page's run: the open recipe crafted a number of times from what's in the bags, intermediate parts first,
/// with the core's crafter (job and gearset, repair, materia, food and medicine, a Raphael rotation, the synthesis).
/// Nothing is gathered, bought or fetched. Pause and stop land between crafts. Framework thread.
/// </summary>
internal sealed class WorkbenchRun : IActivity
{
    public const string Key = "workbench";

    /// <summary>How long a loading screen may last before the run gives up.</summary>
    private static readonly TimeSpan LoadingLimit = TimeSpan.FromMinutes(2);

    private readonly CoreContext core;
    private readonly Crafter crafter;
    private readonly RunLog log = new();
    private bool active;
    private ulong character;
    private DateTime started, loadingSince;
    private string? stopReason;
    /// <summary>The run crafts a Cosmic recipe: it ends when the mission does.</summary>
    private bool cosmicRun;
    /// <summary>The mission a Cosmic recipe's run was started in.</summary>
    private uint cosmicMission;
    private int? cosmicLimit;
    private bool stopProblem;

    public WorkbenchRun(CoreContext core)
    {
        this.core = core;
        crafter = new Crafter(core, Note) { MissionSecondsLeft = SecondsForRecipe };
    }

    // Workbench starts during a mission. Only its server deadline tells us how much time is left.
    // There is one recipe in this queue. The worker reserves time for its remaining copies.
    private double? SecondsForRecipe()
    {
        if (!cosmicRun || cosmicLimit is not { } limit || CraftingLog.Mission != cosmicMission) return null;
        if (limit == 0) return double.MaxValue;
        if (SteadyHandWatch.MissionEndTimestamp is not { } end) return null;
        var left = CosmicCraftActions.SecondsLeft(end,
            FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime(), limit);
        return left is { } seconds ? Math.Max(0, seconds - CosmicCraftActions.ReportMarginSeconds) : null;
    }

    // Mastery objectives can extend the game clock. Their bonuses only bound a plausible reading,
    // never add time to it. A missing row is different from a mission with no time limit.
    private static int? MissionLimit(uint mission)
    {
        if (mission == 0 || Services.Data.GetExcelSheet<Lumina.Excel.Sheets.WKSMissionUnit>().GetRowOrDefault(mission) is not { } row) return null;
        var limit = (int)row.MissionTime;
        if (limit == 0) return 0;
        foreach (var objective in row.MissionToDo)
            if (objective.RowId != 0 && objective.ValueNullable is { Unknown19: not 0 } stage)
                limit += Services.Data.GetExcelSheet<Lumina.Excel.Sheets.WKSMissionToDoRecover>().GetRowOrDefault(stage.Unknown19)?.Unknown0 ?? 0;
        return limit;
    }

    public string Name => Key;
    public string BusyMessage => L("The Crafter page is crafting; stop it first.");
    public bool Active => active;
    public bool Paused { get; private set; }
    public bool Pausing { get; private set; }

    /// <summary>A stop waits for the craft under way to finish.</summary>
    public bool Stopping => Active && stopReason != null;
    public bool Working => Active && !Paused;
    public bool Problem { get; private set; }
    public string Status { get; private set; } = "";
    public string? StatusLine => Active ? Status : null;

    /// <summary>The recipe this run crafts (the last run's once it ended); null before the first.</summary>
    public RecipeInfo? Target { get; private set; }

    /// <summary>Crafts of the recipe asked for.</summary>
    public int Wanted { get; private set; }

    /// <summary>Crafts of the recipe made so far (intermediate parts not counted).</summary>
    public int Done
    {
        get
        {
            if (Target is not { } target) return 0;
            var done = crafter.History.Where(h => h.Job.Recipe.RecipeId == target.RecipeId).Sum(h => h.Done);
            return done + (crafter.Current?.Recipe.RecipeId == target.RecipeId ? crafter.DoneThisRecipe : 0);
        }
    }

    /// <summary>The crafter, for the craft under way and what's still to come.</summary>
    public Crafter Crafter => crafter;

    public TimeSpan? Elapsed => Active ? DateTime.UtcNow - started : null;

    /// <summary>What the run did, oldest first (the last 50 lines).</summary>
    public IReadOnlyList<CompactLine> Lines => log.Lines;

    /// <summary>
    /// Starts crafting <paramref name="recipe"/> <paramref name="crafts"/> times (null: as many as the bags allow), from the
    /// bags as they are now. A reason when it can't.
    /// </summary>
    public string? Start(RecipeInfo? recipe, int? crafts, bool aimForHq)
    {
        if (Active) return BusyMessage;
        if (core.Activities.Blocker(this) is { } busy) return busy;
        if (OtherPlugins.StartBlocker(lookFirst: true) is { } conflict) return conflict;
        if (core.PlaceTest.Running) return L("Finish the trip on the Places page first.");
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer is not { } player) return L("Wait for your character to finish loading.");
        if (GameState.InDuty || player.IsDead) return L("Craft outside a duty, with your character ready to act.");
        if (core.Plans.Catalog is not { } catalog) return L("The game data is still loading.");
        if (recipe == null) return L("Open the recipe in the game's crafting log first.");
        if (Raphael.ExecutablePath() == null) return L("Provenance's crafting solver (raphael-cli.exe) is missing next to it. Reinstalling Provenance brings it back.");
        if (Services.Condition[ConditionFlag.ExecutingCraftingAction] || Interact.IsOpen("Synthesis")) return L("Finish your current synthesis first.");
        if (WorkbenchPreview.JobBlocker([recipe]) is { } job) return job;
        var min = core.Config.Security.MinFreeSlots;
        if (FullBags.SlotStop(Stock.FreeSlots(), min, false)) return L($"Only {min} inventory slots left: make some room first.");
        if (Stock.InBagsLessReserved(core.Config) is not { } bags) return L("Wait for your bags to finish loading.");
        if (catalog.Recipe(recipe.RecipeId) == null && catalog.CosmicRecipe(recipe.RecipeId) != null) return StartCosmic(recipe, crafts, catalog);
        var options = core.Plans.OptionsFor(catalog);
        var most = BagCrafts.Most(recipe, catalog, bags, options);
        var count = crafts ?? most;
        var plan = BagCrafts.For(recipe, Math.Max(1, count), catalog, bags, options);
        if (!plan.Fits)
        {
            if (most > 0) return most == 1 ? L("Your bags hold enough for only 1 craft.") : L($"Your bags hold enough for only {most} crafts.");
            var first = plan.Short[0];
            return first.Reason is { } why ? L($"{catalog.ItemName(first.ItemId)}: {why}.") : L($"Your bags lack {first.Missing}× {catalog.ItemName(first.ItemId)} for one craft.");
        }
        // The parts' jobs too: the planner only asks for their levels, the crafter needs a gearset for each.
        if (WorkbenchPreview.JobBlocker(plan.Plan.CraftSteps.Select(l => l.Recipe!)) is { } partJob) return partJob;

        var jobs = plan.Plan.CraftSteps.Select(l => new CraftJob(l.Recipe!, l.Crafts, aimForHq && l.Recipe!.CanHq, UseConsumables: core.Config.Workbench.UseConsumables)).ToList();
        Begin(recipe, plan.Crafts, jobs, $"HQ {aimForHq}");
        var name = catalog.ItemName(recipe.ItemId);
        var parts = jobs.Count - 1;
        Note(parts == 0 ? L($"Crafting {plan.Crafts}× {name} from your bags.")
            : parts == 1 ? L($"Crafting {plan.Crafts}× {name} from your bags, with 1 part made first.")
            : L($"Crafting {plan.Crafts}× {name} from your bags, with {parts} parts made first."));
        return null;
    }

    /// <summary>
    /// A recipe from the Cosmic crafting log: only while its mission is under way (the game opens it for nothing else),
    /// the recipe alone, from the bags and the Cosmopouch, through the mission's crafting log, always for full quality (a
    /// Cosmic craft scores by its quality, a collectable's collectability is a tenth of it). The mission lends its actions across all crafts.
    /// </summary>
    private string? StartCosmic(RecipeInfo recipe, int? crafts, GameCatalog catalog)
    {
        if (CraftingLog.CosmicBlocker(recipe.RecipeId) is { } mission)
        {
            DebugLog.Write(Key, $"cosmic recipe {recipe.RecipeId} not started: mission under way {CraftingLog.ActiveMission}, its recipes [{string.Join(",", CraftingLog.MissionRecipes(CraftingLog.ActiveMission))}]");
            return mission;
        }
        var most = CosmicLogCrafts.Most(recipe, GameState.BagCount);
        var count = crafts ?? most;
        if (count < 1 || most < count)
        {
            if (most > 0) return most == 1 ? L("Your bags hold enough for only 1 craft.") : L($"Your bags hold enough for only {most} crafts.");
            var first = CosmicLogCrafts.Short(recipe, 1, GameState.BagCount).FirstOrDefault();
            return first == null ? L("Your bags don't hold enough for one craft.") : L($"Your bags lack {first.Missing}× {catalog.ItemName(first.ItemId)} for one craft.");
        }
        var actions = CraftingLog.ActionsFor(CraftingLog.ActiveMission, recipe.RecipeId);
        Begin(recipe, count, [new CraftJob(recipe, count, true, null, Cosmic: true, UseConsumables: core.Config.Workbench.UseConsumables,
            SteadyHand: actions.SteadyHand, MaterialMiracle: actions.MaterialMiracle, ShareSteadyHand: true, UseLiveCharges: true)], $"cosmic, mission {CraftingLog.ActiveMission}, full quality");
        Note(L($"Crafting {count}× {catalog.ItemName(recipe.ItemId)} in the Cosmic crafting log, for full quality."));
        return null;
    }

    private void Begin(RecipeInfo recipe, int crafts, List<CraftJob> jobs, string how)
    {
        core.Plans.CheckCharacter();
        character = Services.PlayerState.ContentId;
        Target = recipe;
        Wanted = crafts;
        cosmicRun = jobs.Any(j => j.Cosmic);
        cosmicMission = cosmicRun ? CraftingLog.ActiveMission : 0;
        cosmicLimit = cosmicRun ? MissionLimit(cosmicMission) : null;
        active = true;
        Paused = Pausing = false;
        Problem = false;
        stopReason = null;
        started = DateTime.UtcNow;
        loadingSince = default;
        log.Clear();
        core.Config.LastLoop = Key;
        core.Config.Save();
        DebugLog.BeginSession(Key);
        DebugLog.Write(Key, $"recipe {recipe.RecipeId} (item {recipe.ItemId}), {crafts} crafts, {how}, jobs [{string.Join(", ", jobs.Select(j => $"{j.Recipe.RecipeId}x{j.Crafts}{(j.Hq ? " HQ" : "")}{(j.Cosmic ? " cosmic" : "")}"))}]");
        crafter.Begin(jobs);
        Status = L("Crafting");
    }

    public void Tick()
    {
        if (!Active) return;
        if (Paused)
        {
            // Nothing acts while paused, but a log-out or another character still ends the run.
            var who = Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
            if (!Services.ClientState.IsLoggedIn || who != 0 && who != character) Stop(L("The character changed or logged out."), true, true);
            return;
        }
        // The checks come first, so nothing acts in a duty, knocked out or on a loading screen (after a resume too).
        if (!Check(DateTime.UtcNow) || !Active) return;
        crafter.Tick();
        if (!Pausing && stopReason == null && crafter.Status.Length > 0) Status = crafter.Status;
        if (crafter.Finished) { Finished(); return; }
        if (crafter.IsPaused)
        {
            if (stopReason != null) { Finish(stopReason, stopProblem); return; }
            if (Pausing) { Pausing = false; Paused = true; Status = L("Paused"); Note(L("Paused.")); }
        }
    }

    /// <summary>
    /// The checks that stop the run: logged out, another character, a loading screen too long, a duty, a knock-out, full
    /// bags, the time limit. False while the crafter must hold still this frame (a loading screen, or the run ended).
    /// </summary>
    private bool Check(DateTime now)
    {
        var who = Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (!Services.ClientState.IsLoggedIn || Services.Condition[ConditionFlag.LoggingOut] || who != 0 && who != character)
        {
            Stop(L("The character changed or logged out."), true, true);
            return false;
        }
        var player = Services.Objects.LocalPlayer;
        if (who == 0 || player == null || Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51])
        {
            if (loadingSince == default) loadingSince = now;
            if (now - loadingSince > LoadingLimit) Stop(L("The area did not finish loading."), true, true);
            return false;
        }
        loadingSince = default;
        if (GameState.InDuty || player.IsDead)
        {
            Stop(L("Your character can no longer craft here."), true, true);
            return false;
        }
        // These two stop after the craft under way: the crafter goes on until it lands between crafts.
        var min = core.Config.Security.MinFreeSlots;
        if (stopReason == null && !crafter.ExtractingMateria && FullBags.SlotStop(Stock.FreeSlots(), min, false))
            Stop(L($"Only {min} inventory slots left."), true);
        // A Cosmic recipe opens only during its mission: once the mission is gone (or another one is under way), nothing
        // more of it can be crafted. A moment the planet's state can't be read is no change.
        if (stopReason == null && cosmicRun && CraftingLog.Mission is { } mission && mission != cosmicMission)
            Stop(mission == 0 ? L("The Cosmic mission ended, so its recipe can't be crafted any more.")
                : L("Another Cosmic mission is under way, so this recipe can't be crafted any more."), true);
        var minutes = core.Config.Security.MaxRunMinutes;
        if (stopReason == null && minutes > 0 && now - started > TimeSpan.FromMinutes(minutes))
            Stop(L($"The run reached its time limit of {minutes} minutes (Security tab)."), true);
        return true;
    }

    private void Finished()
    {
        var catalog = core.Plans.Catalog;
        foreach (var (job, _, skipped) in crafter.History.Where(h => h.Skipped != null))
            Note(L($"Not crafted: {catalog?.ItemName(job.Recipe.ItemId)} ({skipped})."), true);
        if (crafter.Failure is { } why) { Finish(why, true); return; }
        if (stopReason != null) { Finish(stopReason, stopProblem); return; }
        var done = Done;
        var name = Target is { } t && catalog != null ? catalog.ItemName(t.ItemId) : "";
        Finish(done == Wanted ? L($"Done: crafted {done}× {name}.") : L($"Crafted {done} of {Wanted}× {name}."), done < Wanted);
    }

    /// <summary>Pauses after the craft under way (at once between crafts).</summary>
    public void Pause()
    {
        if (!Active || Paused || Pausing || Stopping) return;
        Pausing = true;
        Status = L("Pausing after this craft");
        Note(L("Pause asked for; finishing the craft under way first."));
        crafter.RequestPause();
    }

    /// <summary>Paused from outside (the character didn't stand up): as the Pause button, with the reason in the log.</summary>
    public bool PauseFor(string reason)
    {
        if (!Working || Stopping) return false;
        Pause();
        Note(reason, true);
        return true;
    }

    public bool Pausable => !Stopping;

    /// <summary>Resumed from outside (another plugin over IPC): as the Resume button, with the reason in the log.</summary>
    public bool ResumeFor(string reason)
    {
        if (!Paused && !Pausing) return false;
        Resume();
        if (Paused || Pausing) return false;
        Note(reason);
        return true;
    }

    public void Resume()
    {
        // A stop on its way stays on its way: resuming would let the crafter carry on past it.
        if (!Active || !(Paused || Pausing) || Stopping) return;
        if (OtherPlugins.StartBlocker(lookFirst: true) is { } conflict) { Note(conflict, true); Services.Chat.PrintError("[Provenance] " + conflict); return; }
        Paused = Pausing = false;
        Note(L("Resumed."));
        crafter.Resume();
        Status = L("Crafting");
    }

    /// <summary>
    /// Stops: after the craft under way, so no materials are lost; at once with <paramref name="now"/> (the security
    /// checks), or when nothing is being crafted.
    /// </summary>
    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        reason ??= L("Stopped.");
        if (!now && !Paused && crafter.Started && !crafter.Finished && !crafter.IsPaused)
        {
            stopReason = reason;
            stopProblem = problem;
            Status = L("Stopping after this craft");
            crafter.RequestPause();
            return;
        }
        Finish(reason, problem);
    }

    private void Finish(string reason, bool problem)
    {
        crafter.Release("the Crafter page's run ended");
        active = false;
        Paused = Pausing = false;
        stopReason = null;
        Problem = problem;
        Status = problem ? L($"Stopped: {reason}") : reason;
        Note(reason, problem);
    }

    public void Note(string text) => Note(text, false);

    private void Note(string text, bool problem)
    {
        DebugLog.Write(Key, text);
        log.Add(text, problem);
    }

    public void Unload() => Stop(L("Provenance was unloaded."), true, true);
}
