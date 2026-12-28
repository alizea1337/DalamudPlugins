using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Quests;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using Provenance.Core.Workers.Gathering;
using Provenance.Modules.Deliveries.Data;
using Provenance.Modules.Deliveries.Game;
using Provenance.Modules.Deliveries.Logic;
using Deliver = Provenance.Modules.Deliveries.Game.Deliveries;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Deliveries.Run;

/// <summary>
/// The custom-delivery run: plan the week's deliveries, make what isn't in the bags yet (components bought next to the
/// client, crafted, gathered), then one tour through the clients handing everything in. A rank-up changes a client's
/// requests, so after the tour the run plans again while deliveries are left. Ticked on the framework thread.
/// </summary>
internal sealed unsafe class DeliveryRun : IActivity
{
    private enum Step { Idle, Planning, Buy, Craft, Gather, CompareRoutes, Tour, Finished }
    private enum Visit { Travel, SwitchJob, Talk, Menu, Pick, Fill, After, Leave }

    /// <summary>Rounds of plan, make and tour (each after rank-ups changed what the clients ask for).</summary>
    private const int MaxRounds = 3;

    private readonly CoreContext core;
    private readonly DeliveriesModule module;
    private readonly Crafter crafter;
    private readonly Gatherer gatherer;
    private readonly Shopper shopper;
    /// <summary>Clients stand in houses and under roofs: the buildings rules are on.</summary>
    private readonly Travel travel = new() { RoofAware = true };
    private readonly RunLog log = new(keepRepeats: true);
    private readonly Dictionary<uint, int> aim = new();
    private readonly Dictionary<uint, int> want = new();

    private Step step = Step.Idle;
    private DateTime waitUntil;
    private DateTime deadline;
    private int tries;
    private readonly VendorSpending spending = new();
    private long startGil;
    private int round;
    private int deliveredThisRound;
    private string? stopReason;
    private DeliveryPlan plan = DeliveryPlan.Empty;
    private DeliveryGoal goal;
    /// <summary>The character, week and time the run started with (<see cref="CheckStillValid"/>).</summary>
    private DeliveryRunStart begun;
    /// <summary>The character whose titles the run works towards; null unless the goal is Achievements.</summary>
    private ulong? titleCharacter;
    private DateTime titleReadBy;
    /// <summary>Planning waits this long for the game's delivery data (a loading screen).</summary>
    private DateTime loadBy;
    private DateTime? waitingForTitleSince;
    private DeliveryTitleRounds titleRounds = new();
    private List<Purchase> purchases = new();
    private List<CraftJob> crafts = new();
    private List<GatherTarget> gathers = new();
    /// <summary>How many of each gathered item are still missing, for <see cref="Ahead"/>.</summary>
    private readonly Dictionary<uint, int> toGather = new();
    /// <summary>The round's hand-ins in the plan's order, with what can be made for them (the tour has its own list).</summary>
    private List<DeliveryTask> handIns = new();
    private HashSet<uint> deliveryItems = new();

    // The tour.
    private List<(PlannedDelivery Delivery, int Count)> tour = new();
    private int tourIndex;
    private DeliveryTour? routes;
    private uint tourZone;
    private Vector3 tourStart;
    private Visit visit;
    /// <summary>The clicks and the time it takes to get the client's delivery window open, for one hand-in.</summary>
    private readonly VendorTalkBudget talk = new();
    private readonly ArrivalLook arrival = new();
    private int deliveredHere;
    private int usedBefore;
    private int rankBefore;
    private (uint First, uint Second) handInRewards;
    /// <summary>Paused right now for a rank-up cutscene (Resume carries on in the hand-over's aftermath).</summary>
    private DeliveryCutsceneClock cutsceneClock = new();
    private DateTime RunNow => cutsceneClock.Now(DateTime.UtcNow);
    /// <summary>This hand-over already paused for its cutscene once.</summary>
    private bool cutsceneHandled;
    /// <summary>A rank-up was counted: wait out its cutscene, rewards and talk before going on.</summary>
    private bool rankedUp;
    private DateTime rankedAt;
    /// <summary>This hand-over's rank-up rewards were accepted.</summary>
    private bool rewardsAccepted;
    /// <summary>When the rewards window came up (accepted a moment later, as a person would).</summary>
    private DateTime rewardsSeen;
    /// <summary>The cutscene's state as last noted in the debug log ("" before one).</summary>
    private string cutsceneNoted = "";
    /// <summary>The "Skip cutscene?" menu since the hand-over: past a few tries, the step's own time limits take over.</summary>
    private SkipMenu skipMenu;
    private bool skipTold;
    private DateTime calmSince;
    private PendingAction? awaitingButton;
    /// <summary>When the hand-over was sent: its aftermath gets a few minutes at most, whatever plays.</summary>
    private DateTime handedAt;
    /// <summary>Leaving a client: windows close once the game is between script steps.</summary>
    private DateTime leaveBy;
    /// <summary>Since when the run holds still for a scene outside the hand-over (bounded).</summary>
    private DateTime sceneWaitSince;
    /// <summary>That wait ran out for this visit (noted once in the debug log).</summary>
    private bool sceneWaitOver;

    public DeliveryRun(CoreContext core, DeliveriesModule module)
    {
        this.core = core;
        this.module = module;
        crafter = new Crafter(core, Log);
        gatherer = new Gatherer(core, Log) { FallbackCollectability = id => aim.GetValueOrDefault(id) };
        shopper = new Shopper(core, Log, GilLeft, spending);
    }

    // ------------------------------------------------------------------ as an activity

    string IActivity.Name => "deliveries";
    string IActivity.BusyMessage => L("The custom deliveries are going; stop them first.");
    string? IActivity.StatusLine => Status;
    void IActivity.Stop(string? reason, bool problem, bool now) => Stop(reason, problem);
    void IActivity.Note(string text) => Log(text, true);

    /// <summary>Paused from outside (the character didn't stand up): as the Pause button, with the reason in the log.</summary>
    bool IActivity.PauseFor(string reason)
    {
        if (!Working) return false;
        Pause();
        if (!Paused && !Pausing) return false;
        Log(reason, true);
        return true;
    }
    bool IActivity.Pausable => !Stopping;
    /// <summary>Resumed from outside (another plugin over IPC): as the Resume button, with the reason in the log.</summary>
    bool IActivity.ResumeFor(string reason)
    {
        if (!Paused && !Pausing) return false;
        Resume();
        if (Paused || Pausing) return false;
        Log(reason, false);
        return true;
    }
    void IActivity.Unload() => Stop(L("Provenance was unloaded."), true);

    public bool Active => step is not (Step.Idle or Step.Finished);
    public bool PursuingTitles => Active && titleCharacter.HasValue;
    public bool Working => Active && !Paused;
    public bool Paused { get; private set; }
    public bool Pausing { get; private set; }
    /// <summary>Asked to stop: it stops once the item under way is finished.</summary>
    public bool Stopping => Active && stopReason != null;
    public string Status { get; private set; } = "";
    public string? Problem { get; private set; }
    public IReadOnlyList<CompactLine> Lines => log.Lines;
    /// <summary>Deliveries handed in since the run started.</summary>
    public int Delivered { get; private set; }
    /// <summary>Deliveries the current round plans.</summary>
    public int Planned => plan.Count;
    /// <summary>Deliveries handed in this round.</summary>
    public int DeliveredThisRound => deliveredThisRound;
    /// <summary>
    /// Skip cutscenes now: the run is on its tour and isn't set to pause for them. The whole tour, not only right after
    /// a hand-over: the game counts a rank-up before its cutscene starts.
    /// </summary>
    public bool SkipCutscenesNow => Working && step == Step.Tour && !Settings.PauseForCutscenes;

    /// <summary>The client being visited on the tour, when there is one.</summary>
    public DeliveryClient? Visiting => step == Step.Tour && tourIndex < tour.Count ? tour[tourIndex].Delivery.Client : null;
    /// <summary>
    /// What this round still has to do, the thing under way first; empty while it's being planned. For the windows: it
    /// reads nothing from the game.
    /// </summary>
    public IReadOnlyList<DeliveryTask> Ahead => step switch
    {
        Step.Buy => DeliveryAgenda.Ahead(DeliveryWork.Buy, RoundTasks()),
        Step.Craft => DeliveryAgenda.Ahead(DeliveryWork.Craft, RoundTasks()),
        Step.Gather => DeliveryAgenda.Ahead(DeliveryWork.Gather, RoundTasks()),
        Step.CompareRoutes or Step.Tour => DeliveryAgenda.Ahead(DeliveryWork.HandIn, RoundTasks()),
        _ => [],
    };

    private IEnumerable<DeliveryTask> RoundTasks()
    {
        if (step == Step.Buy)
            foreach (var p in shopper.Ahead) yield return new(DeliveryWork.Buy, p.ItemId, p.Amount, p.Offer.NpcName);
        if (step == Step.Craft)
        {
            if (crafter.Current is { } now) yield return new(DeliveryWork.Craft, now.Recipe.ItemId, now.Crafts - crafter.DoneThisRecipe);
            foreach (var c in crafter.Upcoming) yield return new(DeliveryWork.Craft, c.Recipe.ItemId, c.Crafts);
        }
        else foreach (var c in crafts) yield return new(DeliveryWork.Craft, c.Recipe.ItemId, c.Crafts);
        // The item being gathered leads: the gatherer picks its own order.
        foreach (var t in gathers.OrderBy(t => t.ItemId == gatherer.CurrentItem ? 0 : 1))
            yield return new(DeliveryWork.Gather, t.ItemId, toGather.GetValueOrDefault(t.ItemId));
        if (step is Step.CompareRoutes or Step.Tour)
            foreach (var (d, count) in tour.Skip(tourIndex)) yield return new(DeliveryWork.HandIn, d.Request.Item.ItemId, count, d.Client.Name);
        else foreach (var h in handIns) yield return h;
    }

    private DeliverySettings Settings => core.Config.Deliveries;
    private GameCatalog? Catalog => core.Plans.Catalog;

    // ------------------------------------------------------------------ start, stop, pause

    /// <summary>Starts the run; a reason when it can't.</summary>
    public string? Start()
    {
        if (Active) return null;
        if (core.Activities.Blocker(this, usesJournal: true) is { } busy) return busy;
        if (OtherPlugins.StartBlocker(lookFirst: true) is { } inTheWay) return inTheWay;
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null) return L("Log in first.");
        if (Navigator.CantMove is { } cantMove) return cantMove;
        if (Catalog?.Deliveries() is not { Clients.Count: > 0 }) return L("Still reading the game data.");
        if (!Deliver.Loaded) return L("The game hasn't sent your delivery data yet: open its client list once (Timers, then Custom Deliveries).");
        if (Deliver.Remaining == 0) return L("No deliveries left this week.");
        if (Raphael.ExecutablePath() == null) return L("Provenance's crafting solver (raphael-cli.exe) is missing next to it. Reinstalling Provenance brings it back.");

        if (!Services.PlayerState.IsLoaded || Services.PlayerState.ContentId == 0) return L("Waiting for your character data.");

        begun = new DeliveryRunStart(Services.PlayerState.ContentId, Deliver.WeekNumber, DateTime.UtcNow);
        titleCharacter = null;
        cutsceneClock = new();
        if (Settings.Goal == DeliveryGoal.Achievements)
        {
            titleCharacter = begun.Character;
            titleRounds = new();
        }
        core.Config.LastLoop = "deliveries";
        core.Config.Save();
        log.Clear();
        Problem = null;
        Delivered = 0;
        round = 0;
        Paused = Pausing = false;
        stopReason = null;
        startGil = GameState.BagCount(1);
        spending.Reset(core.Config.Security.MaxGilPerRun);
        Travel.AdvancedUnstuck = core.Config.Security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(core.Config.Security.StuckSeconds, 3, 30));
        DebugLog.BeginSession("deliveries");
        DebugLog.Write("deliveries", $"goal {GoalName(Settings.Goal)}, left out [{string.Join(",", Settings.LeftOut)}], prefer craft/gather {Settings.PreferCraftGather}, "
                                     + $"allow scrip loss {Settings.HandInLosingScrips}, while ranking {Settings.DeliverAnywayWhileRanking}, pause for cutscenes {Settings.PauseForCutscenes}, consumables {Settings.UseConsumables}, "
                                     + $"{Deliver.Remaining} left, seed {Deliver.Seed}, cutscene skipper hooked {SkipperText()}");
        Log(L("Started."), false);
        // Gearsets saved or changed since the last character check count from the start.
        core.Plans.CheckCharacter();
        BeginRound();
        return null;
    }

    /// <summary>Stops: right away, except mid-craft, where the item under way is finished first.</summary>
    public void Stop(string? reason = null, bool problem = false)
    {
        reason ??= L("Stopped.");
        if (!Active) return;
        if (step == Step.Craft && crafter.FinishingCraft && !problem && !Paused)
        {
            stopReason = reason;
            // The stop takes the place of a pause asked for before it: taking that one back would undo the stop.
            Pausing = false;
            crafter.RequestPause();
            Status = L("Stopping after this craft");
            return;
        }
        Finish(reason, problem);
    }

    /// <summary>Pauses after the item being crafted, otherwise right away.</summary>
    public void Pause()
    {
        // A stop on its way ends the run at the end of this craft: a pause would lose it.
        if (!Active || Paused || Pausing || Stopping) return;
        if (step == Step.Craft && crafter.Started && !crafter.Finished)
        {
            crafter.RequestPause();
            Pausing = true;
            Status = L("Pausing after this craft");
            Log(L("Pause asked for; finishing the item being crafted first."), false);
            return;
        }
        if (HandingIn)
        {
            Pausing = true;
            Status = L("Pausing after this delivery");
            Log(L("Pause asked for; finishing the delivery under way first."), false);
            return;
        }
        PauseNow();
    }

    private void PauseNow()
    {
        CancelWorkers();
        DeliveryWindow.HoldYesAlready(false);
        Pausing = false;
        Paused = true;
        Status = L("Paused");
        Log(L("Paused."), false);
    }

    /// <summary>Carries on: a craft where it paused; anything else is planned again from what's in the bags now.</summary>
    public void Resume()
    {
        if (!Active || !(Paused || Pausing)) return;
        var was = Paused;
        var afterCutscene = cutsceneClock.Paused;
        cutsceneClock.Resume(DateTime.UtcNow);
        Paused = Pausing = false;
        Log(L("Resumed."), false);
        // After the cutscene pause: carry on with the hand-over's aftermath (rewards, talk), nothing was cancelled.
        if (afterCutscene) return;
        if (step == Step.Craft) { crafter.Resume(); return; }
        if (!was) return;
        round--;
        BeginRound();
    }

    private void CancelWorkers()
    {
        routes?.Dispose();
        routes = null;
        travel.Cancel();
        shopper.Cancel();
        // The steps to where a client can be talked to are the talk's own walk, not the trip's.
        Interact.StopApproach();
        if (step == Step.Gather) { gatherer.Pause(); gatherer.Stop(); }
        if (step == Step.Tour && !Scene.Busy)
        {
            Interact.Close("Request");
            Interact.Close("SatisfactionSupply");
            Interact.Close("SelectString");
        }
    }

    private void Finish(string reason, bool problem)
    {
        CancelUnsent();
        Paused = Pausing = false;
        crafter.Release("the run ended");
        CancelWorkers();
        gatherer.Pause();
        gatherer.Stop();
        DeliveryWindow.HoldYesAlready(false);
        if (problem) Problem = reason;
        Log(reason, problem);
        Status = problem ? L($"Stopped: {reason}") : reason;
        step = Step.Finished;
    }

    public void Tick()
    {
        if (!Active || Paused) return;
        if (stopReason != null || Pausing && step == Step.Craft)
        {
            crafter.Tick();
            if (!(crafter.IsPaused || crafter.Finished)) return;
            if (stopReason is { } reason) { stopReason = null; Finish(reason, false); return; }
            Pausing = false;
            Paused = true;
            Status = L("Paused");
            return;
        }
        // A pause asked for mid-delivery lands once the hand-over is over.
        if (Pausing && !HandingIn) { PauseNow(); return; }
        try
        {
            if (!CheckStillValid()) return;
            if (titleCharacter.HasValue != (Settings.Goal == DeliveryGoal.Achievements))
            {
                Finish(L("The delivery goal changed. Start again to use the new goal."), false);
                return;
            }
            // The crafter and the gatherer need every frame.
            if (step == Step.Craft) { TickCraft(); return; }
            if (step == Step.Gather) { TickGather(); return; }
            if (RunNow < waitUntil) return;
            switch (step)
            {
                case Step.Planning: TickPlanning(); break;
                case Step.Buy: TickBuy(); break;
                case Step.CompareRoutes: CompareRoutes(); break;
                case Step.Tour: TickTour(); break;
            }
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "Custom deliveries tick failed");
            Finish(L($"Something went wrong: {e.Message}"), true);
        }
    }

    /// <summary>A hand-in is under way, up to leaving the client: a pause, the weekly reset and the time limit wait for its end.</summary>
    private bool HandingIn => step == Step.Tour && visit is Visit.Fill or Visit.After or Visit.Leave;

    /// <summary>
    /// The run goes on only for the character and week it was started for, and within the Security page's time limit. False
    /// when it ends (or stops after the item being crafted).
    /// </summary>
    private bool CheckStillValid()
    {
        var minutes = core.Config.Security.MaxRunMinutes;
        var end = begun.Ends(Services.ClientState.IsLoggedIn, Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0, Deliver.WeekNumber,
            DateTime.UtcNow, minutes, busy: HandingIn || step == Step.Gather && gatherer.OnNode);
        switch (end)
        {
            case DeliveryRunEnd.None:
                return true;
            case DeliveryRunEnd.LoggedOut:
                Finish(L("You logged out."), false);
                return false;
            case DeliveryRunEnd.Character:
                Finish(L("The character or delivery week changed. Start again for the current allowances."), false);
                return false;
            case DeliveryRunEnd.Week:
                Stop(L("The character or delivery week changed. Start again for the current allowances."));
                return false;
            default:
                Stop(L($"The run reached its time limit of {minutes} minutes (Security tab)."));
                return false;
        }
    }

    // ------------------------------------------------------------------ planning and making

    private void BeginRound()
    {
        round++;
        deliveredThisRound = 0;
        plan = DeliveryPlan.Empty;
        Go(Step.Planning);
        if (titleCharacter.HasValue)
        {
            titleRounds.BeginRound();
            module.Titles.RetryUnavailable();
        }
        loadBy = RunNow.AddSeconds(60);
        AllowPlanningTime();
        Status = L("Working out the week's deliveries");
    }

    /// <summary>The time the titles' progress and the solver get, from now.</summary>
    private void AllowPlanningTime()
    {
        titleReadBy = RunNow.AddSeconds(50);
        deadline = RunNow.AddSeconds(Raphael.ThinkSeconds);
    }

    private void TickPlanning()
    {
        var planning = module.Planning;
        // A loading screen (resumed during a teleport): a plan made now would end the run for want of the week's data.
        if ((Catalog == null || !Deliver.Loaded) && RunNow < loadBy)
        {
            Status = L("Waiting for the game to load this week's custom deliveries.");
            AllowPlanningTime();
            Wait(0.5);
            return;
        }
        if (titleCharacter.HasValue && module.Titles.Reading && RunNow < titleReadBy)
        {
            Status = L("Reading achievement progress");
            deadline = RunNow.AddSeconds(Raphael.ThinkSeconds);
            Wait(0.5);
            return;
        }
        plan = titleCharacter.HasValue ? planning.Build(titleRounds.Unavailable) : planning.Build();
        if (plan.Pending > 0 && RunNow < deadline)
        {
            Status = L($"Working out what the gear reaches ({plan.Pending} left)");
            Wait(1);
            return;
        }
        goal = planning.Goal(planning.Weeks());
        foreach (var (client, why) in plan.Skipped) DebugLog.Write("deliveries", $"skip {client.Name}: {why}");
        if (plan.Count == 0)
        {
            if (plan.EmptyReason is { } reason)
            {
                Finish(Delivered > 0 ? L($"Delivered {Delivered}. {reason}") : reason, false);
                return;
            }
            var reasons = plan.Skipped.Select(s => $"{s.Client.Name}: {s.Why}").Take(4).ToList();
            var because = string.Join("; ", reasons);
            Finish(round == 1
                ? (reasons.Count > 0 ? L($"Nothing to deliver ({because}).") : L("Nothing to deliver."))
                : Delivered == 1 ? L($"Done: {Delivered} delivery.") : L($"Done: {Delivered} deliveries."), false);
            return;
        }
        var roundText = string.Join(", ", plan.Deliveries.Select(d => L($"{d.Count}x {Catalog!.ItemName(d.Request.Item.ItemId)} for {d.Client.Name}")));
        Log(L($"Round {round}, goal {GoalName(goal)}: {roundText}."), false);
        PrepareMaking();
    }

    /// <summary>What's missing for the plan: components to buy, crafts, gathering; items already in the bags count.</summary>
    private void PrepareMaking()
    {
        var catalog = Catalog!;
        purchases = new List<Purchase>();
        crafts = new List<CraftJob>();
        gathers = new List<GatherTarget>();
        toGather.Clear();
        aim.Clear();
        want.Clear();
        var crystalsTaken = new Dictionary<uint, int>();
        // Components already counted from the bags for an earlier delivery: a later one buys its share instead.
        var ingredientsTaken = new Dictionary<uint, int>();
        deliveryItems = plan.Deliveries.Select(d => d.Request.Item.ItemId).ToHashSet();
        foreach (var d in plan.Deliveries)
        {
            var item = d.Request.Item;
            var need = Math.Max(0, d.Count - Usable(item));
            want[item.ItemId] = d.Count;
            if (need == 0) continue;
            if (d.Kind == DeliveryKind.Craft)
            {
                if (DeliveryPlanning.Recipe(catalog, d.Client, item.ItemId) is not { } recipe) { Log(L($"No crafter can make {catalog.ItemName(item.ItemId)} now."), true); continue; }
                // Crystals from the bags limit how many can be made.
                // Copies reserved for another activity (a levequest) are left out.
                var possible = DeliveryPlanner.CraftsFromCrystals(need, recipe.Ingredients.Where(i => Items.IsCrystal(i.ItemId))
                    .Select(i => (Reservations.Free(core.Config, i.ItemId) - crystalsTaken.GetValueOrDefault(i.ItemId), i.Amount)));
                if (possible < need) Log(L($"Crystals for only {possible} of {need} {catalog.ItemName(item.ItemId)}."), true);
                if (possible <= 0) continue;
                foreach (var ing in recipe.Ingredients.Where(i => Items.IsCrystal(i.ItemId)))
                    crystalsTaken[ing.ItemId] = crystalsTaken.GetValueOrDefault(ing.ItemId) + ing.Amount * possible;
                foreach (var ing in recipe.Ingredients.Where(i => !Items.IsCrystal(i.ItemId)))
                {
                    var free = Math.Max(0, Reservations.Free(core.Config, ing.ItemId) - ingredientsTaken.GetValueOrDefault(ing.ItemId));
                    var missing = DeliveryPlanner.ToBuy(ing.Amount, possible, free);
                    ingredientsTaken[ing.ItemId] = ingredientsTaken.GetValueOrDefault(ing.ItemId) + Math.Min(free, ing.Amount * possible);
                    if (missing > 0 && Offer(catalog, d.Client, ing.ItemId) is { } offer) purchases.Add(new Purchase(ing.ItemId, missing, offer));
                    else if (missing > 0) Log(L($"No vendor known for {catalog.ItemName(ing.ItemId)}."), true);
                }
                var useFood = (goal is DeliveryGoal.Scrips or DeliveryGoal.Gil) && Settings.UseConsumables;
                crafts.Add(new CraftJob(recipe, possible, false, d.Collectability * 10, UseConsumables: useFood));
            }
            else if (d.Kind == DeliveryKind.Gather)
            {
                aim[item.ItemId] = d.Collectability;
                gathers.Add(new GatherTarget(item.ItemId, Supply.Gather, need, 0));
                toGather[item.ItemId] = need;
            }
        }
        handIns = plan.Deliveries.Select(d =>
        {
            var item = d.Request.Item;
            var made = crafts.Where(c => c.Recipe.ItemId == item.ItemId).Sum(c => c.Crafts) + toGather.GetValueOrDefault(item.ItemId);
            return new DeliveryTask(DeliveryWork.HandIn, item.ItemId, Math.Min(d.Count, Usable(item) + made), d.Client.Name);
        }).ToList();
        if (purchases.Count > 0) { shopper.Begin(purchases); Go(Step.Buy); Status = L("Buying components"); }
        else NextAfterBuying();
    }

    /// <summary>The vendor of a component near the client: from the vendor index when it knows one in the client's zone, else the known vendor.</summary>
    private static VendorOffer? Offer(GameCatalog catalog, DeliveryClient client, uint itemId)
    {
        var known = catalog.Vendors.For(itemId);
        if (known.FirstOrDefault(o => o.TerritoryId == client.Territory) is { } here) return here;
        if (!DeliveryPlanning.Vendors.TryGetValue(client.Id, out var npc)) return known.FirstOrDefault();
        var name = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.ENpcResident>().GetRowOrDefault(npc)?.Singular.ExtractText() ?? L("the vendor");
        var price = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId)?.PriceMid ?? 0;
        // The index leaves the Firmament out, but the shipped table has its vendors' spots.
        var spot = DeliveryPlanner.VendorSpot(client.Territory, new Vector2(client.Position.X, client.Position.Z), catalog.NpcSpot(npc));
        return new VendorOffer(npc, name, 0, spot.Territory, spot.Position, price, Array.Empty<string>()) { Height = spot.Height };
    }

    private void TickBuy()
    {
        shopper.Tick();
        Status = shopper.Status;
        if (!shopper.Finished) return;
        if (shopper.Failure is { } why) Log(L($"Buying: {why}"), true);
        NextAfterBuying();
    }

    private void NextAfterBuying()
    {
        if (crafts.Count > 0)
        {
            crafter.Begin(crafts);
            Go(Step.Craft);
            Status = L("Crafting");
            return;
        }
        NextAfterCrafting();
    }

    private void TickCraft()
    {
        crafter.Tick();
        Status = crafter.Status;
        if (!crafter.Finished) return;
        if (crafter.Failure is { } why)
        {
            if (crafter.ResultNeedsReview) { Finish(why, true); return; }
            Log(L($"Crafting: {why}"), true);
        }
        foreach (var h in crafter.History.Where(h => h.Skipped != null)) Log(L($"Not crafted: {Catalog!.ItemName(h.Job.Recipe.ItemId)} ({h.Skipped})."), true);
        Interact.Close("RecipeNote");
        NextAfterCrafting();
    }

    private void NextAfterCrafting()
    {
        if (gathers.Count > 0)
        {
            gatherer.Begin(gathers, t => Math.Max(0, want.GetValueOrDefault(t.ItemId) - UsableById(t.ItemId)), () => deliveryItems);
            Go(Step.Gather);
            Status = L("Gathering");
            return;
        }
        StartTour();
    }

    private void TickGather()
    {
        gatherer.Tick();
        Status = gatherer.Status;
        if (gatherer.Failure is { } why)
        {
            Log(L($"Gathering: {why}"), true);
            gatherer.Pause();
            gatherer.Stop();
            // The gathering window is still open: no trip can start.
            if (gatherer.NeedsReview) { Finish(why, true); return; }
            StartTour();
            return;
        }
        foreach (var t in gathers) toGather[t.ItemId] = Math.Max(0, want.GetValueOrDefault(t.ItemId) - UsableById(t.ItemId));
        var done = toGather.Values.All(left => left == 0);
        if (!done || gatherer.OnNode || gatherer.UpkeepBusy || Services.Condition[ConditionFlag.Gathering]) return;
        gatherer.Pause();
        gatherer.Stop();
        StartTour();
    }

    // ------------------------------------------------------------------ the tour

    private void StartTour()
    {
        var here = Services.ClientState.TerritoryType;
        var visits = plan.Deliveries
            .Select(d => (Delivery: d, Count: Math.Min(d.Count, Usable(d.Request.Item))))
            .Where(x =>
            {
                if (x.Count > 0) return true;
                Log(L($"Nothing to hand {x.Delivery.Client.Name}: no {Catalog!.ItemName(x.Delivery.Request.Item.ItemId)} with collectability {x.Delivery.Request.Item.Low} or more."), true);
                if (goal == DeliveryGoal.Achievements) titleRounds.Failed(x.Delivery.Client.Id);
                return false;
            });
        // Keep the closest title first. For the other goals, visit clients in the same zone together.
        if (goal != DeliveryGoal.Achievements)
            visits = visits.OrderBy(x => x.Delivery.Client.Territory == here ? 0 : 1)
                .ThenBy(x => x.Delivery.Client.Territory).ThenBy(x => x.Delivery.Client.Id);
        tour = visits.ToList();
        tourIndex = 0;
        if (tour.Count == 0) { EndRound(); return; }
        if (Services.Objects.LocalPlayer is { } player)
        {
            tourZone = here;
            tourStart = player.Position;
            var unlocked = Teleporter.Unlocked();
            var saved = Travel.Landings?.Invoke();
            var stops = tour.Select(v =>
            {
                var client = v.Delivery.Client;
                var marker = new Vector2(client.Position.X, client.Position.Z);
                var landing = saved == null ? null : SavedLandings.For(saved, client.Territory, marker);
                return landing == null ? new DeliveryStop(client.Territory, client.Position)
                    : new DeliveryStop(client.Territory, landing.Spot, 1.5f);
            }).ToArray();
            routes = new DeliveryTour(stops, here, tourStart, DateTime.UtcNow,
                zone => new DeliveryEntry(Travel.Options(unlocked.Where(d => d.TerritoryId == zone && d.Estate == null
                    && zone != Travel.Firmament)), Navigator.TimesIn(zone).TeleportSeconds),
                (stop, from, cancel) => Navigator.TravelTimes(stop.Zone, stop.At, stop.Range, from, Travel.MayFlyIn(stop.Zone), cancel, rules: default),
                keepPriority: goal == DeliveryGoal.Achievements);
            Status = L("Checking routes to delivery clients");
            Go(Step.CompareRoutes);
            return;
        }
        BeginTour();
    }

    private void CompareRoutes()
    {
        if (Services.ClientState.TerritoryType == tourZone && Services.Objects.LocalPlayer is { } player
            && Vector3.DistanceSquared(player.Position, tourStart) <= 4f)
        {
            if (!routes!.TryFinish(DateTime.UtcNow, out var result)) return;
            foreach (var i in result.Blocked)
                Log(L($"Provenance's map shows no route to {tour[i].Delivery.Client.Name}. I'll check again in the area."), true);
            tour = result.Order.Select(i => tour[i]).ToList();
        }
        routes?.Dispose();
        routes = null;
        BeginTour();
    }

    private void BeginTour()
    {
        DeliveryWindow.HoldYesAlready(true);
        Go(Step.Tour);
        BeginVisit();
    }

    private void BeginVisit()
    {
        if (tourIndex >= tour.Count) { EndRound(); return; }
        var (d, count) = tour[tourIndex];
        deliveredHere = 0;
        waitingForTitleSince = null;
        tries = 0;
        rankedUp = false;
        sceneWaitSince = default;
        sceneWaitOver = false;
        Log(L($"To {d.Client.Name}: {count}x {Catalog!.ItemName(d.Request.Item.ItemId)}."), false);
        travel.GoTo(d.Client.Name, d.Client.Territory, new Vector2(d.Client.Position.X, d.Client.Position.Z), 3.5f,
            () => Interact.Nearest(ObjectKind.EventNpc, id => id == d.Client.NpcId)?.Position, height: d.Client.Position.Y, variedEnd: true);
        visit = Visit.Travel;
    }

    private void CancelUnsent()
    {
        if (awaitingButton is not { } unsent) return;
        awaitingButton = null;
        Services.Framework.RunOnFrameworkThread(() =>
        {
            try
            {
                if (core.Recovery.StillPending(this, unsent)) core.Recovery.Confirm(this);
            }
            catch (Exception e) { Services.Log.Error(e, "Could not clear the unsent delivery"); }
        });
    }

    /// <summary>Done with this client: close its windows once the game is between script steps, then the next.</summary>
    private void NextVisit()
    {
        CancelUnsent();
        visit = Visit.Leave;
        leaveBy = RunNow.AddSeconds(30);
        Wait(0.3);
    }

    /// <summary>
    /// Leaving a client the way a player does: the hand-over and the delivery window closed, then "Nothing" in the
    /// client's menu, so the conversation ends (closing windows alone leaves the game counting you as busy for a while,
    /// and the next teleport is refused).
    /// </summary>
    private void TickLeave()
    {
        // A rank-up the game counted only after the last hand-in was seen (the round plans again either way).
        var client = tour[tourIndex].Delivery.Client;
        if (deliveredHere > 0 && !rankedUp && Deliver.Rank(client.Id) != rankBefore)
        {
            rankedUp = true;
            Log(L($"{client.Name} reached level {Deliver.Rank(client.Id)}: their requests change, so the run plans again after this round."), false);
        }
        // Half a minute past the deadline, whatever is still on screen: on to the next client.
        if (RunNow > leaveBy.AddSeconds(30))
        {
            DebugLog.Write("deliveries", $"{client.Name}: leaving took too long (windows {string.Join(",", new[] { "SatisfactionSupply", "Request", "Talk", "SelectString", "SelectYesno" }.Where(Interact.IsOpen))}); going on");
            tourIndex++;
            Wait(0.5);
            BeginVisit();
            return;
        }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        var timedOut = RunNow > leaveBy;
        // Past the deadline a Yes/No no longer holds the visit, but a busy game always does (the 30 s above still moves on).
        if (Scene.Busy || !timedOut && Interact.Ready("SelectYesno") != null) { Wait(0.3); return; }
        if (Interact.Ready("Request") != null) { Interact.Close("Request"); Wait(0.5); return; }
        if (Interact.Ready("SatisfactionSupply") != null) { Interact.Close("SatisfactionSupply"); Wait(0.8); return; }
        if (Interact.Menu() is { Count: > 0 } menu)
        {
            // The client's menu: its last entry is "Nothing."
            menu[^1].Select();
            Wait(0.8);
            return;
        }
        if (!timedOut && (Services.Condition[ConditionFlag.OccupiedInEvent] || Services.Condition[ConditionFlag.OccupiedInQuestEvent]))
        {
            Wait(0.3);
            return;
        }
        tourIndex++;
        Wait(0.5);
        BeginVisit();
    }

    private void FailVisit(string why, bool refreshTitle = false)
    {
        var d = tour[tourIndex].Delivery;
        Interact.StopApproach();
        Log($"{d.Client.Name}: {why}", true);
        if (goal == DeliveryGoal.Achievements) titleRounds.Failed(d.Client.Id, refreshTitle);
        NextVisit();
    }

    private void EndRound()
    {
        DeliveryWindow.HoldYesAlready(false);
        // While the week's data can't be read (a loading screen), all deliveries read as left: another round then waits for
        // the data and finds out, but the number isn't shown.
        var again = goal == DeliveryGoal.Achievements
            ? titleRounds.CanReplan(round, deliveredThisRound, Deliver.Remaining, Deliver.WeeklyAllowance)
            : deliveredThisRound > 0 && round < MaxRounds && Deliver.Remaining > 0;
        if (again) { BeginRound(); return; }
        var done = Delivered == 1 ? L($"Done: {Delivered} delivery") : L($"Done: {Delivered} deliveries");
        Finish(Deliver.Loaded && Deliver.Remaining > 0 ? L($"{done}, {Deliver.Remaining} left this week.") : L($"{done}."), false);
    }

    private void TickTour()
    {
        if (tourIndex >= tour.Count) { EndRound(); return; }
        var (d, count) = tour[tourIndex];
        var client = d.Client;
        if (TickRankUpScene(client)) return;
        if (visit is Visit.Pick or Visit.Fill)
        {
            var job = GameState.CurrentJob;
            if (!d.CanHandInAs(job, PlanService.JobLevel(job))) { FailVisit(L("the delivering class changed."), refreshTitle: true); return; }
            if (goal == DeliveryGoal.Achievements && !ReadyForTitleHandIn(d)) return;
        }
        switch (visit)
        {
            case Visit.Travel:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { FailVisit(L($"couldn't get there: {travel.Failure}")); return; }
                if (travel.Current != Travel.State.Arrived) return;
                visit = Visit.SwitchJob;
                return;

            case Visit.SwitchJob:
            {
                // The class used in the plan determines whether this hand-in also pays orange scrips.
                var job = GameState.CurrentJob;
                if (d.CanHandInAs(job, PlanService.JobLevel(job)))
                {
                    ToTalk();
                    return;
                }
                var set = GameState.BestGearset(d.ClassJob);
                if (set < 0 || ++tries > 3) { FailVisit(L($"no gearset to deliver as {ClassJobs.Abbreviation(d.ClassJob)}.")); return; }
                GameState.EquipGearset(set);
                Wait(1.5);
                return;
            }

            case Visit.Talk:
                Status = L($"Talking to {client.Name}");
                if (DeliveryWindow.SupplyReady(client.Id)) { visit = Visit.Pick; return; }
                if (TalkTimedOut()) return;
                if (Interact.Menu() is { Count: > 0 }) { visit = Visit.Menu; return; }
                if (Interact.SkipTalk()) { Wait(0.3); return; }
                if (Scene.Busy) { Wait(0.3); return; }
                var npc = Interact.Nearest(ObjectKind.EventNpc, id => id == client.NpcId);
                if (arrival.Waiting(npc != null, RunNow)) { Wait(0.3); return; }
                if (npc == null) { FailVisit(L("couldn't find them here.")); return; }
                if (Interact.RefusalOnFoot(npc) is { } why) { FailVisit(L($"couldn't talk to them: {why}.")); return; }
                if (talk.ClicksUsed) { FailVisit(L("the delivery window didn't open.")); return; }
                // Only a click that went out counts, not the steps to where the client can be talked to.
                talk.Observe(Interact.TryStart(npc));
                Wait(1.2);
                return;

            case Visit.Menu:
            {
                if (DeliveryWindow.SupplyReady(client.Id)) { visit = Visit.Pick; return; }
                if (TalkTimedOut()) return;
                if (Scene.Busy) { Wait(0.2); return; }
                var menu = Interact.Menu();
                if (menu is not { Count: > 0 }) { visit = Visit.Talk; Wait(0.5); return; }
                // "Make a delivery (N remaining)." comes first for every client; it alone carries the count.
                if (!menu[0].Text.Any(char.IsDigit))
                {
                    DebugLog.Write("deliveries", $"{client.Name}'s menu: {string.Join(" / ", menu.Select(e => e.Text.Trim()))}");
                    FailVisit(L("their menu has no delivery entry (a story quest or the weekly limit?)."));
                    return;
                }
                // The menu again after the pick (no window): bounded with the talks, like them.
                if (talk.ClicksUsed) { FailVisit(L("the delivery window didn't open.")); return; }
                talk.Observe(true);
                menu[0].Select();
                visit = Visit.Talk;
                Wait(1);
                return;
            }

            case Visit.Pick:
            {
                var slot = (int)d.Kind - 1;
                if (DeliveryWindow.RequestDetails(client.Id, slot) is not { } request)
                {
                    if (Interact.SkipTalk()) { Wait(0.3); return; }
                    if (++tries > 30) FailVisit(L("the delivery window closed.")); else Wait(0.3);
                    return;
                }
                if (request.Item != d.Request.Item.ItemId)
                {
                    FailVisit(L($"the window asks for item {request.Item} instead of {Catalog!.ItemName(d.Request.Item.ItemId)}."));
                    return;
                }
                usedBefore = Deliver.Used(client.Id);
                rankBefore = Deliver.Rank(client.Id);
                rankedUp = false;
                cutsceneHandled = false;
                cutsceneNoted = "";
                skipMenu = default;
                skipTold = false;
                rewardsAccepted = false;
                rewardsSeen = default;
                calmSince = default;
                if (!DeliveryWindow.PickRequest(slot)) { Wait(0.3); return; }
                handInRewards = (request.FirstReward, request.SecondReward);
                tries = 0;
                deadline = RunNow.AddSeconds(15);
                visit = Visit.Fill;
                Wait(0.6);
                return;
            }

            case Visit.Fill:
                Status = L($"Handing {Catalog!.ItemName(d.Request.Item.ItemId)} to {client.Name}");
                if (RunNow > deadline) { FailVisit(L("the hand-over window didn't take the item.")); return; }
                // Never a collectable reserved for another activity: the delivery must leave every reserved one in the bags.
                if (awaitingButton == null && !ItemReservations.CanSpend(GameState.Collectables(d.Request.Item.ItemId).Count,
                        core.Reservations.Current.HeldCollectables(d.Request.Item.ItemId), 1))
                {
                    FailVisit(L("the item is held for another activity."));
                    return;
                }
                if (ItemRequest.CanHandOver)
                {
                    var item = d.Request.Item.ItemId;
                    var recorded = awaitingButton is { } staged
                        ? core.Recovery.StillPending(this, staged) && Stock.BagsReady()
                        : core.Recovery.Record(this, ActionKind.Delivery, item, 1, GameState.Collectables(item).Count,
                            client: client.Id, used: usedBefore, reset: DeliveryPick.GuaranteeEpoch + (Deliver.WeekNumber + 1) * DeliveryPick.Week);
                    if (!recorded)
                    {
                        Finish(ActionReview.CouldNotRecord, true);
                        return;
                    }
                    // Only a definite no-click may reuse the entry. A thrown click still needs review.
                    awaitingButton = null;
                    if (!ItemRequest.HandOver())
                    {
                        awaitingButton = core.Recovery.Pending;
                        Wait(0.3);
                        return;
                    }
                    handedAt = RunNow;
                    deadline = RunNow.AddSeconds(30);
                    visit = Visit.After;
                    Wait(0.5);
                    return;
                }
                if (DeliveryWindow.RequestOpen && !DeliveryWindow.Fill(d.Request.Item.ItemId, d.Request.Item.Low,
                        DeliveryPlanner.PickHighestCollectability(goal), out var noneFits) && noneFits)
                {
                    FailVisit(L($"no {Catalog!.ItemName(d.Request.Item.ItemId)} with collectability {d.Request.Item.Low} or more in the bags."));
                    return;
                }
                Wait(0.4);
                return;

            case Visit.After:
                TickAfter(d, count);
                return;

            case Visit.Leave:
                TickLeave();
                return;
        }
    }

    /// <summary>On to a hand-in's talk, with its own clicks and time (a class change before it has used up tries).</summary>
    private void ToTalk()
    {
        visit = Visit.Talk;
        tries = 0;
        talk.Start(RunNow);
        arrival.Begin(RunNow);
    }

    /// <summary>
    /// The talk and the client's menu share one time limit: past it the visit fails. A level-up's cutscene can start after
    /// the run went on to the next hand-in: while it plays, the limit starts over, up to the hand-over's own four minutes.
    /// </summary>
    private bool TalkTimedOut()
    {
        var playing = Services.Condition[ConditionFlag.WatchingCutscene] || Services.Condition[ConditionFlag.WatchingCutscene78];
        if (playing && deliveredHere > 0 && RunNow - handedAt < TimeSpan.FromMinutes(4)) talk.Start(RunNow);
        if (!talk.Expired(RunNow)) return false;
        FailVisit(L("the delivery window didn't open."));
        return true;
    }

    private bool ReadyForTitleHandIn(PlannedDelivery delivery)
    {
        var client = delivery.Client;
        if (!Services.PlayerState.IsLoaded || Services.PlayerState.ContentId != titleCharacter || !Deliver.Loaded)
        {
            FailVisit(L("the game hasn't confirmed this character's delivery data."), refreshTitle: true);
            return false;
        }
        var lifetime = module.Titles.CountBeforeHandIn(client);
        if (lifetime == null && module.Titles.Reading)
        {
            waitingForTitleSince ??= RunNow;
            if (RunNow - waitingForTitleSince.Value < TimeSpan.FromSeconds(22))
            {
                Status = L($"Checking {client.Name}'s achievement progress");
                Wait(0.3);
                return false;
            }
        }
        waitingForTitleSince = null;
        var why = DeliveryTitleVisit.Blocker(delivery, !Settings.LeftOut.Contains(client.Id), lifetime,
            Deliver.Rank(client.Id), Deliver.Used(client.Id), Deliver.Remaining);
        if (why == null) return true;
        FailVisit(why, refreshTitle: true);
        return false;
    }

    /// <summary>
    /// What a rank-up brings, at any point of the tour (the game counts the delivery before its cutscene starts): the
    /// rewards window is accepted and the "Skip cutscene?" question answered; while a cutscene plays, the run doesn't
    /// travel or leave. True when it took the tick.
    /// </summary>
    private bool TickRankUpScene(DeliveryClient client)
    {
        if (DeliveryWindow.RankUpOpen)
        {
            if (rewardsSeen == default)
            {
                rewardsSeen = RunNow;
                DebugLog.Write("deliveries", $"{client.Name}'s rewards window ({visit}): accept button ready {DeliveryWindow.RankUpButtonReady}, scene busy {Scene.Busy}");
            }
            Status = L($"Accepting {client.Name}'s rewards");
            var open = RunNow - rewardsSeen;
            if (open >= TimeSpan.FromMinutes(2))
            {
                Finish(L($"Please accept {client.Name}'s level-up rewards, then start again."), true);
                return true;
            }
            if (open < TimeSpan.FromSeconds(0.8)) { Wait(0.3); return true; }
            // The button, as a click; a few seconds without one it can press, the window's confirm.
            if (DeliveryWindow.AcceptRankUp(open > TimeSpan.FromSeconds(4), out var how))
            {
                DebugLog.Write("deliveries", $"accepted {client.Name}'s rewards ({how})");
                if (!rewardsAccepted) Log(L($"Accepted {client.Name}'s level-up rewards."), false);
                rewardsAccepted = true;
                Wait(1.5);
                return true;
            }
            Wait(0.3);
            return true;
        }
        rewardsSeen = default;

        var playing = Services.Condition[ConditionFlag.WatchingCutscene] || Services.Condition[ConditionFlag.WatchingCutscene78];
        var inCutscene = playing || Services.Condition[ConditionFlag.OccupiedInCutSceneEvent];
        var skip = SkipCutscenesNow ? CutscenePrompt.Answer(ref skipMenu) : SkipMenuStep.None;
        if (skipMenu.Closed && !skipTold)
        {
            skipTold = true;
            Log(L($"Skipped {client.Name}'s cutscene."), false);
        }
        if (!inCutscene)
        {
            if (cutsceneNoted.Length > 0) DebugLog.Write("deliveries", $"{client.Name}'s cutscene is over ({visit})");
            cutsceneNoted = "";
            sceneWaitSince = default;
            return false;
        }
        if (CutscenePrompt.Describe() is var scene && scene != cutsceneNoted)
        {
            cutsceneNoted = scene;
            DebugLog.Write("deliveries", $"{client.Name}'s cutscene ({visit}): skip {SkipCutscenesNow}, cutscene skipper hooked {SkipperText()}, {scene}");
        }
        // First, whatever else is on screen: the cutscene's own menu is up for as long as the cutscene plays.
        if (skip != SkipMenuStep.None)
        {
            cutsceneHandled = true;
            Wait(skip == SkipMenuStep.Click ? 1 : 0.3);
            return true;
        }
        // After a rank-up on the last hand-in the client's conversation comes back (the delivery window, talk, its
        // menu) and the event flag stays up until it ends: leaving ends it, so leaving goes on, and so does the aftermath
        // once the rewards are in (the client's menu is no question of the scene's).
        if (!playing && (visit == Visit.Leave || visit == Visit.After && rewardsAccepted) && ClientConversation())
        {
            if (visit == Visit.Leave) leaveBy = RunNow.AddSeconds(30);
            return false;
        }
        // A rank-up scene may ask its own question: that one is the player's.
        if (!Settings.PauseForCutscenes && !Scene.Busy && !CutscenePrompt.Open && Interact.Menu() is { Count: >= 2 })
        {
            cutsceneClock.Pause(DateTime.UtcNow);
            Paused = true;
            Status = L($"Choose an answer in {client.Name}'s cutscene, then resume.");
            Log(Status, false);
            return true;
        }
        // Not on the move while it plays (a teleport is refused, and leaving would answer the scene's menus). The
        // hand-over steps go on as before: the aftermath may pause for it.
        if (visit is not (Visit.Travel or Visit.SwitchJob or Visit.Leave)) return false;
        // Bounded: two minutes at most, then the step goes on with its own checks.
        if (sceneWaitSince == default) sceneWaitSince = RunNow;
        if (RunNow - sceneWaitSince > TimeSpan.FromMinutes(2))
        {
            if (!sceneWaitOver)
            {
                sceneWaitOver = true;
                DebugLog.Write("deliveries", $"{client.Name}: the scene flag is still up after two minutes ({visit}; watching {playing}, "
                                             + $"windows {string.Join(",", new[] { "SatisfactionSupply", "Request", "Talk", "SelectString", "SelectYesno", "SatisfactionSupplyResult" }.Where(Interact.IsOpen))}): going on");
            }
            return false;
        }
        if (visit == Visit.Leave) leaveBy = RunNow.AddSeconds(30);
        Status = L($"{client.Name}'s cutscene");
        Wait(0.5);
        return true;
    }

    /// <summary>
    /// The client's own conversation is on screen, not a scene: the delivery window, the hand-over, talk, or the
    /// client's menu (its first entry, "Make a delivery (N remaining).", carries the count).
    /// </summary>
    private static bool ClientConversation()
        => Interact.Ready("SatisfactionSupply") != null || Interact.Ready("Request") != null || Interact.Ready("Talk") != null
           || Interact.Menu() is { Count: > 0 } menu && menu[0].Text.Any(char.IsDigit);

    private static string SkipperText() => Scene.CutsceneSkipperHooked?.ToString() ?? "unknown";

    /// <summary>After the hand-over: the scrip-cap question, a rank-up (cutscene, rewards), the client's thanks; done once the game counts it.</summary>
    private void TickAfter(PlannedDelivery d, int count)
    {
        var client = d.Client;
        if (RunNow - handedAt > TimeSpan.FromMinutes(4)) { FailVisit(L("the delivery's aftermath didn't end.")); return; }
        if (Scene.Busy) { Wait(0.2); return; }
        if (Interact.Ready("SelectYesno") != null)
        {
            var allowLoss = DeliveryPlanner.AllowsScripLoss(goal, rankBefore, Settings.HandInLosingScrips, Settings.DeliverAnywayWhileRanking);
            // The game also uses this warning for other items. Only answer for this request's exact scrips.
            var questions = Deliver.ScripCapQuestions(d.Kind, handInRewards);
            switch (Questions.Answer(questions, yes: allowLoss))
            {
                case QuestionAnswer.None: return;
                case QuestionAnswer.Held: Wait(0.3); return;
                case QuestionAnswer.NotOurs: FailVisit(Questions.NotOursReason + "."); return;
                case QuestionAnswer.Unclickable: FailVisit(Questions.UnclickableReason + "."); return;
            }
            if (allowLoss) Log(L($"{client.Name}: accepted the scrip cap warning."), false);
            else { core.Recovery.Confirm(this); FailVisit(L("the scrips would go over the cap, so no more for them.")); Wait(1); return; }
            Wait(1);
            return;
        }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        var watching = Services.Condition[ConditionFlag.WatchingCutscene] || Services.Condition[ConditionFlag.WatchingCutscene78];
        var cutscene = watching || Services.Condition[ConditionFlag.OccupiedInCutSceneEvent];
        var backInTalk = DeliveryAftermath.BackInTalk(watching, rewardsAccepted, ClientConversation());
        if (cutscene && !backInTalk)
        {
            // A count the scene came before is still looked for after it, however long it played.
            if (!rankedUp && deadline < RunNow.AddSeconds(10)) deadline = RunNow.AddSeconds(10);
            // Pausing is for the rank-up cutscene only (the flags can come up around an ordinary hand-in too).
            var rankUp = watching || Deliver.Rank(client.Id) != rankBefore;
            if (Settings.PauseForCutscenes && rankUp && !cutsceneHandled)
            {
                cutsceneHandled = true;
                cutsceneClock.Pause(DateTime.UtcNow);
                Paused = true;
                Status = L($"Paused for {client.Name}'s cutscene; Resume carries on");
                Log(L($"{client.Name} reached a new level: paused for the cutscene."), false);
                return;
            }
            Status = L($"{client.Name}'s cutscene");
            Wait(0.5);
            return;
        }

        if (rankedUp)
        {
            // The count comes before the cutscene and its rewards: go on once the rewards are accepted (or a good while
            // has passed without a rewards window) and two quiet seconds follow (the client's conversation back counts as quiet).
            var rewardsDone = rewardsAccepted || RunNow - rankedAt > TimeSpan.FromSeconds(45);
            var calm = rewardsDone && !Interact.IsOpen("SatisfactionSupplyResult") && Interact.Ready("Talk") == null
                       && (!Services.Condition[ConditionFlag.OccupiedInEvent] || DeliveryWindow.SupplyReady(client.Id) || backInTalk);
            if (!calm) { calmSince = default; }
            else if (calmSince == default) calmSince = RunNow;
            else if (RunNow - calmSince > TimeSpan.FromSeconds(2)) { NextVisit(); return; }
            if (RunNow > deadline) { NextVisit(); return; }
            Wait(0.3);
            return;
        }

        var usedNow = Deliver.Used(client.Id);
        if (usedNow > usedBefore)
        {
            core.Recovery.Confirm(this);
            module.Titles.ConfirmedHandIn(client, usedBefore, usedNow);
            Delivered++;
            deliveredThisRound++;
            deliveredHere++;
            Log(L($"Delivered {Catalog!.ItemName(d.Request.Item.ItemId)} to {client.Name} ({deliveredHere} of {count})."), false);
            if (Deliver.Rank(client.Id) != rankBefore)
            {
                Log(L($"{client.Name} reached level {Deliver.Rank(client.Id)}: their requests change, so the run plans again after this round."), false);
                rankedUp = true;
                rankedAt = RunNow;
                calmSince = default;
                deadline = RunNow.AddSeconds(90);
                Wait(1);
                return;
            }
            if (deliveredHere < count && Deliver.Remaining > 0 && Usable(d.Request.Item) > 0)
            {
                ToTalk();
                Wait(0.8);
                return;
            }
            NextVisit();
            return;
        }
        if (RunNow > deadline) { FailVisit(L("the game didn't count the delivery.")); return; }
        Wait(0.3);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Collectables of the item in the bags the client takes (at least the lowest tier).</summary>
    private static int Usable(DeliveryCandidate item) => GameState.Collectables(item.ItemId).Count(c => c >= item.Low);

    private int UsableById(uint itemId)
        => plan.Deliveries.FirstOrDefault(d => d.Request.Item.ItemId == itemId) is { } d ? Usable(d.Request.Item) : 0;

    private long? GilLeft()
        => spending.Remaining(core.Config.Security.MaxGilPerRun, startGil - GameState.BagCount(1));

    public static string GoalName(DeliveryGoal? goal) => goal switch
    {
        null => L("automatic"),
        DeliveryGoal.RankUp => L("Rank up"),
        DeliveryGoal.Scrips => L("Scrips"),
        DeliveryGoal.Achievements => L("Achievement"),
        _ => L("Gil"),
    };

    private void Log(string text, bool problem)
    {
        log.Add(text, problem);
        Services.Log.Information("[Deliveries] {Text}", text);
        DebugLog.Write("deliveries", (problem ? "[!] " : "") + text);
    }

    private void Go(Step next)
    {
        if (next != step)
        {
            tries = 0;
            DebugLog.Write("deliveries", $"step {step} -> {next}; delivered {Delivered}, {(Deliver.Loaded ? Deliver.Remaining : "?")} left this week, job {GameState.CurrentJob}");
        }
        step = next;
    }

    private void Wait(double seconds) => waitUntil = RunNow.AddSeconds(seconds);
}
