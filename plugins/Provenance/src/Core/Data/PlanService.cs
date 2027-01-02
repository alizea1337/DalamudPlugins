using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Estimating;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Data;

/// <summary>
/// What a run faces fishing one item, as of <see cref="At"/>: whether this character can at all
/// (<see cref="Blocker"/>), the spots it would fish at, and when the fish can be caught there.
/// </summary>
/// <param name="Blocker">Why this character can't fish it (level, reach, actions, no bait known), or null.</param>
/// <param name="Spots">
/// The spots a run can use, lowest level first; when there are none, the open-world spots the fish lives at
/// (so its window can still be shown).
/// </param>
/// <param name="Times">
/// When it can be caught from <see cref="At"/> on, over those spots (<see cref="FishSchedule.Times"/>): its own window
/// narrowed by its mooch chain's, and the windows of the fish caught first for Fisher's Intuition there.
/// </param>
internal sealed record FishOutlook(FishInfo Fish, string? Blocker, IReadOnlyList<FishingSpotInfo> Spots, CatchTimes Times, DateTimeOffset At)
{
    /// <summary>When it can be caught, over those spots: null when it bites any time, empty when not within the forecast.</summary>
    public IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)>? Windows => Times.Windows;

    /// <summary>It only bites at some hours or in some weather: its own, or those of a link of its mooch chain.</summary>
    public bool Restricted => Times.Restricted;

    /// <summary>Time until it can be caught: zero when it bites now (or any time), null when not within the forecast.</summary>
    public TimeSpan? OpensIn(DateTimeOffset now) => FishSchedule.OpensIn(Windows, now);

    /// <summary>Time left in the window it bites in now: zero when closed, <see cref="TimeSpan.MaxValue"/> for fish that always bite.</summary>
    public TimeSpan OpenFor(DateTimeOffset now) => FishSchedule.OpenFor(Windows, now);
}

/// <summary>When a fish bites, in words (<see cref="PlanService.Rule"/>), and what that rule keeps to.</summary>
/// <param name="Text">"18:00–06:00 ET in Fog or Rain after Clear Skies"; "" for a fish that bites any time.</param>
/// <param name="Hours">It keeps Eorzea hours.</param>
/// <param name="Weather">It keeps a weather (the one now, or the one before).</param>
/// <param name="From">The links of the mooch chain whose hours or weather it names, the fish having none of its own.</param>
internal sealed record BiteRuleText(string Text, bool Hours, bool Weather, IReadOnlyList<FishInfo> From);

/// <summary>
/// Owns the catalog (built in the background at load), the owned-item snapshot and the current plan.
/// The plan is rebuilt when the order, the settings or the bags change. Fish in the plan come with their
/// bait (<see cref="BaitPerCatch"/>) and an <see cref="Outlook"/>: where this character can fish them and when they bite.
/// </summary>
internal sealed class PlanService : IDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly Func<Configuration> config;
    private readonly Raphael raphael;
    private DateTime nextEstimate = DateTime.MinValue;
    private readonly Task<GameCatalog> loading;
    private readonly PlanService? stockSource;
    private readonly Logic.Orders.Order? temporaryOrder;
    /// <summary>The recipes this production plan crafts once each (one, or a batch of crafting-log entries).</summary>
    private IReadOnlyList<RecipeInfo>? exactRecipes;
    public RecipeStock? LogStock { get; private set; }
    // Both the log recipes and the collectables that fund them spend this batch's materials.
    private IReadOnlyDictionary<uint, int> RecipeMaterials => LogStock?.Available ?? owned;
    private int exactQuality;
    private Dictionary<uint, int> owned = new();
    /// <summary>The high-quality part of <see cref="owned"/> (bags and saddlebag).</summary>
    private Dictionary<uint, int> ownedHq = new();
    private Dictionary<uint, int> stashed = new();
    private bool stockAvailable;
    /// <summary>The last complete counts remain visible while loading. Never dispatch a purchase from them.</summary>
    public bool StockReady => LogStock != null || !Services.ClientState.IsLoggedIn || (stockSource ?? this).stockAvailable;

    // Null outside a run. Even a run that began with zero pages must notice the first pair
    // before comparing gains or dispatching work against the previous plan.
    private int? requiredPages;
    public void TrackSaddlebag(RunStock? start)
    {
        var pages = BagPage.RequiredPages(start?.Saddlebag, start?.PremiumSaddlebag);
        if (pages > requiredPages)
        {
            // The last poll covered fewer pages. Rebuild before another worker can act on its quantities.
            stockAvailable = false;
            nextStockCheck = DateTime.MinValue;
            dirty = true;
        }
        requiredPages = pages;
    }

    public bool CanDispatch() => StockReady && Stock.ReadyForDispatch(LogStock == null && config().Stock.Saddlebag, requiredPages);

    /// <summary>What the player can do about it when <see cref="CanDispatch"/> says no. Reads the bags: on the framework thread only.</summary>
    public string DispatchProblem() => BagsProblem(MissesSaddlebag());

    /// <summary>The same for <see cref="StockReady"/>, as the last stock check found it, so that a page can show it.</summary>
    public string StockProblem => BagsProblem((stockSource ?? this).saddlebagMissing);

    private volatile bool saddlebagMissing;
    private bool MissesSaddlebag() => !GameState.AreaLoads.Loading
        && Stock.MissesSaddlebag(LogStock == null && config().Stock.Saddlebag, requiredPages ?? stockSource?.requiredPages);

    private static string BagsProblem(bool saddlebag) => saddlebag
        ? L("Open your chocobo saddlebag once to refresh its contents.")
        : L("Wait for your bags to finish loading.");

    // PerCraft also runs from Draw. Only the framework update checks the bags for its estimate.
    private volatile bool hasDelineations;
    private DateTime nextStockCheck = DateTime.MinValue;
    private DateTime nextRebuild = DateTime.MinValue;
    private bool dirty = true;
    /// <summary>Sees the planning settings change, whichever page or command changed them (main plan only).</summary>
    private readonly PlanningSettingsWatch settingsWatch = new();
    /// <summary>What a run gained since it began, worked out at each rebuild while <see cref="StockAtRunStart"/> is set.</summary>
    private Logic.Planning.StockGains? runGains;
    private Func<uint, bool, int>? gearGained;

    /// <summary>
    /// How many of an ordered item the run put in the Armoury Chest, or, when ordered items at hand count, how many are there or worn: the
    /// plan counts them, though they are in neither the bags nor the saddlebag. Never more than are ordered (<see cref="Logic.Orders.Order.CoveredByGear"/>).
    /// </summary>
    public int InArmoury(uint itemId, bool hq = false) => gearGained is { } gained ? Order.CoveredByGear(itemId, gained(itemId, hq)) : 0;

    /// <param name="moduleData">The modules' own game data, read along with the catalogue (which starts being read right here).</param>
    public PlanService(Func<Configuration> config, Raphael raphael, IReadOnlyList<CatalogPart> moduleData)
    {
        this.config = config;
        this.raphael = raphael;
        loading = Task.Run(() => GameCatalog.Build(moduleData));
        Services.ClientState.ClassJobChanged += OnClassJobChanged;
        Services.ClientState.LevelChanged += OnLevelChanged;
        Services.ClientState.Login += OnLogin;
        Services.ClientState.Logout += OnLogout;
        // Loaded or updated while already logged in: no login comes, so look shortly.
        if (Services.ClientState.IsLoggedIn) autoCheckAt = DateTime.UtcNow.AddSeconds(5);
    }

    /// <summary>A separate production plan sharing the catalogue and character's stock snapshots. Only the main
    /// plan subscribes to character changes, refreshes the bags and reads the saved order.</summary>
    private PlanService(PlanService source)
    {
        config = source.config;
        raphael = source.raphael;
        loading = source.loading;
        stockSource = source;
        temporaryOrder = new();
    }

    public PlanService ForRecipeProduction() => new(this);

    public Logic.Orders.Order Order => temporaryOrder ?? config().Order;

    public Func<Logic.Orders.Order, bool>? CountOwnedTargets { private get; set; }
    public bool CountFinishedTargets => CountOwnedTargets?.Invoke(Order) ?? config().Stock.CountFinishedItems;

    public int? QualityFor(uint recipeId) => exactQuality > 0 && exactRecipes is [var only] && only.RecipeId == recipeId ? exactQuality : null;

    public void PrepareRecipe(RecipeInfo recipe, int minimumQuality = 0)
        => Prepare([recipe], Catalog!.ItemName(recipe.ItemId), minimumQuality);

    /// <summary>One synthesis of each recipe (crafting-log entries planned together); two recipes for one item throw.</summary>
    public void PrepareRecipes(IReadOnlyList<RecipeInfo> recipes, string name, RecipeStock stock) => Prepare(recipes, name, 0, stock);

    private void Prepare(IReadOnlyList<RecipeInfo> recipes, string name, int minimumQuality, RecipeStock? stock = null)
    {
        if (temporaryOrder == null) throw new InvalidOperationException("Recipe production needs its own plan.");
        exactRecipes = recipes.ToList();
        if (stock == null || stock != LogStock)
        {
            scripsForOrder.Clear();
            earnedForOrder = null;
        }
        LogStock = stock;
        exactQuality = Math.Max(0, minimumQuality);
        temporaryOrder.Name = name;
        temporaryOrder.Lines.Clear();
        foreach (var recipe in recipes) temporaryOrder.Add(recipe.ItemId, 1, recipe.RecipeId, hq: false);
        // A previous synthesis can use the last of a material between the usual stock checks.
        if (stock == null) stockSource!.RefreshStock();
        Invalidate();
        Tick();
    }

    /// <summary>When to check the character by itself: shortly after a job change, a level-up or a login.</summary>
    private DateTime? autoCheckAt;

    // Only the job being played can be measured exactly, so a job change is the moment to look. The new
    // gearset's stats need a moment to settle first.
    private void OnClassJobChanged(uint classJobId) => autoCheckAt = DateTime.UtcNow.AddSeconds(2.5);
    private void OnLevelChanged(uint classJobId, uint level) => autoCheckAt = DateTime.UtcNow.AddSeconds(2.5);
    private void OnLogin()
    {
        stockAvailable = false;
        nextStockCheck = DateTime.MinValue;
        autoCheckAt = DateTime.UtcNow.AddSeconds(5);
    }
    private void OnLogout(int type, int code)
    {
        hasDelineations = false;
        nextStockCheck = DateTime.MinValue;
        CancelMeldPlan();
    }

    /// <summary>The automatic check, quietly; it waits while crafting, gathering, fishing or between areas.</summary>
    private void AutoCheck()
    {
        var c = Services.Condition;
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null
            || c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51] || c[ConditionFlag.OccupiedInCutSceneEvent]
            || c[ConditionFlag.Crafting] || c[ConditionFlag.ExecutingCraftingAction] || c[ConditionFlag.Gathering] || c[ConditionFlag.ExecutingGatheringAction]
            || c[ConditionFlag.Fishing])
        {
            autoCheckAt = DateTime.UtcNow.AddSeconds(2);
            return;
        }
        // Not ready yet (the catalog still loading, the character half loaded): again in a moment.
        autoCheckAt = CheckCharacter() == null ? DateTime.UtcNow.AddSeconds(5) : null;
    }

    public GameCatalog? Catalog => loading.IsCompletedSuccessfully ? loading.Result : null;
    public string? LoadError => loading.IsFaulted ? loading.Exception?.GetBaseException().Message : null;
    public Plan Plan { get; private set; } = Plan.Empty;
    /// <summary>Collectables to make or gather for scrips before the order (empty when none are needed): every kind at its cap.</summary>
    public Plan ScripPlan { get; private set; } = Plan.Empty;
    /// <summary>
    /// What earning the scrips takes with the best kind of each round alone: a round gathers whichever kind it can, so
    /// the work is that of one kind, not of every kind at its cap.
    /// </summary>
    public Plan ScripEffortPlan { get; private set; } = Plan.Empty;
    /// <summary>The scrip rounds: per scrip, the kinds of collectable that earn it and how many are short.</summary>
    public IReadOnlyList<Logic.Scrips.ScripPool> ScripPools { get; private set; } = Array.Empty<Logic.Scrips.ScripPool>();
    /// <summary>Every kind of every round, for whatever protects, counts or turns in the round's collectables.</summary>
    public IReadOnlyList<Logic.Scrips.ScripTask> ScripTasks { get; private set; } = Array.Empty<Logic.Scrips.ScripTask>();

    /// <summary>
    /// Asked on every rebuild: true while a run is earning scrips with the current <see cref="ScripPools"/> (its scrip
    /// phase). Rebuilds then keep those rounds instead of choosing again: another pick halfway through a round would send
    /// the run to the appraiser with collectables it never made. Null: always choose.
    /// </summary>
    public Func<bool>? KeepScripTasks { get; set; }
    internal Logic.Scrips.ScripStock ScripStock { get; } = new();
    /// <summary>A run is under way: the HQ crafts' rotations stay as they were planned (the bags, the plan and the food change as it goes).</summary>
    public Func<bool>? RunActive { get; set; }
    /// <summary>A run is crafting: the HQ notes stay as they were, nothing new is worked out for them.</summary>
    public Func<bool>? RunCrafting { get; set; }
    /// <summary>The rotation request per HQ recipe, kept while a run is under way.</summary>
    private readonly Dictionary<uint, RaphaelRequest> hqRequests = new();
    /// <summary>The last HQ note per recipe, kept while a run is crafting.</summary>
    private readonly Dictionary<uint, string?> qualityNotes = new();
    /// <summary>Scrips the scrip plan is expected to bring in, by scrip item.</summary>
    private readonly Dictionary<uint, Logic.Scrips.ScripPool> earning = new();
    /// <summary>
    /// What the scrips at hand buy now (books, tomes, materials from scrip exchanges), and what the next round of
    /// collectables earns for the rest.
    /// </summary>
    private Logic.Scrips.ScripBudget scripBudget = Logic.Scrips.ScripBudget.None;

    private readonly Dictionary<uint, int> scripsForOrder = new();

    /// <summary>
    /// The scrips a Logbook batch leaves alone because the order on Plan is about to spend them. Looked up once per batch: what the batch
    /// earns itself is its own, however much more the order would buy with it.
    /// </summary>
    private int ScripsForOrder(uint currency)
        => LogStock == null || stockSource is not { } main ? 0
            : scripsForOrder.TryGetValue(currency, out var kept) ? kept : scripsForOrder[currency] = main.OrderSpendsNow(currency);

    /// <summary>
    /// The collectables the order on Plan would earn its scrips with when this run was prepared: they stay in the bags. Looked up once, as
    /// the order's plan goes on being worked out and takes to whatever collectable it finds there, this run's own too.
    /// </summary>
    private HashSet<uint>? earnedForOrder;

    private int OrderSpendsNow(uint currency) => (int)Math.Min(GameState.CurrencyCount(currency), scripBudget.SpentNow(ScripCosts(), currency));

    /// <summary>The run buys this now: the scrips at hand pay for it (after the cheaper purchases in the plan).</summary>
    public bool BuyNow(uint itemId) => scripBudget.BuyNow.ContainsKey(itemId);

    /// <summary>How many of an item from a scrip exchange the scrips at hand pay for now.</summary>
    public int BuyNowAmount(uint itemId) => scripBudget.BuyNow.GetValueOrDefault(itemId);

    /// <summary>Books and materials still waiting (in whole or in part) for scrips from a later round of collectables.</summary>
    public int PurchasesForLater => scripBudget.Later.Values.Sum();

    /// <summary>What's bought with scrips costs more of one than the cap lets a character hold, so the run earns and buys in turns.</summary>
    public bool SeveralScripRounds { get; private set; }
    /// <summary>How long the order takes, refreshed every second.</summary>
    public OrderEstimate Estimate { get; private set; } = OrderEstimate.Empty;
    public IReadOnlyDictionary<uint, int> Owned => owned;
    /// <summary>What the character can't do for this order yet, refreshed every second.</summary>
    public IReadOnlyList<ReadinessIssue> Readiness { get; private set; } = Array.Empty<ReadinessIssue>();
    public bool Ready => !Readiness.Any(i => i.Blocking);

    /// <summary>Call after changing the order or any setting that affects planning.</summary>
    public void Invalidate() => dirty = true;

    /// <summary>The planning settings as they are now (<see cref="SettingsOf"/>).</summary>
    public PlanningSettings CurrentSettings => SettingsOf(config());

    /// <summary>
    /// The planning settings the current plan was built with. A rebuild follows a change once it has stayed put for a
    /// moment (<see cref="PlanningSettingsWatch"/>), so a run reads this when it takes its amounts from the plan.
    /// </summary>
    public PlanningSettings PlannedSettings { get; private set; }

    /// <summary>
    /// Everything owned when the run began (<see cref="StockEverywhere"/>), set by a run that planned again mid-way.
    /// With "Count ordered items I already have" off, what was gained since then counts against the order
    /// (<see cref="PlannerOptions.TargetGained"/>). Null: none counts.
    /// </summary>
    public RunStock? StockAtRunStart
    {
        get => stockAtRunStart;
        set
        {
            stockAtRunStart = value;
            dirty = true;
        }
    }
    private RunStock? stockAtRunStart;

    /// <summary>
    /// Everything owned now as far as can be seen, whatever the stock settings (<see cref="Stock.Everywhere"/>; framework
    /// thread). The saddlebag only when <paramref name="withSaddlebag"/> says (null: when the game has it now), so a
    /// saddlebag the game only loads later in the run doesn't count as gained. Null when the inventory can't be read.
    /// </summary>
    public RunStock? StockEverywhere(bool? withSaddlebag = null, IReadOnlyCollection<ulong>? knownRetainers = null, bool? premium = null)
    {
        if (Stock.PagesForRun(withSaddlebag, premium) is not { } pages) return null;
        var hq = new Dictionary<uint, int>();
        var retainers = new Dictionary<uint, int>();
        if (Stock.Everywhere(config(), hq, retainers, pages, knownRetainers) is not { } all) return null;
        var byRetainer = RetainerCache.ByRetainer(config(), knownRetainers);
        return new RunStock(all, hq, retainers, pages > 0)
            { PremiumSaddlebag = pages == 4, ByRetainer = byRetainer, KnownRetainers = byRetainer.Keys.ToArray(), Gear = Stock.Gear() };
    }

    /// <summary>
    /// Rebuilds now and counts the collectables of a run's scrip round again for what's missing under the current
    /// settings (<see cref="Logic.Scrips.ScripHold"/>). The run asks for fresh stock and readiness on resume and before a queued start;
    /// an ordinary rebuild never changes a round under way.
    /// </summary>
    public void RebuildCountingScripsAgain()
    {
        // A stock source switched a moment ago: plan with what the new settings count, not the last second's snapshot.
        if (Services.ClientState.IsLoggedIn) (stockSource ?? this).RefreshStock();
        // A production plan reads its source's counts: take the fresh ones now, as Tick would.
        if (stockSource != null)
        {
            owned = stockSource.owned;
            ownedHq = stockSource.ownedHq;
            stashed = stockSource.stashed;
        }
        Rebuild(recountScrips: true);
        if (Catalog is { } catalog)
            Readiness = Data.Readiness.Check(Plan, catalog, Profile, config(), RotationProblem, Outlook, QualityNote, Order);
    }

    /// <summary>The settings that change what a plan asks for.</summary>
    public static PlanningSettings SettingsOf(Configuration c) => new(
        c.Stock.Inventory, c.Stock.Saddlebag, c.Stock.Retainers, c.Stock.CountFinishedItems,
        c.Buying.PreferVendor, c.Buying.VendorMaxPrice,
        c.Fishing.FishForReduction, c.Fishing.BuyBait, c.Fishing.SpareBait, c.Fishing.VersatileLureFallback,
        c.Run.EarnScrips, c.Fishing.FishForScrips);

    /// <summary>Framework thread: refreshes the stock snapshot about once a second and rebuilds when needed.</summary>
    public void Tick()
    {
        var catalog = Catalog;
        if (catalog == null) return;
        if (stockSource != null)
        {
            // No new plan without the stock: the same check would run again in every frame until it is readable.
            if (!StockReady) return;
            if (dirty || owned != stockSource.owned || ownedHq != stockSource.ownedHq || DateTime.UtcNow >= nextRebuild)
            {
                owned = stockSource.owned;
                ownedHq = stockSource.ownedHq;
                stashed = stockSource.stashed;
                Rebuild();
                Readiness = Data.Readiness.Check(Plan, catalog, Profile, config(), RotationProblem, Outlook, QualityNote, Order);
            }
            return;
        }
        // A character never checked here (a second character, say) is checked by itself too.
        if (autoCheckAt == null && Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded && Profile == null)
            autoCheckAt = DateTime.UtcNow.AddSeconds(5);
        if (autoCheckAt is { } at && DateTime.UtcNow >= at) AutoCheck();

        // A planning setting changed (stock sources, counting ordered items, buying, bait, scrips) and stayed put: plan
        // again now, from the stock as the new settings count it, whoever changed it.
        if (settingsWatch.Settled(SettingsOf(config()), DateTime.UtcNow))
        {
            dirty = true;
            nextStockCheck = DateTime.MinValue;
        }
        if (DateTime.UtcNow >= nextStockCheck && Services.ClientState.IsLoggedIn) RefreshStock();

        // Levels and books change without touching the bags; rebuild now and then to pick them up.
        if (DateTime.UtcNow >= nextRebuild) dirty = true;
        // Where bait no gil vendor sells is exchanged instead: once known, the plan's reasons can name it.
        if (baitExchanges is { IsCompleted: true } && !baitExchangesSeen)
        {
            baitExchangesSeen = true;
            if (baitExchanges.IsFaulted) Services.Log.Warning(baitExchanges.Exception!.GetBaseException(), "Couldn't index where bait is exchanged");
            dirty = true;
        }
        if (DateTime.UtcNow >= nextEstimate)
        {
            nextEstimate = DateTime.UtcNow.AddSeconds(1);
            var cfg = config();
            var hqItems = cfg.Order.Lines.Where(o => o.Hq && o.Open).Select(o => o.ItemId).ToHashSet();
            Estimate = Estimator.Estimate(Plan, cfg.Timings, Steps, hqItems.Contains, CollectableInputsFor(cfg), FishInputsFor());
            Readiness = Data.Readiness.Check(Plan, catalog, Profile, cfg, RotationProblem, Outlook, QualityNote);
        }
        if (!dirty) return;
        Rebuild();
    }

    /// <summary>Once withdrawals have finished, a retainer's remembered stock cannot cover any shortfall.</summary>
    public bool RefreshLogMaterials(bool afterRetainers)
    {
        if (LogStock == null) return true;
        if (Stock.InBags() is not { } bags) return false;
        var previous = LogStock.Available;
        var materials = LogStock.Refresh(bags, afterRetainers);
        if (!SameCounts(materials, previous))
        {
            Invalidate();
            Tick(); // includes the readiness check for any newly exposed materials
        }
        return true;
    }

    // Dispatch pairs the planner's remaining quantity with the physical bags on this framework tick.
    public void RefreshForHunt()
    {
        (stockSource ?? this).RefreshStock();
        Tick();
    }

    private void RefreshStock()
    {
        nextStockCheck = DateTime.UtcNow.AddSeconds(1);
        if (!Services.Framework.IsInFrameworkUpdateThread || !Services.PlayerState.IsLoaded || GameState.AreaLoads.Loading
            || requiredPages.HasValue && Stock.PagesForRun(null, null) != requiredPages)
        {
            stockAvailable = false;
            if (Services.Framework.IsInFrameworkUpdateThread) saddlebagMissing = Services.PlayerState.IsLoaded && MissesSaddlebag();
            nextStockCheck = DateTime.MinValue;
            return;
        }
        hasDelineations = GameState.Delineations >= 2;
        RetainerCache.Tick(config());
        var hq = new Dictionary<uint, int>();
        var saddlebag = new Dictionary<uint, int>();
        // Collectable copies are materials only for an order that wants the collectable itself.
        var snapshot = Stock.Snapshot(config(), hq, lessReserved: true, collectable: NeedsCollectable, stashed: saddlebag);
        stockAvailable = snapshot != null;
        saddlebagMissing = snapshot == null && MissesSaddlebag();
        if (snapshot == null) return;
        if (SameCounts(snapshot, owned) && SameCounts(hq, ownedHq) && SameCounts(saddlebag, stashed)) return;
        owned = snapshot;
        ownedHq = hq;
        stashed = saddlebag;
        dirty = true;
    }

    /// <summary>Plans the order now (framework thread), and the scrips to earn first when books need more than you have.</summary>
    public void Rebuild() => Rebuild(recountScrips: false);

    private void Rebuild(bool recountScrips)
    {
        var catalog = Catalog;
        if (catalog == null) return;
        if (!StockReady) { dirty = true; return; }
        RunStock? current = null;
        if (temporaryOrder == null && stockAtRunStart is { } baseline)
        {
            current = StockEverywhere(baseline.Saddlebag, baseline.KnownRetainers, baseline.PremiumSaddlebag);
            if (current == null)
            {
                stockAvailable = false;
                dirty = true;
                return;
            }
        }
        dirty = false;
        nextRebuild = DateTime.UtcNow.AddSeconds(10);
        var c = config();
        PlannedSettings = SettingsOf(c);
        reachable.Clear();
        noWay.Clear();
        earning.Clear();
        runGains = null;
        gearGained = null;
        if (current != null && stockAtRunStart is { } start)
        {
            runGains = start.Gains(current);
            gearGained = (item, hq) => start.GearGained(current, item, hq);
        }
        // Counting what is already there counts it where the game puts it.
        if (temporaryOrder == null && CountFinishedTargets && c.Stock.Inventory)
        {
            var gear = Stock.Gear();
            gearGained = (item, hq) => gear.GetValueOrDefault((item, hq));
        }
        // A run in the middle of earning scrips keeps its rounds (see KeepScripTasks).
        var held = KeepScripTasks?.Invoke() == true ? ScripPools : Array.Empty<Logic.Scrips.ScripPool>();
        Plan = BuildPlan(Order, catalog);
        ScripPools = Array.Empty<Logic.Scrips.ScripPool>();
        ScripTasks = Array.Empty<Logic.Scrips.ScripTask>();
        ScripPlan = Plan.Empty;
        ScripEffortPlan = Plan.Empty;
        // The books and materials still to buy, at their best exchange: the scrips at hand go to the cheapest first,
        // and the next round of collectables earns for the rest, up to the scrip cap (a big batch takes several rounds).
        var costs = ScripCosts().ToList();
        scripBudget = Services.ClientState.IsLoggedIn
            ? Logic.Scrips.ScripBudget.Allocate(costs, id => GameState.CurrencyCount(id) - ScripsForOrder(id), id => ScripCap(id) - ScripsForOrder(id))
            : Logic.Scrips.ScripBudget.None;
        // Collectables don't stack: a round gathers no more than the bags take, keeping the run's free slots and a margin.
        var slots = Services.ClientState.IsLoggedIn
            ? Stock.FreeSlots() - c.Security.MinFreeSlots - Logic.Scrips.ScripPool.BagMargin
            : int.MaxValue;
        // A round under way stays as it is unless the run asked for it to be worked out again (ScripHold).
        var pools = Logic.Scrips.ScripHold.Pools(held, recountScrips, c.Run.EarnScrips && Services.ClientState.IsLoggedIn,
            scripBudget.ToEarn, (currency, missing) => Logic.Scrips.ScripPool.Choose(currency, missing, EarningCandidates(currency, missing, catalog),
                CollectablesHeld, slots), CollectablesHeld, slots, LeftOutOfScrips);
        foreach (var pool in pools) earning[pool.Currency] = pool;
        // Over several rounds: what's bought costs more than the cap, or the bags hold less than one round would gather.
        SeveralScripRounds = earning.Values.Any(p => ScripSpend(p.Currency) > ScripCap(p.Currency) || p.CutByBags);
        if (pools.Count == 0)
        {
            Plan = BuildPlan(Order, catalog); // the books now know which the scrips at hand buy
            return;
        }
        ScripPools = pools;
        ScripTasks = pools.SelectMany(p => p.Kinds).ToList();
        var options = WithStashedBooks(OptionsFor(catalog));
        ScripPlan = Logic.Scrips.ScripPlanner.PlanRound(ScripTasks, catalog, RecipeMaterials, options);
        ScripEffortPlan = pools.All(p => p.Kinds.Count == 1)
            ? ScripPlan
            : Logic.Scrips.ScripPlanner.PlanRound(pools.Select(p => p.Kinds[0]), catalog, RecipeMaterials, options);
        Plan = BuildPlan(Order, catalog); // books now count the scrips the collectables bring in
    }

    /// <summary>
    /// Collectability of each collectable of an item in the main bags that a scrip round can count: turned in at the
    /// appraiser with the new ones, they pay scrips too. With inventory off only the round's gains count. Never count
    /// an item the order wants as itself. The saddlebag and retainers don't count: the appraiser takes only what's in
    /// the main bags, and the run doesn't fetch collectables from either.
    /// </summary>
    public IReadOnlyList<int> CollectablesHeld(uint itemId)
        => Services.ClientState.IsLoggedIn && !ProtectedFromAppraisal(itemId)
            ? ScripStock.Available(itemId, config().Stock.Inventory, GameState.Collectables)
            : Array.Empty<int>();

    /// <summary>
    /// Every collectable that could earn the scrips, with the work its materials take: each candidate is planned like an
    /// order. Candidates needing monster drops, books, items to get yourself or fish this character can't catch are left
    /// out; crafts, gathering, timed nodes and fishing (by the time a catch takes and the wait for its window) add to the
    /// effort. <see cref="Logic.Scrips.ScripPool.Choose"/> takes the round's kinds from these.
    /// </summary>
    private List<Logic.Scrips.ScripCandidate> EarningCandidates(uint currency, int missing, GameCatalog catalog)
    {
        var list = new List<Logic.Scrips.ScripCandidate>();
        var now = GameState.ScheduleNow;
        var trip = config().Timings.SecondsPerFishingTrip;
        var options = OptionsFor(catalog);
        // The same for every candidate.
        var timings = config().Timings;
        var collectableInputs = CollectableInputsFor(config());
        var fishInputs = FishInputsFor();
        // Fish have their own shortlist so adding high-reward catches cannot displace the existing land and craft options.
        var candidates = Logic.Scrips.ScripPlanner.Candidates(currency, missing, catalog.Collectables, JobLevel, o => CanEarnWith(o, catalog), CollectablesHeld);
        foreach (var task in candidates.GroupBy(t => t.Option.ClassJobId == FishAccess.Fisher).SelectMany(g => g.Take(40)))
        {
            var plan = Logic.Scrips.ScripPlanner.PlanRound(new[] { task }, catalog, RecipeMaterials, options);
            if (plan.Missing.Count > 0 || plan.Learn.Count > 0) continue;
            if (plan.Lines.Any(l => l.Supply == Supply.Drop && l.Remaining > 0)) continue;
            // Fish the run can't catch for this character would leave the scrip phase waiting for ever.
            var fish = plan.Lines.Where(l => l.Supply == Supply.Fish && l.Remaining > 0).ToList();
            if (fish.Any(l => FishProblem(l.ItemId) != null || Outlook(l.ItemId)?.OpensIn(now) == null || BaitMissing(l.ItemId) != null)) continue;
            // One effort point is about 5 seconds: a gathered item.
            var effort = plan.CraftSteps.Sum(l => l.Crafts) * 6.0
                         + plan.Lines.Where(l => l.Supply is Supply.Gather && !Items.IsCrystal(l.ItemId)).Sum(l => l.Remaining) * 1.0
                         + plan.Lines.Where(l => l.Supply == Supply.GatherTimed).Sum(l => 60.0 + l.Remaining)
                         + plan.Lines.Where(l => l.Supply == Supply.Vendor).Sum(l => 2.0)
                         + plan.Lines.Where(l => l.Supply is Supply.Gather && Items.IsCrystal(l.ItemId)).Sum(l => l.Remaining) * 0.1
                         + fish.Sum(l => (trip + l.Remaining * CatchSeconds(l.ItemId) + (Outlook(l.ItemId)?.OpensIn(now)?.TotalSeconds ?? 0)) / 5.0);
            // The time estimate (rotations at their typical length: no solving for candidates that may not be picked),
            // in effort points of five seconds; no estimate keeps the rough count above and ranks after the estimated ones.
            var seconds = Estimator.Estimate(plan, timings, (_, _) => null, _ => false, collectableInputs, fishInputs).Total.TotalSeconds;
            // The estimate doesn't model timed nodes' waits: allow for them (ScripPool.TimedNodeWaitSeconds each).
            seconds = Logic.Scrips.ScripPool.WithTimedWait(seconds, plan.Lines.Count(l => l.Supply == Supply.GatherTimed && l.Remaining > 0));
            if (seconds > 0) effort = seconds / 5.0;
            var timed = plan[task.Option.ItemId]?.Supply == Supply.GatherTimed;
            var zones = catalog.GatherPoints(task.Option.ItemId).Select(p => p.TerritoryId).ToHashSet();
            if (task.Option.ClassJobId == FishAccess.Fisher && Outlook(task.Option.ItemId) is { } waters)
            {
                // A round cannot earn the same scrips it first needs to buy its own bait.
                if (plan.Lines.Any(l => l.Supply == Supply.Exchange && l.Remaining > 0 && BookOffer(l.ItemId) is { } bait
                        && GameState.CurrencyCount(bait.CurrencyItemId) < CostAt(bait, l.Remaining).Spend)) continue;
                if (task.Count > 0 && plan[task.Option.ItemId]?.Supply != Supply.Fish) continue;
                zones.UnionWith(waters.Spots.Select(s => s.TerritoryId));
                timed = waters.Restricted;
            }
            list.Add(new Logic.Scrips.ScripCandidate(task, effort, timed, zones, seconds > 0));
        }
        return list;
    }

    /// <summary>A collectable the character can make or gather now: level, book, stats, folklore and fishing access checked.</summary>
    private bool CanEarnWith(Logic.Scrips.CollectableOption o, GameCatalog catalog)
    {
        if (LeftOutOfScrips(o.ItemId)) return false;
        // The appraisers take collectables only once their quest is done.
        if (ShopAccess.Lock(catalog.AppraiserGate) != null) return false;
        if (o.ClassJobId == FishAccess.Fisher)
            return config().Fishing.FishForScrips && Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded
                && FishAccess.Learned(FishAccess.Collect, JobLevel(FishAccess.Fisher)) && FishProblem(o.ItemId) == null;
        if (o.Crafted)
        {
            var recipe = catalog.RecipesFor(o.ItemId).FirstOrDefault();
            if (recipe == null || recipe.Expert || RecipeBlocker(recipe) != null || MissingBook(recipe, catalog) != 0) return false;
            var needs = catalog.NeedsFor(recipe);
            var job = Profile?.Job(recipe.Job.ClassJobId());
            if (job == null || job.Source == StatSource.None) return needs == default;
            return needs.Craftsmanship <= job.Stats[0] && needs.Control <= job.Stats[1] && (!needs.Specialist || job.Specialist);
        }
        var src = catalog.Sources(o.ItemId);
        if (src.Tome != 0 && !HasTome(src.Tome)) return false;
        if (catalog.GatherNeedsFor(o.ItemId, JobLevel) is { Perception: > 0 } g && Profile?.Job(g.ClassJobId) is { Source: not StatSource.None } gj)
            return gj.Stats[1] >= g.Perception;
        return true;
    }

    /// <summary>Not made for scrips: <see cref="ProtectedFromAppraisal"/>, or left in the bags this run for a saved copy (<see cref="Logic.Scrips.ScripStock.KeptOut"/>).</summary>
    public bool LeftOutOfScrips(uint itemId) => ProtectedFromAppraisal(itemId) || ScripStock.KeptOut(itemId);

    /// <summary>Check the current order even during a visit. A hosted run also leaves the ordinary order's stock alone.</summary>
    public bool ProtectedFromAppraisal(uint itemId) => Order.Lines.Exists(l => l.ItemId == itemId && l.Quantity > 0)
        || stockSource is { } source && (source.ProtectedFromAppraisal(itemId)
            || (earnedForOrder ??= source.ScripTasks.Select(t => t.Option.ItemId).ToHashSet()).Contains(itemId));

    /// <summary>Collectables the player has ordered or expects to hand in for that order's scrips.</summary>
    public bool NeedsCollectable(uint itemId) => Order.Wants(itemId) || ScripTasks.Any(t => t.Option.ItemId == itemId);

    private Plan BuildPlan(Logic.Orders.Order order, GameCatalog catalog)
    {
        var options = WithStashedBooks(OptionsFor(catalog));
        if (temporaryOrder == null && order == config().Order)
        {
            options = options with { CountOwnedTargets = CountFinishedTargets };
            if (Services.PlayerState.IsLoaded)
                options = options with { TimedGatheringCharacter = Services.PlayerState.ContentId };
        }
        var held = owned;
        if (runGains is { } gains) options = options with { TargetGained = gains.Of };
        // Ordered gear in the Armoury Chest is held as well (a gain counts only as far as it is).
        var chest = gearGained == null ? [] : order.Lines.Where(l => l.Open).Select(l => l.ItemId).Distinct().Where(id => InArmoury(id) > 0).ToList();
        if (chest.Count > 0)
        {
            held = new Dictionary<uint, int>(owned);
            foreach (var id in chest) held[id] = held.GetValueOrDefault(id) + InArmoury(id);
            options = options with { HqOwned = id => ownedHq.GetValueOrDefault(id) + InArmoury(id, hq: true) };
        }
        var plan = exactRecipes != null && order == temporaryOrder
            ? Planner.CraftEachOnce(exactRecipes, catalog, RecipeMaterials, options, LogStock?.Completed)
            : Planner.Build(order, catalog, held, options);
        // Plans rebuild every few seconds: log only when the set of HQ crafts from NQ materials changes.
        var nqMaterials = string.Join(",", plan.CraftSteps.Where(l => l.HqFromNqMaterials).Select(l => l.ItemId));
        if (nqMaterials != nqMaterialsLogged)
        {
            nqMaterialsLogged = nqMaterials;
            if (nqMaterials.Length > 0)
                Services.Log.Debug($"Plan: HQ crafts from NQ crafted materials (crafter 80+ and 10+ levels above the recipe): items {nqMaterials}");
        }
        return plan;
    }

    private string nqMaterialsLogged = "";

    /// <summary>
    /// This plan's own stock counts the saddlebag, but the run can't read a book from it: such a book is held, not on
    /// hand. Only where the plan's counts are <see cref="owned"/> (callers with a stock of their own count it themselves);
    /// both counts are taken from the same observation, even when only a book's location changed.
    /// </summary>
    private PlannerOptions WithStashedBooks(PlannerOptions options)
    {
        if (!config().Stock.Saddlebag || LogStock != null || !Services.ClientState.IsLoggedIn) return options;
        var saddlebag = stashed;
        var counts = owned;
        return options with { BookOnHand = id => Math.Max(0, counts.GetValueOrDefault(id) - saddlebag.GetValueOrDefault(id)) };
    }

    /// <summary>The character's recipe, source and bait choices, also used to plan a separate expedition.</summary>
    public PlannerOptions OptionsFor(GameCatalog catalog)
    {
        var c = config();
        // Bait is planned and bought before fishing; with buying bait off the player brings their own
        // (the readiness check looks at the bags instead).
        var buyBait = c.Fishing.BuyBait;
        return SettingsOf(c).ApplyTo(new PlannerOptions
        {
            VendorBlocker = id => VendorBlocker(catalog, id),
            ScripBait = CanBuyWithScrips,
            HqOwned = id => ownedHq.GetValueOrDefault(id),
            ChooseRecipe = ChooseRecipe,
            CrafterLevel = JobLevel,
            RecipeBlocker = RecipeBlocker,
            MissingBook = r => MissingBook(r, catalog),
            HasTome = HasTome,
            KnownSpawn = id => catalog.Mobs.For(id).Count > 0,
            BuyBook = BuyBook,
            BuyExchange = BuyExchange,
            BookLearned = id => BookLearned(id, catalog),
            FishBaits = buyBait ? BaitPerCatch : null,
            FallbackBait = buyBait ? LureStandIn(catalog, c) : 0,
            BaitOnHand = id => GameState.BagCount(id),
            BaitSource = id => BaitSource(catalog, id),
        });
    }

    /// <summary>
    /// <see cref="OptionsFor"/> for a run that plans and pays for itself (the Logbook's batches): it can buy with scrips when it can earn
    /// them or has them, less those the order on Plan is about to spend.
    /// </summary>
    /// <param name="spent">Scrips other entries of the same run use, by currency (<see cref="CountScrips"/>).</param>
    public PlannerOptions OptionsForOwnRun(GameCatalog catalog, IReadOnlyDictionary<uint, long>? spent = null)
    {
        var earnable = new Dictionary<uint, bool>(); // looked at once per scrip: it goes through every collectable
        bool Earns(uint currency) => earnable.TryGetValue(currency, out var known) ? known : earnable[currency] = CanEarn(currency, catalog);
        return OptionsFor(catalog).WithOwnScrips(Pays, L("The scrips for it are spoken for: by the order on Plan, or by other entries"));

        bool Pays(uint id, int amount)
        {
            if (BookOffer(id) is not { } offer) return false;
            var kept = OrderSpendsNow(offer.CurrencyItemId);
            return GameState.CurrencyCount(offer.CurrencyItemId) - kept - (spent?.GetValueOrDefault(offer.CurrencyItemId) ?? 0) >= CostAt(offer, amount).Spend
                // Earned up to the cap: what is kept for the order has to leave room for the price.
                || ScripCap(offer.CurrencyItemId) - kept >= CostAt(offer, 1).Spend && Earns(offer.CurrencyItemId);
        }
    }

    /// <summary>Adds what this many of an item cost at its exchange to what is spent.</summary>
    public void CountScrips(Dictionary<uint, long> spent, uint itemId, int amount)
    {
        if (BookOffer(itemId) is { } offer) spent[offer.CurrencyItemId] = spent.GetValueOrDefault(offer.CurrencyItemId) + CostAt(offer, amount).Spend;
    }

    /// <summary>Why no gil vendor sells an item to this character yet: what the first of them asks for; null when one does.</summary>
    private static string? VendorBlocker(GameCatalog catalog, uint itemId)
        => catalog.Vendors.For(itemId).Count == 0 && catalog.Vendors.All(itemId).FirstOrDefault() is { } vendor && ShopAccess.Lock(vendor.Gate) is { } closed
            ? L($"Sold by {vendor.NpcName} in {vendor.PlaceName}, which needs {ShopAccess.Needs(closed)} first")
            : null;

    // ------------------------------------------------------------------ fishing

    /// <summary>How far ahead fish windows are looked for (the weather forecast is exact, a plan needs a limit).</summary>
    public static readonly TimeSpan FishHorizon = Logic.Fishing.FishWindow.Forecast;

    /// <summary>
    /// How long a fish outlook is kept: reach and levels change now and then (checking reach reads the teleport
    /// list, so not every frame). Its windows are absolute times, so countdowns from them stay right meanwhile.
    /// </summary>
    private static readonly TimeSpan OutlookFor = TimeSpan.FromSeconds(10);

    private readonly Dictionary<uint, IReadOnlyList<(uint Bait, double PerCatch)>> baitPerCatch = new();
    private readonly Dictionary<uint, double> catchSeconds = new();
    private readonly Dictionary<uint, FishOutlook> outlooks = new();
    private Task<ExchangeIndex>? baitExchanges;
    private bool baitExchangesSeen;

    /// <summary>
    /// What a run faces fishing an item: whether this character can, where, and when it bites (worked out
    /// every few seconds). Null for items Provenance has no fishing data for. Framework thread.
    /// </summary>
    public FishOutlook? Outlook(uint itemId)
    {
        if (Catalog is not { } catalog || catalog.Gather.Fish(itemId) is not { } fish) return null;
        var now = GameState.ScheduleNow;
        if (outlooks.TryGetValue(itemId, out var known) && now >= known.At && now - known.At < OutlookFor) return known;
        var data = catalog.Gather;
        string? blocker = null;
        var spots = new List<FishingSpotInfo>();
        if (Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded)
            (spots, blocker) = FishLocations(data, fish);
        // None usable: the window is still worth showing, from every open-world spot it lives at.
        if (spots.Count == 0)
            spots = fish.Spots.Select(data.Spot).OfType<FishingSpotInfo>()
                .Where(s => s.Spear == fish.Spear && FishAccess.OpenWorld(s.TerritoryId))
                .OrderBy(s => s.Level).ThenBy(s => s.Id).ToList();
        // The weather is the spot zone's: one table per zone. A fish mooched from a fish that keeps hours or weather is
        // only caught while that one bites, and the fish caught first for Fisher's Intuition have to bite at the same spot.
        var tables = spots.Select(s => s.TerritoryId).Distinct().Select(data.WeatherTable);
        var outlook = new FishOutlook(fish, blocker, spots, FishSchedule.Times(fish, data.Fish, tables, now, FishHorizon), now);
        outlooks[itemId] = outlook;
        return outlook;
    }

    /// <summary>Usable fishing holes with the same reach cache as the plan, without computing a week's windows.</summary>
    public (List<FishingSpotInfo> Spots, string? Blocker) FishLocations(GatherData data, FishInfo fish)
    {
        var level = JobLevel(FishAccess.Fisher);
        var spots = level <= 0 ? new List<FishingSpotInfo>() : fish.Spots.Select(data.Spot).OfType<FishingSpotInfo>()
            .Where(s => s.Spear == fish.Spear && SpotBlocker(data, s, level) == null)
            .OrderBy(s => s.Level).ThenBy(s => s.Id).ToList();
        return (spots, FishBlocker(data, fish, level, spots));
    }

    /// <summary>
    /// <see cref="FishAccess.SpotBlocker"/> with the reach check kept until the next rebuild: reading the teleport
    /// list is slow, and every fish of the plan asks about each of its spots when its outlook is refreshed.
    /// </summary>
    private string? SpotBlocker(GatherData data, FishingSpotInfo spot, int fisherLevel)
    {
        if (!FishAccess.OpenWorld(spot.TerritoryId)) return L("not in the open world");
        if (spot.Level > fisherLevel) return L($"needs Fisher level {spot.Level}");
        if (!CanReach(spot.TerritoryId))
            return noWay.TryGetValue(spot.TerritoryId, out var why) ? why : noWay[spot.TerritoryId] = FishAccess.NoWay(spot.TerritoryId);
        if (!FishAccess.HasPlaces(data, spot)) return spot.Spear ? L("no known node position") : L("no known place to stand");
        return null;
    }

    /// <summary>
    /// <see cref="FishAccess.Blocker"/> with the same checks in the same order, from the spots already found usable
    /// (<paramref name="usable"/>, with the kept reach check) instead of checking every spot's reach again.
    /// </summary>
    private string? FishBlocker(GatherData data, FishInfo fish, int fisherLevel, IReadOnlyList<FishingSpotInfo> usable)
    {
        if (fisherLevel <= 0) return L("Fisher isn't unlocked");
        if (!fish.Spear && fish.Bait == 0) return L("no known bait for it");
        if (fish.Ocean) return L("only caught on ocean fishing voyages");
        if (usable.Count == 0)
        {
            var spots = fish.Spots.Select(data.Spot).OfType<FishingSpotInfo>().Where(s => s.Spear == fish.Spear).ToList();
            if (spots.Count == 0) return L("no known fishing spot");
            // The easiest spot's reason says the most ("needs Fisher level 50" over "can't be reached").
            var best = spots.OrderBy(s => s.Level).First();
            var why = SpotBlocker(data, best, fisherLevel);
            var name = best.Name.Length > 0 ? best.Name : FishAccess.Zone(best.TerritoryId);
            return name.Length > 0 ? $"{name}: {why}" : why;
        }
        var missing = FishAccess.MissingActions(fish, fisherLevel);
        return missing.Count > 0 ? L($"needs {string.Join(L(" and "), missing)}") : null;
    }

    /// <summary>
    /// Why a run can't fish an item for this character now (no fishing data, level, reach, actions, no
    /// Fisher gearset), or null when it can. Framework thread.
    /// </summary>
    public string? FishProblem(uint itemId)
    {
        if (Outlook(itemId) is not { } o) return L("Provenance has no fishing data for it");
        if (o.Blocker != null) return o.Blocker;
        if (Services.ClientState.IsLoggedIn && GameState.BestGearset(FishAccess.Fisher) < 0) return L("no gearset saved for Fisher");
        return null;
    }

    /// <summary>The bait one catch of a fish uses up, by bait (worked out once per fish).</summary>
    public IReadOnlyList<(uint Bait, double PerCatch)> BaitPerCatch(uint fishId)
    {
        if (Catalog is not { } catalog) return Array.Empty<(uint, double)>();
        if (!baitPerCatch.TryGetValue(fishId, out var list))
            baitPerCatch[fishId] = list = catalog.Gather.Fish(fishId) is { } f ? BaitNeeds.PerCatch(f, catalog.Gather.Fish) : Array.Empty<(uint, double)>();
        // The fish's own bait (first) as the runs found it: same-tug fish can take much more of it than the data says.
        if (list.Count == 0 || !config().Timings.BaitUse.TryGetValue(fishId, out var seen) || catalog.Gather.Fish(fishId)?.Bait != list[0].Bait) return list;
        var adjusted = list.ToList();
        adjusted[0] = (list[0].Bait, BaitUse.Blend(list[0].PerCatch, seen));
        return adjusted;
    }

    /// <summary>
    /// An item a scrip exchange sells that the run can pay for now or earn the scrips for (Settings, Run: earn scrips
    /// when short), such as bait no gil vendor sells. Decided apart from the scrip budget, which only counts what's
    /// already on the plan.
    /// </summary>
    public bool CanBuyWithScrips(uint itemId)
    {
        if (Catalog is not { } catalog || !catalog.Sources(itemId).Has(Obtain.Exchange) || BookOffer(itemId) is not { } offer) return false;
        return GameState.CurrencyCount(offer.CurrencyItemId) >= offer.Cost || CanEarn(offer.CurrencyItemId, catalog);
    }

    /// <summary>
    /// A collectable this character can make or gather now pays this scrip, and the run may earn scrips (no planning here: this is asked
    /// while a plan is built).
    /// </summary>
    private bool CanEarn(uint currency, GameCatalog catalog)
        => config().Run.EarnScrips && Logic.Scrips.ScripPlanner.Candidates(currency, 1, catalog.Collectables, JobLevel, o => CanEarnWith(o, catalog)).Any();

    /// <summary>Fishing time one catch of a fish takes, in seconds (worked out once per fish; 0 without fish data).</summary>
    public double CatchSeconds(uint fishId)
    {
        if (catchSeconds.TryGetValue(fishId, out var known)) return known;
        if (Catalog is not { } catalog) return 0;
        var seconds = catalog.Gather.Fish(fishId) is { } fish ? BaitNeeds.SecondsPerCatch(fish, catalog.Gather.Fish) : 0;
        catchSeconds[fishId] = seconds;
        return seconds;
    }

    /// <summary>
    /// With buying bait off: a bait a fish needs that the bags hold none of (Versatile Lure in the bags counts
    /// when it may stand in), or null. With buying on, the plan's bait lines take care of it.
    /// </summary>
    public uint? BaitMissing(uint fishId)
    {
        var c = config();
        if (c.Fishing.BuyBait || !Services.ClientState.IsLoggedIn) return null;
        if (c.Fishing.VersatileLureFallback && GameState.BagCount(FishAccess.VersatileLure) > 0) return null;
        foreach (var (bait, _) in BaitPerCatch(fishId))
            if (GameState.BagCount(bait) == 0) return bait;
        return null;
    }

    /// <summary>Versatile Lure as the stand-in for bait no vendor sells, when the setting is on and it can be bought under the cap.</summary>
    private static uint LureStandIn(GameCatalog catalog, Configuration c)
    {
        if (!c.Fishing.VersatileLureFallback) return 0;
        var src = catalog.Sources(FishAccess.VersatileLure);
        var cap = c.Buying.VendorMaxPrice;
        return src.Has(Obtain.Vendor) && (cap == 0 || src.VendorPrice <= cap) ? FishAccess.VersatileLure : 0;
    }

    /// <summary>
    /// Where a bait no gil vendor sells is exchanged instead ("Sold for 2 White Gatherers' Scrips by the scrip
    /// exchange in Solution Nine, not for gil"), for the plan's reason; null until that is known, or when nowhere.
    /// </summary>
    private string? BaitSource(GameCatalog catalog, uint bait)
    {
        if (baitExchanges == null)
        {
            // Read once, in the background: the special shop sheets are big.
            var baits = catalog.Gather.AllFish.Select(f => f.Bait).Where(b => b != 0 && catalog.Vendors.All(b).Count == 0).ToHashSet();
            baitExchanges = Task.Run(() => ExchangeIndex.Build((IReadOnlySet<uint>)baits, VendorIndex.LoadPositions()));
        }
        if (!baitExchanges.IsCompletedSuccessfully) return null;
        var offers = baitExchanges.Result.For(bait);
        if (offers.Count == 0) return null;
        var byCost = offers.OrderBy(o => o.Cost).ToList();
        var offer = byCost.FirstOrDefault(o => ShopAccess.Lock(o.Gate) == null && CanReach(o.TerritoryId)) ?? byCost.FirstOrDefault(o => CanReach(o.TerritoryId)) ?? byCost[0];
        return L($"Sold for {offer.Cost:N0} {offer.CurrencyName} by {offer.Who} in {offer.PlaceName}, not for gil");
    }

    /// <summary>The estimate's view of fish: catch time from the fish data, windows from the outlook.</summary>
    private FishInputs FishInputsFor()
        => new(id => Outlook(id) is { } o ? new FishTime(CatchSeconds(id), o.Windows) : null, GameState.ScheduleNow);

    /// <summary>"18:00–06:00 ET in Fog or Rain after Clear Skies": when a fish bites; "" for fish that bite any time.</summary>
    public static string BiteRule(FishInfo fish) => Rule(fish, Array.Empty<FishInfo>()).Text;

    /// <summary>
    /// When a fish can be caught, in words: its own hours and weather (<see cref="BiteRule"/>), and those it has none of
    /// from <paramref name="links"/>, the links of its mooch chain that keep some (<see cref="CatchTimes.Links"/>): it's
    /// only caught while they bite. Nautilus bites any time, but only mooched from a Fullmoon Sardine: "18:00–06:00 ET".
    /// </summary>
    public static BiteRuleText Rule(FishInfo fish, IReadOnlyList<FishInfo> links)
    {
        // Each part from the fish itself, else from the first link that keeps one.
        FishInfo? Of(Func<FishInfo, bool> keeps) => keeps(fish) ? fish : links.FirstOrDefault(keeps);
        var hours = Of(f => f.Window is { On: > 0, Off: > 0 });
        var weather = Of(f => f.Weather.Count > 0);
        var previous = Of(f => f.PreviousWeather.Count > 0);
        var parts = new List<string>(3);
        if (hours?.Window is { } w) parts.Add(FishWindow.FormatHours(w.Shift, w.On));
        if (weather != null) parts.Add(L($"in {WeatherNames(weather.Weather)}"));
        if (previous != null) parts.Add(L($"after {WeatherNames(previous.PreviousWeather)}"));
        var from = new[] { hours, weather, previous }.OfType<FishInfo>().Where(f => f.ItemId != fish.ItemId).DistinctBy(f => f.ItemId).ToList();
        return new BiteRuleText(string.Join(" ", parts), hours != null, weather != null || previous != null, from);
    }

    /// <summary>"Fog", "Fog or Rain", "Fog, Rain or Showers" in the client's language.</summary>
    public static string WeatherNames(IReadOnlyList<uint> weathers)
    {
        var sheet = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Weather>();
        var names = weathers.Select(id => sheet.GetRowOrDefault(id)?.Name.ExtractText() is { Length: > 0 } n ? n : L($"weather {id}")).Distinct().ToList();
        return names.Count <= 1 ? string.Join("", names) : L($"{string.Join(", ", names.Take(names.Count - 1))} or {names[^1]}");
    }

    private readonly Dictionary<uint, bool> reachable = new();
    /// <summary>Why a zone can't be reached, kept as long as <see cref="reachable"/>.</summary>
    private readonly Dictionary<uint, string> noWay = new();

    private bool CanReach(uint territory)
        => reachable.TryGetValue(territory, out var ok) ? ok : reachable[territory] = Teleporter.CanReach(territory);

    private readonly Dictionary<uint, long> tripCosts = new();
    /// <summary>The teleport list the costs in <see cref="tripCosts"/> are read from.</summary>
    private List<Teleporter.Destination> tripList = new();
    private uint tripCostsFrom;
    private DateTime tripCostsUntil;

    /// <summary>
    /// What getting to an area costs from where the character stands (see <see cref="Teleporter.TripCost"/>), kept
    /// for a few seconds and until the character changes areas: it reads the teleport list, and the plan page asks
    /// every frame.
    /// </summary>
    private long TripCost(uint territory)
    {
        var here = (uint)Services.ClientState.TerritoryType;
        if (here != tripCostsFrom || DateTime.UtcNow > tripCostsUntil)
        {
            tripCosts.Clear();
            tripList = Teleporter.Unlocked();
            tripCostsFrom = here;
            tripCostsUntil = DateTime.UtcNow.AddSeconds(5);
        }
        return tripCosts.TryGetValue(territory, out var cost) ? cost : tripCosts[territory] = Teleporter.TripCost(territory, tripList) ?? long.MaxValue;
    }

    private bool Reachable(ExchangeOffer offer) => offer.DestinationOpen?.Invoke() ?? CanReach(offer.TerritoryId);

    /// <summary>
    /// The exchange to buy a book, tome or material at: one open to the character that it can reach, cheapest first, then the one
    /// the trip costs the least to from here (this area or city first, then the cheapest teleport), then cities
    /// before outlying zones. Null when no such exchange sells it.
    /// </summary>
    public ExchangeOffer? BookOffer(uint itemId) => BestOffer(itemId, _ => true);

    /// <summary>
    /// Another exchange that sells the same thing for the same price, chosen the same way, for one that can't be bought at; never an
    /// expedition's. Null when there is none.
    /// </summary>
    public ExchangeOffer? OtherExchange(ExchangeOffer offer, IReadOnlySet<uint> leaveOut)
        => BestOffer(offer.ItemId, o => !leaveOut.Contains(o.NpcId) && o.StartTrip == null && !o.ExactMenu && o.Price == offer.Price);

    private ExchangeOffer? BestOffer(uint itemId, Func<ExchangeOffer, bool> fits)
    {
        var catalog = Catalog;
        if (catalog == null) return null;
        // Prices in different currencies don't compare: first what you can pay now, then a scrip the
        // run can earn with collectables, then the most of the price you already have; cheapest within that.
        return catalog.Exchanges.For(itemId).Where(o => fits(o) && ShopAccess.Lock(o.Gate) == null && Reachable(o))
            .OrderByDescending(o => GameState.CurrencyCount(o.CurrencyItemId) >= o.Cost)
            .ThenByDescending(o => catalog.EarnableCurrencies.Contains(o.CurrencyItemId))
            .ThenByDescending(o => Math.Min(1.0, GameState.CurrencyCount(o.CurrencyItemId) / (double)Math.Max(1, o.Cost)))
            .ThenBy(o => o.Cost)
            // A dedicated exchange (one or two things on offer) opens straight away; among those the trip decides.
            .ThenBy(o => o.NpcEntries <= 2 ? 0 : 1)
            .ThenByDescending(o => o.TerritoryId == Services.ClientState.TerritoryType)
            .ThenBy(o => TripCost(o.TerritoryId))
            .ThenBy(o => o.NpcEntries)
            .ThenBy(o => Services.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(o.TerritoryId)?.TerritoryIntendedUse.RowId == 0 ? 0 : 1)
            .FirstOrDefault();
    }

    /// <summary>
    /// Of the exchanges that sell an item when <see cref="BookOffer"/> has none, the one to tell the player about: one the
    /// character can reach, with the quest or achievement it still asks for, else one it can't reach (with null).
    /// </summary>
    private (ExchangeOffer Offer, string? Needs) ClosedOffer(IReadOnlyList<ExchangeOffer> all)
    {
        var offer = all.OrderByDescending(Reachable).ThenBy(o => o.Cost).First();
        return (offer, Reachable(offer) && ShopAccess.Lock(offer.Gate) is { } closed ? ShopAccess.Needs(closed) : null);
    }

    /// <summary>
    /// Why a run can't get this master book or folklore tome by itself (not sold at an exchange open to it that it can reach, or
    /// sold for something it can't earn), or null when it can: bought with what you have, or with scrips it earns.
    /// </summary>
    public string? BookBlocker(uint itemId)
    {
        var catalog = Catalog;
        if (catalog == null) return L("the game data isn't read yet");
        var all = catalog.Exchanges.For(itemId);
        if (all.Count == 0) return L("not sold at a scrip or token exchange");
        if (BookOffer(itemId) is not { } offer)
        {
            var (any, needs) = ClosedOffer(all);
            return needs != null
                ? L($"sold by {any.Who} in {any.PlaceName}, which needs {needs} first")
                : L($"sold by {any.Who} in {any.PlaceName}, which you can't teleport to yet");
        }
        if (GameState.CurrencyCount(offer.CurrencyItemId) >= offer.Cost) return null;
        if (!catalog.Collectables.Any(c => c.Currency == offer.CurrencyItemId))
            return L($"sold for {offer.Cost:N0} {offer.CurrencyName}, which a run can't earn");
        if (ShopAccess.Lock(catalog.AppraiserGate) is { } closed)
            return L($"costs {offer.Cost:N0} {offer.CurrencyName}; earning them with collectables needs {ShopAccess.Needs(closed)} first");
        if (!config().Run.EarnScrips)
            return L($"costs {offer.Cost:N0} {offer.CurrencyName}; turn on \"Earn scrips when short\" in Settings to have the run earn them");
        return null;
    }

    /// <summary>What the planner shows for a book that isn't in the bags: bought by the run, or why not.</summary>
    private BookPurchase? BuyBook(uint itemId)
    {
        var catalog = Catalog;
        if (catalog == null || !Services.ClientState.IsLoggedIn) return null;
        var all = catalog.Exchanges.For(itemId);
        if (all.Count == 0) return null;
        if (BookOffer(itemId) is not { } offer)
        {
            var (any, needs) = ClosedOffer(all);
            return new BookPurchase(false, needs != null
                ? L($"Sold for {any.Cost:N0} {any.CurrencyName} by {any.Who} in {any.PlaceName}, which needs {needs} first")
                : L($"Sold for {any.Cost:N0} {any.CurrencyName} by {any.Who} in {any.PlaceName}, which you can't teleport to yet"));
        }
        var have = GameState.CurrencyCount(offer.CurrencyItemId);
        if (scripBudget.BuyNow.ContainsKey(itemId))
            return new BookPurchase(true, L($"The run buys it for {offer.Cost:N0} {offer.CurrencyName} from {offer.Who} in {offer.PlaceName} (you have {have:N0})"));
        if (earning.TryGetValue(offer.CurrencyItemId, out var pool))
        {
            // Earned in rounds: each round of collectables fills the scrips up to the cap, then books are bought.
            var rounds = RoundsNote(pool);
            return new BookPurchase(true, L($"Costs {offer.Cost:N0} {offer.CurrencyName} (you have {have:N0}); the run earns them with {EarnedWith(pool, catalog)}{rounds}, then buys it from {offer.Who} in {offer.PlaceName}"));
        }
        var why = have >= offer.Cost ? L($"your {have:N0} go to the cheaper purchases first") : L($"you have {have:N0}");
        return new BookPurchase(false, L($"Costs {offer.Cost:N0} {offer.CurrencyName} from {offer.Who} in {offer.PlaceName}; {why}") + WhyNotEarned(offer, catalog));
    }

    /// <summary>
    /// What the planner shows for an item sold at a scrip exchange: bought by the run (with the scrips at hand, or
    /// earned with collectables first), or why not.
    /// </summary>
    private BookPurchase? BuyExchange(uint itemId, int amount)
    {
        var catalog = Catalog;
        if (catalog == null || !Services.ClientState.IsLoggedIn) return null;
        var all = catalog.Exchanges.For(itemId);
        if (all.Count == 0) return null;
        if (BookOffer(itemId) is not { } offer)
        {
            var (any, needs) = ClosedOffer(all);
            return new BookPurchase(false, needs != null
                ? L($"Sold for {any.Cost:N0} {any.CurrencyName} each by {any.Who} in {any.PlaceName}, which needs {needs} first")
                : L($"Sold for {any.Cost:N0} {any.CurrencyName} each by {any.Who} in {any.PlaceName}, which you can't teleport to yet"));
        }
        var have = GameState.CurrencyCount(offer.CurrencyItemId);
        var each = offer.Units > 1 ? L($"{offer.Cost:N0} {offer.CurrencyName} per {offer.Units}") : L($"{offer.Cost:N0} {offer.CurrencyName} each");
        var total = CostAt(offer, amount).Spend;
        var where = L($"{offer.Who} in {offer.PlaceName}");
        var now = scripBudget.BuyNow.GetValueOrDefault(itemId);
        if (now >= amount)
            return new BookPurchase(true, L($"The run buys {amount:N0} for {each} from {where} ({total:N0} of your {have:N0})"));
        if (earning.TryGetValue(offer.CurrencyItemId, out var pool))
        {
            var rounds = RoundsNote(pool);
            var first = now > 0 ? L($"buys {now:N0} with what you have, ") : "";
            return new BookPurchase(true, L($"{Capital(each)}, {total:N0} for {amount:N0} (you have {have:N0}): the run {first}earns the rest with {EarnedWith(pool, catalog)}{rounds}, then buys them from {where}"));
        }
        if (!catalog.Collectables.Any(c => c.Currency == offer.CurrencyItemId))
            return new BookPurchase(false, L($"Sold for {each} by {where}. You have {have:N0}. Obtain the remaining currency before starting this order."));
        var why = have >= total ? L($"your {have:N0} go to the cheaper purchases first") : L($"you have {have:N0}");
        return new BookPurchase(false, L($"{Capital(each)} from {where}, {total:N0} for {amount:N0}; {why}") + WhyNotEarned(offer, catalog));
    }

    /// <summary>What a price says besides when the run won't earn the scrips: the quest the appraisers ask for, or the setting that is off.</summary>
    private string WhyNotEarned(ExchangeOffer offer, GameCatalog catalog)
        => catalog.EarnableCurrencies.Contains(offer.CurrencyItemId) && ShopAccess.Lock(catalog.AppraiserGate) is { } closed
            ? L($". Earning them with collectables needs {ShopAccess.Needs(closed)} first")
            : config().Run.EarnScrips ? "" : L(". Turn on \"Earn scrips when short\" in Settings to have the run earn them");

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>"Rarefied Ore, Rarefied Sand or Rarefied Log": the kinds a round gathers or makes (those only in the bags are just turned in).</summary>
    public static string EarnedWith(Logic.Scrips.ScripPool pool, GameCatalog catalog)
    {
        var names = pool.Kinds.Where(k => k.Count > 0 || pool.Kinds.All(x => x.Count == 0)).Select(k => catalog.ItemName(k.Option.ItemId)).ToList();
        return names.Count <= 1 ? string.Join("", names) : string.Join(", ", names.Take(names.Count - 1)) + L(" or ") + names[^1];
    }

    /// <summary>Why buying with these scrips takes several rounds, or "" when one round does it.</summary>
    private string RoundsNote(Logic.Scrips.ScripPool pool)
    {
        var cap = ScripCap(pool.Currency);
        if (ScripSpend(pool.Currency) > cap) return L($" over several rounds (scrips stop at {cap:N0})");
        return pool.CutByBags ? L(" over several rounds (each collectable takes a bag slot of its own)") : "";
    }

    /// <summary>Everything the order still buys at exchanges, at the exchange the run would use: books and materials.</summary>
    internal IEnumerable<Logic.Scrips.ScripCost> ScripCosts()
    {
        // A book with no purchase is never bought here (one in the saddlebag is moved by the player instead).
        foreach (var l in Plan.Learn.Where(l => l.Remaining > 0 && l.Purchase != null))
            if (BookOffer(l.ItemId) is { } o) yield return CostAt(o, 1);
        foreach (var l in Plan.Lines.Where(l => l.Supply == Supply.Exchange && l.Remaining > 0))
            if (BookOffer(l.ItemId) is { } o) yield return CostAt(o, l.Remaining);
    }

    /// <summary><paramref name="amount"/> items at an offer, priced per purchase (an offer may sell a bundle of several).</summary>
    private static Logic.Scrips.ScripCost CostAt(ExchangeOffer o, int amount)
        => new(o.ItemId, o.CurrencyItemId, o.Cost, amount, (int)Math.Max(1u, o.Units));

    /// <summary>The price of the cheapest book or material the run still buys with this currency (0: none), as the book stop buys.</summary>
    public int CheapestScripBuy(uint currency)
    {
        var cheapest = 0;
        var items = Plan.Learn.Where(l => l.Remaining > 0 && l.WillBuy)
            .Concat(Plan.Lines.Where(l => l.Supply == Supply.Exchange && l.Remaining > 0 && l.WillBuy));
        foreach (var l in items)
            if (BookOffer(l.ItemId) is { } o && o.CurrencyItemId == currency && o.Cost > 0 && (cheapest == 0 || o.Cost < cheapest))
                cheapest = o.Cost;
        return cheapest;
    }

    /// <summary>What the order buys with this currency costs more than a character can hold: it earns and buys in rounds.</summary>
    public bool OverScripCap(uint currency) => ScripSpend(currency) > ScripCap(currency);

    /// <summary>What every book and material still to buy costs in one currency.</summary>
    private long ScripSpend(uint currency) => ScripCosts().Where(c => c.Currency == currency).Sum(c => c.Spend);

    /// <summary>The most of a currency a character can hold (4,000 for scrips); unlimited when the sheet has no cap.</summary>
    public static int ScripCap(uint currency)
        => Services.Data.GetExcelSheet<Item>().GetRowOrDefault(currency)?.StackSize is > 1 and var cap ? (int)cap : int.MaxValue;

    /// <summary>
    /// Null when the item isn't a master book or folklore tome; otherwise whether the character has learned it
    /// (a book on the order is read, not made).
    /// </summary>
    public static bool? BookLearned(uint itemId, GameCatalog catalog)
    {
        if (catalog.MasterBooks.FirstOrDefault(b => b.ItemId == itemId) is { } book) return IsBookLearned(book.Id);
        if (catalog.FolkloreTomes.Any(t => t.ItemId == itemId)) return HasTome(itemId);
        return null;
    }

    /// <summary>
    /// Rotation length for a recipe at the stats from the last character check. Asks Raphael in the
    /// background the first time; null until it has answered (or when the character isn't checked).
    /// </summary>
    private int? Steps(RecipeInfo recipe, bool hq)
    {
        if (Request(recipe, hq) is not { } request || raphael.Solve(request) is not { IsCompletedSuccessfully: true } task)
            return null;
        var solution = task.Result;
        var expert = recipe.Expert && config().Crafting.ExpertRiskEnabled
            && CraftGoal.UseExpert(recipe, solution, CraftActions.ConditionMask(recipe.RecipeId));
        return ExpertStrategy.PlannedActions(solution, expert);
    }

    /// <summary>Raphael's "no rotation" answer for a recipe at the checked stats; null when fine or not answered yet.</summary>
    private string? RotationProblem(RecipeInfo recipe, bool hq)
    {
        if (Request(recipe, hq) is not { } r) return null;
        var task = raphael.Solve(r);
        return task.IsFaulted && task.Exception?.GetBaseException() is InvalidOperationException e ? e.Message.TrimEnd('.') + "." : null;
    }

    /// <summary>
    /// For an HQ craft whose best rotation falls short of the recipe's most quality: how often it comes out HQ, estimated with
    /// the Good and Excellent steps that come along (and the reactions to them when that setting is on). Uses the line's own
    /// rotation (<see cref="Request"/>), once it's worked out. Null when it reaches the most quality or isn't worked out yet;
    /// until the HQ chance is, the plain note. While a run is crafting, the note it had.
    /// </summary>
    private string? QualityNote(RecipeInfo recipe)
    {
        if (RunCrafting?.Invoke() == true) return qualityNotes.GetValueOrDefault(recipe.RecipeId);
        var note = NewQualityNote(recipe);
        qualityNotes[recipe.RecipeId] = note;
        return note;
    }

    private string? NewQualityNote(RecipeInfo recipe)
    {
        if (recipe.Expert || Request(recipe, true) is not { } request) return null;
        var task = raphael.Solve(request);
        if (!task.IsCompletedSuccessfully || task.Result is not { FinalQuality: >= 0, MaxQuality: > 0 } solution) return null;
        var missing = Catalog is { } catalog ? MissingConsumables(catalog, config()) : "";
        var them = missing.Contains(L(" and "), StringComparison.Ordinal) ? L("them") : L("it");
        if (solution.ReachesMax)
            return missing.Length == 0 ? null
                : L($"The best rotation reaches full quality with {missing} as picked on the Character page, but you have none in your bags: the crafter goes without {them} and may fall short.");
        var head = L($"The best rotation reaches {solution.FinalQuality:N0} of {solution.MaxQuality:N0} quality");
        var estimate = CraftActions.NormalConditions(recipe.RecipeId) ? raphael.HqEstimateFor(request, solution,
            config().Crafting.ReactToConditions, CraftActions.EnhancedGood(Profile?.Job(recipe.Job.ClassJobId()))) : null;
        var note = estimate is { } e
            ? L($"{head}. Estimated with the Good and Excellent steps that come along: {HqChance.Describe(e.HqPercent, config().Crafting.ReactToConditions && raphael.Server.Works)}.")
            : L($"{head}, so it comes out HQ only sometimes.");
        return missing.Length == 0 ? note
            : L($"{note} This counts {missing} as picked on the Character page, but you have none in your bags: without {them} the crafter reaches less.");
    }

    /// <summary>
    /// The rotation request for a recipe at the stats from the last character check. An HQ one is planned as the run will
    /// craft it: with the food and medicine picked on the Character page (in the bags or not), the HQ ingredients the plan makes or you have, and
    /// specialist actions only with enough Crafter's Delineations. Kept as it was while a run is under way.
    /// </summary>
    private RaphaelRequest? Request(RecipeInfo recipe, bool hq)
    {
        var job = Profile?.Job(recipe.Job.ClassJobId());
        if (job == null || job.Source == StatSource.None || job.Stats.Length < 3 || job.Level <= 0) return null;
        var cfg = config();
        var specialist = cfg.Crafting.UseSpecialistActions && job.Specialist
            && ((stockSource ?? this).hasDelineations || hq && !Services.ClientState.IsLoggedIn);
        if (!hq)
            return new RaphaelRequest(recipe.RecipeId, job.Level, job.Stats[0], job.Stats[1], job.Stats[2], job.Manipulation,
                recipe.RequiredQuality > 0 && specialist, CraftGoal.Target(recipe, hq));
        if (RunActive?.Invoke() == true && hqRequests.TryGetValue(recipe.RecipeId, out var kept)) return kept;
        var stats = Catalog is { } catalog ? CraftStats(job.Stats, catalog, cfg) : job.Stats;
        var hqIn = recipe.Ingredients.Where(i => !Items.IsCrystal(i.ItemId) && GameState.CanBeHq(i.ItemId))
            .Select(i => Plan.CraftSteps.Any(l => l.ItemId == i.ItemId && l.Hq) ? i.Amount : Math.Min(i.Amount, ownedHq.GetValueOrDefault(i.ItemId)))
            .ToArray();
        var request = new RaphaelRequest(recipe.RecipeId, job.Level, stats[0], stats[1], stats[2], job.Manipulation, specialist, null, hqIn);
        hqRequests[recipe.RecipeId] = request;
        return request;
    }

    /// <summary>
    /// Gearset stats plus the crafting food and medicine picked on the Character page, in the quality picked, whether or not
    /// they're in the bags (the note says so when they aren't: <see cref="MissingConsumables"/>).
    /// </summary>
    private static int[] CraftStats(int[] stats, GameCatalog catalog, Configuration cfg, bool inBagsOnly = false)
    {
        var result = (int[])stats.Clone();
        var (food, medicine) = cfg.Consumables.For(Discipline.Hand);
        foreach (var choice in new[] { food, medicine })
        {
            if (choice.ItemId == 0 || catalog.Consumable(choice.ItemId) is not { } info) continue;
            if (inBagsOnly && Reservations.Free(cfg, choice.ItemId, choice.Hq) == 0) continue;
            var bonus = info.Bonus(stats, choice.Hq);
            for (var i = 0; i < 3 && i < result.Length; i++) result[i] += bonus[i];
        }
        return result;
    }

    /// <summary>Preview a collectable before sourcing its ingredients. Assume ordinary inputs and only supplies on hand.</summary>
    public Task<RaphaelSolution>? CollectableRotation(RecipeInfo recipe, int quality)
        => PreviewRequest(new(recipe, CraftGoal.Target(recipe, false, quality))) is { } request ? raphael.Solve(request) : null;

    internal FloorCheck CheckFloors(CraftFloors floors)
    {
        return floors.CheckCurrent(DateTime.UtcNow, PreviewRequest, request => raphael.Solve(request),
            CraftActions.ConditionMask, config().Crafting.ExpertRiskEnabled);
    }

    private RaphaelRequest? PreviewRequest(CraftFloor floor)
    {
        var recipe = floor.Recipe;
        if (Catalog is not { } catalog || Profile?.Job(recipe.Job.ClassJobId()) is not
            { Source: not StatSource.None, Stats.Length: >= 3, Level: > 0 } job) return null;
        var cfg = config();
        var stats = floor.Supplies ? CraftStats(job.Stats, catalog, cfg, inBagsOnly: true) : job.Stats;
        var needs = catalog.NeedsFor(recipe);
        if (needs.Specialist && !job.Specialist || job.Source != StatSource.GearOnly &&
            (stats[0] < needs.Craftsmanship || stats[1] < needs.Control)) return null;
        var specialist = !floor.Cosmic && cfg.Crafting.UseSpecialistActions && job.Specialist && GameState.Delineations >= 2;
        return new RaphaelRequest(recipe.RecipeId, job.Level, stats[0], stats[1], stats[2], job.Manipulation,
            specialist, floor.Target, SteadyHand: floor.SteadyHand);
    }

    /// <summary>
    /// The crafting food and medicine picked that the bags don't hold in the quality picked ("Mate Cookie (HQ) and
    /// Grade 2 Gemdraught of Craftsmanship"), empty when all are there. The crafter uses only what's in the bags.
    /// </summary>
    internal static string MissingConsumables(GameCatalog catalog, Configuration cfg, Discipline discipline = Discipline.Hand)
    {
        var (food, medicine) = cfg.Consumables.For(discipline);
        var missing = new List<string>();
        foreach (var choice in new[] { food, medicine })
        {
            if (choice.ItemId == 0 || catalog.Consumable(choice.ItemId) == null) continue;
            if (Reservations.Free(cfg, choice.ItemId, choice.Hq) > 0) continue;
            missing.Add(catalog.ItemName(choice.ItemId) + (choice.Hq ? L(" (HQ)") : ""));
        }
        return string.Join(L(" and "), missing);
    }

    /// <summary>For the estimate: items that only come as collectables, the gatherer's GP, the cordials in the bags.</summary>
    private CollectableInputs CollectableInputsFor(Configuration cfg)
    {
        var catalog = Catalog;
        var profile = Profile;
        int MaxGp(uint itemId)
            => catalog?.GatherNeedsFor(itemId, JobLevel) is { } g && profile?.Job(g.ClassJobId) is { Stats.Length: >= 3 } js ? js.Stats[2] : 0;
        var cordials = cfg.Run.UseCordials ? Cordials.InBags() : new List<Logic.Gathering.Cordial>();
        return new CollectableInputs(GameState.GatheredAsCollectable, MaxGp, cordials, cfg.Run.WaitForCollectableGp);
    }

    /// <summary>Time for one craft of a recipe, from the rotation length when known.</summary>
    public TimeSpan PerCraft(RecipeInfo recipe, bool hq)
    {
        var t = config().Timings;
        var steps = Steps(recipe, hq) ?? Estimator.TypicalSteps(recipe, hq);
        return TimeSpan.FromSeconds(steps * t.SecondsPerAction + t.SecondsBetweenCrafts);
    }

    /// <summary>The logged-in character's last check, if any.</summary>
    public CharacterProfile? Profile
        => Services.PlayerState.IsLoaded && config().Characters.TryGetValue(Services.PlayerState.ContentId, out var p) ? p : null;

    /// <summary>Reads gearsets, stats, master books and folklore tomes now and stores them. Framework thread.</summary>
    public CharacterProfile? CheckCharacter()
    {
        var catalog = Catalog;
        if (catalog == null) return null;
        var profile = CharacterReader.Read(catalog, Profile);
        if (profile == null) return null;
        // The materia in the bags at the same moment as the gear, for the materia helper's shopping list.
        RefreshStock();
        profile.MateriaAtCheck = catalog.MeldMateriaFor(Discipline.Hand).Concat(catalog.MeldMateriaFor(Discipline.Land))
            .Select(m => m.ItemId).Distinct().Where(id => owned.GetValueOrDefault(id) > 0).ToDictionary(id => id, id => owned[id]);
        var c = config();
        CancelMeldPlan();
        c.Characters[profile.ContentId] = profile;
        c.Save();
        dirty = true;
        return profile;
    }

    /// <summary>Live level check, so a level-up counts at once.</summary>
    private static string? RecipeBlocker(RecipeInfo recipe)
    {
        if (!Services.PlayerState.IsLoaded) return null;
        var level = JobLevel(recipe.Job);
        if (level == 0) return L($"Needs {recipe.Job}, which this character hasn't unlocked");
        if (level < recipe.Level) return L($"Needs {recipe.Job} level {recipe.Level}; yours is {level}");
        return null;
    }

    /// <summary>The master book item a recipe needs and the character hasn't learned, or 0. Live check.</summary>
    private static uint MissingBook(RecipeInfo recipe, GameCatalog catalog)
        => recipe.MasterBook != 0 && !IsBookLearned(recipe.MasterBook) ? catalog.MasterBookItem(recipe.MasterBook) : 0;

    public static unsafe bool IsBookLearned(uint secretRecipeBook)
    {
        if (!Services.PlayerState.IsLoaded) return true;
        var ps = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
        return ps == null || ps->IsSecretRecipeBookUnlocked(secretRecipeBook);
    }

    /// <summary>
    /// What the Browse search asks about the character, live: job levels (kept for this one search; job 0, a monster
    /// drop's, is the combat job picked in Settings), learned master books and folklore tomes, and specialists from the
    /// last character check.
    /// </summary>
    public BrowseCharacter BrowseCharacter()
    {
        var levels = new Dictionary<uint, int>();
        var tomes = new Dictionary<uint, bool>();
        var profile = Profile;
        var combat = config().Combat.ClassJob;
        return new BrowseCharacter(
            job => levels.TryGetValue(job, out var l) ? l : levels[job] = job == 0 ? (combat == 0 ? 0 : JobLevel(combat)) : JobLevel(job),
            IsBookLearned,
            tome => tomes.TryGetValue(tome, out var t) ? t : tomes[tome] = HasTome(tome),
            job => profile?.Job(job)?.Specialist == true);
    }

    private static bool HasTome(uint tomeItem)
        => !Services.PlayerState.IsLoaded || ItemUnlocks.IsLearned(tomeItem);

    /// <summary>Among several recipes for one item, take one the character can craft now on its best-levelled job.</summary>
    private static RecipeInfo? ChooseRecipe(IReadOnlyList<RecipeInfo> recipes)
    {
        var usable = recipes.Where(r => JobLevel(r.Job) >= r.Level).ToList();
        return usable.Count > 0
            ? usable.OrderByDescending(r => JobLevel(r.Job)).ThenBy(r => r.RecipeId).First()
            : recipes.OrderBy(r => r.Level).ThenBy(r => r.RecipeId).First();
    }

    public static int JobLevel(Job job) => JobLevel(job.ClassJobId());

    /// <summary>Level of any job by ClassJob row (0 when not unlocked or not logged in).</summary>
    public static int JobLevel(uint classJobId)
    {
        if (!Services.PlayerState.IsLoaded) return 0;
        var row = Services.Data.GetExcelSheet<ClassJob>().GetRowOrDefault(classJobId);
        return row is { } cj ? Services.PlayerState.GetClassJobLevel(cj) : 0;
    }

    public static async Task<string> FetchAsync(string url, CancellationToken ct)
    {
        // Firestore puts its error JSON in non-2xx bodies; the parser reports it, so always return the body.
        using var response = await Http.GetAsync(url, ct).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private static bool SameCounts(IReadOnlyDictionary<uint, int> a, IReadOnlyDictionary<uint, int> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in a)
            if (!b.TryGetValue(k, out var w) || w != v) return false;
        return true;
    }

    private readonly object meldLock = new();
    private CancellationTokenSource? meldCancellation;
    private Task<MeldPlan>? meldPlan;
    private JobStats? meldJob;
    private MeldStats meldTargets;
    private long meldBudget;

    /// <summary>The search uses only the last character check and immutable catalogue data, away from the game thread.</summary>
    public Task<MeldPlan> MeldPlanFor(CharacterProfile profile, JobStats job, MeldStats targets, GameCatalog catalog, long budget)
    {
        lock (meldLock)
        {
            if (ReferenceEquals(meldJob, job) && meldTargets == targets && meldBudget == budget && meldPlan != null) return meldPlan;
            CancelMeldPlan();
            meldJob = job;
            meldTargets = targets;
            meldBudget = budget;
            meldCancellation = new();
            var token = meldCancellation.Token;
            var before = job.BaselineForMelds().Stats;
            var choices = catalog.MeldMateriaFor(ClassJobs.Of(job.ClassJobId));
            var pieces = job.MeldGear!;
            meldPlan = Task.Run(() => MeldPlanner.Build(job.ClassJobId, before, pieces, choices, targets, token, catalog.MeldGoals(job, profile), budget), token);
            return meldPlan;
        }
    }

    public void CancelMeldPlan()
    {
        lock (meldLock)
        {
            meldCancellation?.Cancel();
            meldCancellation?.Dispose();
            meldCancellation = null;
            meldPlan = null;
            meldJob = null;
        }
    }

    public void Dispose()
    {
        CancelMeldPlan();
        if (stockSource != null) return;
        Services.ClientState.ClassJobChanged -= OnClassJobChanged;
        Services.ClientState.LevelChanged -= OnLevelChanged;
        Services.ClientState.Login -= OnLogin;
        Services.ClientState.Logout -= OnLogout;
    }
}
