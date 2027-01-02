using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using Provenance.Core.Workers.Fishing;
using Provenance.Modules.Logbook.Data;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Run;

internal sealed class FishingLog(CoreContext core) : ILogDiscipline, IFishingLogWorker
{
    public static CatalogPart GameData { get; } = CatalogPart.Of(FishingLogData.Read);
    public IReadOnlyList<LogEntry> Entries(GameCatalog catalog) => LogFilter.Ashore(catalog.Part<FishingLogData>().Entries, core.Config.LogbookLeaveOutVoyages);

    public string? StartBlocker() => FishingRecords.StartBlocker(core.Activities.All.Any(a => a.ReelingIn),
        core.Angler.Active, Fisher.GearInUse);

    private static readonly IReadOnlySet<uint> NoReductions = new HashSet<uint>();
    private BaitRestock restock = new();
    private readonly Dictionary<uint, ExchangeOffer?> exchanges = [];
    private DateTimeOffset refreshExchanges;
    private uint exchangeTerritory;
    private readonly VendorSpending spending = new();
    private DateTime nextWindowCheck;
    private Fisher? fisher;
    private readonly BookBuyer baitBuyer = new(core, Log) { OtherExchange = core.Plans.OtherExchange };
    /// <summary><see cref="baitBuyer"/> while it buys.</summary>
    private BookBuyer? exchange;
    private LogEntry? target;
    private RodCompanions? others;
    private bool stopping;
    /// <summary>A stop waits for a purchase under way to settle, until this time; null without one.</summary>
    private DateTime? settleBy;
    /// <summary>What a purchase or exchange the game never confirmed left for the player to look at.</summary>
    private string? unsettled;
    private bool betweenWindows;
    public bool TryLater { get; private set; }
    private string? failure;

    // Both planning and fishing use the same tackle, spot and window rules. Only a started catch owns any actions.
    private Fisher Worker => fisher ??= new Fisher(core, Log, GilLeft, core.Angler, allowBaitSubstitution: false, spending: spending)
        { Forecast = FishingRecords.Forecast, SingleCatch = true, ProtectManualGear = true };
    public bool Finished => target == null;
    public IEnumerable<string> Describe() => Finished || fisher == null ? [] : fisher.Describe();
    public string? Failure => Finished || NeedsReview ? failure : null;
    public bool NeedsReview { get; private set; }
    public string? TakeRepairProblem() => fisher?.TakeRepairProblem();
    public void Resumed() => fisher?.ForgetRests();
    public bool InSections => true;
    public bool WindowClosed => Finished && betweenWindows && failure == null;
    public string Status => failure ?? exchange?.Status ?? (stopping ? L("Putting the fishing gear away") : fisher?.Status) ?? "";

    public bool? Recorded(LogEntry entry) => RecordedFish(entry.Id);
    public bool OwnsOutput(LogOutputAction action, uint itemId) => target != null && action switch
    {
        LogOutputAction.Rod => fisher?.OwnsCatch(FishingGear.Rod) == true,
        LogOutputAction.Spear => fisher?.OwnsCatch(FishingGear.Spear) == true,
        _ => false,
    };

    internal static unsafe bool? RecordedFish(uint guideId)
    {
        if (!LogbookCharacter.Ready || PlayerState.Addresses.Instance.Value == 0) return null;
        var state = PlayerState.Instance();
        return state == null ? null : FishingRecords.Recorded(guideId, state->CaughtFish, state->CaughtFishBitArray.BitCount,
            state->CaughtSpearfish, state->CaughtSpearfishBitArray.BitCount);
    }

    public LogOpportunity Inspect(LogEntry entry, DateTimeOffset now)
    {
        if (entry.Expedition != null) return new(Blocked: L($"Catch {entry.Name} on an Ocean Fishing voyage."));
        if (core.Plans.Catalog is not { } catalog || Services.Objects.LocalPlayer == null || !Services.PlayerState.IsLoaded)
            return new(Blocked: L("Waiting for the fishing log."));
        if (PlanService.JobLevel(FishAccess.Fisher) < entry.Level) return new(Blocked: L($"Needs Fisher level {entry.Level}."));
        if (GameState.CurrentJob != FishAccess.Fisher && GameState.BestGearset(FishAccess.Fisher) < 0)
            return new(Blocked: L("Save a Fisher gearset first."));
        if (catalog.Sources(entry.ItemId).Tome is var tome and not 0 && !ItemUnlocks.IsLearned(tome))
            return new(Blocked: L($"Learn {catalog.ItemName(tome)} first."));
        var trip = Worker.InspectCatch(entry.ItemId, GameState.ScheduleNow, CanExchange);
        if (trip.Problem is { } why) return new(Blocked: why);
        if (trip.RetryIn is { } rest) return new(RetryAt: now + rest);
        return new(trip.TravelCost, now + trip.OpensIn, DepartsAt: now + trip.DepartsIn, ArrivesAt: now + trip.ArrivesIn,
            ClosesAt: now + trip.ClosesIn, Rod: trip.Rod);
    }

    public bool Landed(LogEntry companion) => others?.Caught(companion.ItemId) == true;
    public int CompanionSlots => Math.Max(0, Stock.FreeSlots() - core.Config.Security.MinFreeSlots - 1);

    public void Begin(LogEntry entry, int startingGil) => BeginVisit(entry, startingGil, default, []);

    public void BeginVisit(LogEntry entry, int startingGil, RodMatch rod, IReadOnlyList<LogEntry> companions)
    {
        if (target != null) return;
        others = null;
        failure = null;
        NeedsReview = stopping = betweenWindows = TryLater = false;
        restock = new BaitRestock();
        if (Recorded(entry) != false) return;
        if (StartBlocker() is { } busy) { failure = busy; NeedsReview = true; return; }
        var trip = Inspect(entry, DateTimeOffset.UtcNow);
        if (trip.Blocked is { } blocked) { failure = blocked; return; }
        if (companions.Count != 0 && trip.Rod?.CanLead(rod) == true)
        {
            // Leave room for the lead even if all the optional catches arrive first.
            var extra = CompanionSlots;
            if (extra > 0)
                others = new RodCompanions(rod, companions.Take(extra).Select(e => e.ItemId))
                {
                    MayHook = id => CompanionSlots > 0 && companions.Any(e => e.ItemId == id && Recorded(e) == false),
                };
        }
        target = entry;
        Worker.Begin([new GatherTarget(entry.ItemId, Supply.Fish, 1, 1)],
            _ => Worker.Caught(entry.ItemId) == 0 && Recorded(entry) == false ? 1 : 0,
            () => NoReductions, (_, _) => { }, restockable: CanExchange, allowUpkeep: false, rodCompanions: others);
    }

    public void Tick()
    {
        if (target == null || fisher == null) return;
        if (settleBy != null) { SettlePurchase(); return; }
        if (!stopping)
        {
            if (fisher.ManualGear)
            {
                NeedsReview = true;
                failure = L("Finish your current fishing session before resuming.");
                RequestStop();
                return;
            }
            var recorded = Recorded(target);
            if (recorded == null) failure = L("The game has not supplied the fishing log.");
            if (recorded != false || fisher.Caught(target.ItemId) > 0) RequestStop();
            if (settleBy != null) return; // A pending purchase already received its settlement tick.
        }
        if (exchange is { } buyer)
        {
            if (!core.Config.Fishing.BuyBait) { failure = L("Buying bait is switched off."); RequestStop(); return; }
            if (Scene.Busy) return;
            buyer.Tick();
            if (!buyer.Finished) return;
            failure = buyer.Failure;
            NeedsReview = buyer.NeedsReview || buyer.Unsettled;
            exchange = null;
            if (failure == null && !restock.Received(GameState.BagCount(restock.Pending)))
                failure = L("The exchange did not hand over the requested bait.");
            if (failure != null) { RequestStop(); return; }
            fisher.BaitRestocked();
        }
        // A catch or its cleanup uses fishing actions and enabled buttons. Trips and shops can send addon callbacks.
        if (Scene.Busy && !fisher.Idle && !fisher.HandlingCatch) return;
        fisher.Tick();
        if (fisher.Failure is { } why)
        {
            // The fisher has already begun reeling in on failure.
            failure ??= why;
            NeedsReview |= fisher.NeedsReview;
            stopping = true;
        }
        if (stopping && fisher.Idle)
        {
            if (fisher.GearOut)
            {
                NeedsReview = true;
                failure = L("Put the rod away or close the spearfishing window, then resume.");
            }
            target = null;
        }
        else if (!stopping && (fisher.Waiting || MissedWindowAtStand(target.ItemId)))
        {
            // Waiting for a window the survey can name, or for every usable spot to rest: other fish go first either way.
            betweenWindows = fisher.Windowed(target.ItemId) && Inspect(target, DateTimeOffset.UtcNow).Blocked == null;
            if (!betweenWindows)
            {
                TryLater = true;
                failure = L($"No fishing spot for {target.Name} is any use right now.");
            }
            RequestStop();
        }
        else if (!stopping && fisher.RestockBait is var bait and not 0) BuyBait(bait);
    }

    private bool MissedWindowAtStand(uint item)
    {
        if (fisher?.WaitingForWindow != true || GameState.ScheduleNow < fisher.CurrentWindowCloses || DateTime.UtcNow < nextWindowCheck) return false;
        nextWindowCheck = DateTime.UtcNow.AddSeconds(3);
        return FishingRecords.WaitElsewhere(fisher.WaitFor(item), fisher.LeadFor(item));
    }

    public void RequestStop()
    {
        if (target == null || stopping) return;
        stopping = true;
        SettlePurchase();
    }

    /// <summary>
    /// A stop lets a purchase already sent arrive and the shop's windows close before the fisher ends: cut off, it would stay unconfirmed
    /// and hold up every later purchase.
    /// </summary>
    private void SettlePurchase()
    {
        var shopper = fisher?.ActiveShopper is { MustLeaveFirst: true } visit ? visit : null;
        var open = shopper != null || exchange?.MustSettleFirst == true;
        if (open) settleBy ??= DateTime.UtcNow + StopShoppingRule.Within;
        if (open && DateTime.UtcNow < settleBy)
        {
            if (Scene.Busy) return;
            shopper?.RequestPause(beforeNextPurchase: true);
            shopper?.Tick();
            exchange?.SettleOnly();
            exchange?.Tick();
            if (shopper?.NeedsReview == true) unsettled = shopper.Status;
            else if (exchange is { Unsettled: true } or { NeedsReview: true }) unsettled = exchange.Status;
            return;
        }
        exchange?.Cancel();
        var problem = unsettled ?? (exchange is { NeedsReview: true } ? exchange.Failure : open ? StopShoppingRule.Unsettled : settleBy != null ? core.Recovery.Blocker : null);
        settleBy = null;
        unsettled = null;
        exchange = null;
        if (problem != null) (NeedsReview, failure) = (true, problem);
        fisher?.Stop(); // Subsequent ticks finish reeling in or leaving the spearfishing node.
    }

    public void Cancel()
    {
        if (target == null) return;
        exchange?.Cancel();
        exchange = null;
        fisher?.Stop(now: true);
        target = null;
        stopping = false;
        settleBy = null;
        unsettled = null;
    }

    public void Reset()
    {
        Cancel();
        fisher?.Dispose();
        fisher = null;
        others = null;
        exchanges.Clear();
        baitBuyer.ForgetTurnedAway();
        spending.Reset(core.Config.Security.MaxGilPerRun);
        failure = null;
        stopping = betweenWindows = NeedsReview = TryLater = false;
    }

    private long? GilLeft() => spending.Remaining(core.Config.Security.MaxGilPerRun);

    private bool CanExchange(uint bait)
        => core.Config.Fishing.BuyBait && ExchangeFor(bait) is { Cost: > 0 } offer
            && GameState.CurrencyCount(offer.CurrencyItemId) >= offer.Cost;

    private ExchangeOffer? ExchangeFor(uint bait)
    {
        var zone = Services.ClientState.TerritoryType;
        if (DateTimeOffset.UtcNow >= refreshExchanges || exchangeTerritory != zone)
        {
            exchanges.Clear();
            refreshExchanges = DateTimeOffset.UtcNow.AddSeconds(10);
            exchangeTerritory = zone;
        }
        if (exchanges.TryGetValue(bait, out var known)) return known;
        // A log run can spend the gatherers' scrips already held on tackle.
        var offer = core.Plans.BookOffer(bait);
        return exchanges[bait] = offer != null && core.Plans.Catalog!.Collectables.Any(c =>
            c.ClassJobId is 16 or 17 or 18 && c.Currency == offer.CurrencyItemId) ? offer : null;
    }

    private void BuyBait(uint bait)
    {
        var catalog = core.Plans.Catalog!;
        var held = GameState.BagCount(bait);
        if (held > 0) { fisher!.BaitRestocked(); return; }
        if (core.Config.Fishing.BuyBait && ExchangeFor(bait) is { } offer
            && catalog.Gather.Fish(target!.ItemId) is { } fish)
        {
            var wanted = SpotChoice.BaitToBuy(fish, 1, core.Config.Fishing.SpareBait);
            var amount = FishingRecords.BaitExchangeAmount(wanted, offer.Cost, offer.Units, GameState.CurrencyCount(offer.CurrencyItemId));
            if (amount > 0 && restock.Order(bait, held))
            {
                exchange = baitBuyer;
                exchange.Begin([new BookOrder(bait, offer, amount)]);
                return;
            }
        }
        failure = L($"Bring more {catalog.ItemName(bait)} to catch {target!.Name}.");
        RequestStop();
    }

    private static void Log(string text, bool problem)
    {
        if (problem) Services.Log.Warning("Fishing log: {Message}", text);
        else Services.Log.Information("Fishing log: {Message}", text);
    }
}
