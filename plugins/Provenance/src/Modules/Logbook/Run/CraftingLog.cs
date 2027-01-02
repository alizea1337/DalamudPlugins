using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Logbook.Data;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Run;

internal sealed class CraftingLog(CoreContext core) : ILogDiscipline, ILogBatchWorker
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
    public void Resumed() => core.RecipeProduction.StartingBags?.Forget();
    public IEnumerable<string> Describe() => core.RecipeProduction.Describe();

    public void Begin(LogEntry entry, int startingGil)
    {
        failure = null;
        unavailable.Clear();
        if (RecipeOf(entry) is not { } recipe)
        {
            failure = L("The selected recipe is unavailable.");
            return;
        }
        core.RecipeProduction.Begin(recipe, strictPlace: true);
    }

    private RecipeInfo? RecipeOf(LogEntry entry)
        => core.Plans.Catalog?.Recipe(entry.Id) is { } recipe && recipe.ItemId == entry.ItemId && recipe.Job.ClassJobId() == entry.JobId ? recipe : null;

    // ------------------------------------------------------------------ several entries together

    /// <summary>Entries of the batch whose recipe couldn't be found (the production never saw them).</summary>
    private readonly Dictionary<uint, string> unavailable = new();
    /// <summary>Whether the game puts the gear this run crafts in the Armoury Chest (<see cref="LogOutputLedger.GearGoesToArmoury"/>).</summary>
    public Func<bool>? GearGoesToArmoury { get; set; }
    private RecipeStock? stock;
    private LogBatchLimits? tightBags;
    private PlannerOptions? probeOptions;
    /// <summary>The zones of the gathering points each probed entry's materials come from (fishing holes left out).</summary>
    private readonly Dictionary<uint, IReadOnlyCollection<uint>> zonesOf = new();

    public string? RefreshStock()
    {
        zonesOf.Clear();
        if (core.Plans.Catalog is not { } catalog) return L("The selected recipe is unavailable.");
        stock = Stock.ForRecipes(core.Config, core.RecipeProduction.StartingBags);
        if (stock == null) return L("Wait for your bags to finish loading.");
        tightBags = Limits() is { Tight: true } limits ? limits : null;
        probeOptions = core.Plans.OptionsForOwnRun(catalog);
        return null;
    }

    /// <summary>What the run couldn't get for this entry (<see cref="LogNeedStock.Of"/>); null when the entry can't be worked on yet anyway.</summary>
    public IReadOnlyList<LogNeed>? CannotGet(LogEntry entry, PlannerOptions options, LogNeedStock held)
    {
        if (core.Plans.Catalog is not { } catalog || RecipeOf(entry) is not { } recipe || Inspect(entry, DateTimeOffset.UtcNow).Blocked != null) return null;
        return held.Of(recipe.RecipeId, stock => Planner.CraftOnce(recipe, catalog, stock, options), L("get this material first"));
    }

    public LogBatchFacts Probe(LogEntry entry) => ProbeTogether([entry]);

    public LogBatchFacts ProbeTogether(IReadOnlyList<LogEntry> entries)
    {
        if (stock == null || probeOptions == null || core.Plans.Catalog is not { } catalog)
            return LogBatchFacts.BlockedBy(L("The selected recipe is unavailable."));
        var recipes = new List<RecipeInfo>(entries.Count);
        foreach (var entry in entries)
        {
            if (RecipeOf(entry) is not { } recipe) return LogBatchFacts.BlockedBy(L("The selected recipe is unavailable."));
            recipes.Add(recipe);
        }
        var plan = Planner.CraftEachOnce(recipes, catalog, stock.Available, probeOptions);
        if (plan.Missing.FirstOrDefault() is { } missing)
            return LogBatchFacts.BlockedBy($"{catalog.ItemName(missing.ItemId)}: {missing.ManualReason ?? L("get this material first")}.");
        var obtain = new HashSet<uint>();
        var timed = new HashSet<uint>();
        var nodes = new List<(uint Item, uint Point)>();
        var zones = new HashSet<uint>();
        foreach (var line in plan.Lines.Where(l => l.Remaining > 0 && l.Supply != Supply.Craft))
        {
            obtain.Add(line.ItemId);
            if (line.Supply is Supply.Gather or Supply.GatherTimed)
                foreach (var point in catalog.GatherPoints(line.ItemId))
                {
                    if (point.PointId == 0 || point.Timed != (line.Supply == Supply.GatherTimed)) continue;
                    nodes.Add((line.ItemId, point.PointId));
                    zones.Add(point.TerritoryId);
                }
            if (line.Supply == Supply.GatherTimed || line.Supply == Supply.Fish && catalog.TimedFish(line.ItemId)) timed.Add(line.ItemId);
        }
        // Finished gear needs no bag slot while its part of the Armoury Chest has room. Where it goes is known from the first piece on.
        var toArmoury = GearGoesToArmoury?.Invoke() == true;
        var newStacks = stock.NewStacks(plan, id => Stock.ArmouryRoom(id) is var (part, free) ? (part, toArmoury ? free : 0) : null);
        if (entries.Count == 1) zonesOf[entries[0].Id] = zones;
        // A chain of intermediate crafts can spend slots before it frees any. Only promise the single direct output.
        var scrips = plan.Lines.Any(l => l.WillBuy);
        var space = tightBags is { } bags && entries.Count == 1 && stock.DirectCraft(plan, scrips) is { } direct
            && direct.RecipeId == entries[0].Id ? stock.SpaceGain(direct, Stock.Space(bags.FreeSlots, bags.Reserve)) : 0;
        return new LogBatchFacts(null, obtain, timed, newStacks, plan.VendorGil)
        {
            SpaceGain = space,
            Nodes = nodes,
            Scrips = scrips,
            FromRetainers = plan.Lines.Any(l => stock.ToWithdraw(l) > 0),
        };
    }

    public void Begin(IReadOnlyList<LogEntry> entries, int startingGil, bool handBack, SpaceCraft? space = null)
    {
        failure = null;
        unavailable.Clear();
        var recipes = new List<RecipeInfo>();
        foreach (var entry in entries)
            if (RecipeOf(entry) is { } recipe) recipes.Add(recipe);
            else unavailable[entry.Id] = L("The selected recipe is unavailable.");
        if (recipes.Count == 0)
        {
            failure = L("The selected recipe is unavailable.");
            return;
        }
        core.RecipeProduction.Begin(recipes, handBack, strictPlace: true, space);
    }

    // A log entry's id is its recipe's id, so the production's recipe ids are entry ids.
    public IReadOnlyDictionary<uint, string> LeftOut => unavailable.Count == 0 ? core.RecipeProduction.LeftOut
        : core.RecipeProduction.LeftOut.Concat(unavailable).GroupBy(kv => kv.Key).ToDictionary(g => g.Key, g => g.First().Value);
    public IReadOnlyCollection<uint> FailedFor => failure == null ? core.RecipeProduction.FailedFor : [];
    public IReadOnlyCollection<uint> FailedItems => failure == null ? core.RecipeProduction.FailedItems : [];
    public IReadOnlyCollection<uint> TryAgain => failure == null ? core.RecipeProduction.TryAgain : [];
    public IReadOnlyCollection<uint> Made => failure == null ? core.RecipeProduction.Made : [];
    public int Held(uint item) => GameState.BagCount(item);
    public IReadOnlyCollection<uint> ShortAfterCraft => failure == null ? core.RecipeProduction.ShortAfterCraft : [];
    public WindowHandBack? WindowHandBack => failure == null ? core.RecipeProduction.WindowHandBack : null;
    public int Progress => core.RecipeProduction.ScripSteps;
    public uint Crafting => failure == null ? core.RecipeProduction.CraftingRecipeId : 0;
    public LogBatchLimits Limits() => new(Stock.FreeSlots(), core.Config.Security.MinFreeSlots, core.RecipeProduction.GilLeft);
    public Func<LogEntry, IReadOnlyCollection<uint>>? Zones => entry => zonesOf.GetValueOrDefault(entry.Id) ?? [];

    public void Tick() => core.RecipeProduction.Tick();
    public bool OwnsOutput(LogOutputAction action, uint itemId) => action switch
    {
        LogOutputAction.Craft => core.RecipeProduction.OwnsSynthesis(itemId),
        LogOutputAction.Gather => core.RecipeProduction.OwnsGather(itemId),
        LogOutputAction.Rod => core.RecipeProduction.OwnsCatch(FishingGear.Rod),
        LogOutputAction.Spear => core.RecipeProduction.OwnsCatch(FishingGear.Spear),
        LogOutputAction.Buy => core.RecipeProduction.OwnsPurchase(itemId),
        _ => false,
    };
    public (uint Item, int Amount)? TakePurchase() => core.RecipeProduction.TakePurchase();
    public string Status => failure ?? core.RecipeProduction.Status;
    public bool Finished => failure != null || core.RecipeProduction.Finished;
    public string? Failure => failure ?? core.RecipeProduction.Failure;
    public bool NeedsReview => failure == null && core.RecipeProduction.NeedsReview;
    public bool PausedAfterHunt => core.RecipeProduction.PausedAfterHunt;
    public void ResumeHuntCheck() => core.RecipeProduction.ResumeHuntCheck();
    public void RequestStop() => core.RecipeProduction.RequestStop(resumeAfterHunt: true);
    public void RequestHandoff() => core.RecipeProduction.RequestStop(resumeAfterHunt: true, closeCraftingLog: true);
    public void Cancel() => core.RecipeProduction.Cancel();
}
