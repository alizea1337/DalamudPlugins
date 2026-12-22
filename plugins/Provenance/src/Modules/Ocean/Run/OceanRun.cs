using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Run;
using Provenance.Core.Workers;
using Provenance.Core.Workers.Fishing;
using Provenance.Modules.Ocean.Game;
using Provenance.Modules.Ocean.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Ocean.Run;

internal sealed class OceanRun(CoreContext core) : IActivity
{
    public const string Key = "ocean";
    private readonly OceanBoarding boarding = new();
    private readonly OceanAngler angler = new(core);
    private readonly VendorSpending tackleBudget = new();
    private Shopper? tackleShop;
    /// <summary>The baits <see cref="tackleShop"/> was sent for.</summary>
    private uint[] tackleWanted = [];
    private bool prepared;
    private VoyageProgress? progress;
    private FishGuideLanding? landing;
    private uint shipTerritory;
    private string landingOutcome = "";
    private IReadOnlySet<uint>? missing;
    private Func<uint, bool?> recorded = _ => null;
    private ulong character;
    private DateTimeOffset registration, equipBy, nextEquip;
    private bool ruby, boardingStarted, missions;
    private OceanPreset? preset;
    private (uint Route, int Stop, bool Current, uint Weather) lastWater;
    private DateTimeOffset refreshPreset;
    private DateTimeOffset? waitingForResult;
    private bool guideUnavailable;
    private string? lastStage;
    private (uint Status, int Stop, bool Spectral, bool Fishing)? lastPhase;
    private OceanResultRaw? lastResultRaw;
    private long lastResultLog;
    private readonly VoyageResultSettle settle = new();
    private (uint Route, int Stop)? openStop;
    private DateTime openedAt;
    private bool sawOpen, sawSailing, stopClockUsed;

    public string Name => Key;
    public string BusyMessage => L("An Ocean Fishing voyage is under way.");
    public bool Active => progress != null;
    public bool Paused => false;
    public bool Working => Active;
    public RunWork Work => RunWork.Fishing;
    public bool ReelingIn => angler.ReelingIn;
    public string? StatusLine => Active ? Status : null;
    public string Status { get; private set; } = "";
    public string Detail { get; private set; } = "";
    public bool Problem { get; private set; }
    public uint Points { get; private set; }
    public string Rewards { get; private set; } = "";
    public int StopNumber { get; private set; }
    public IReadOnlyList<string> MissionLines { get; private set; } = [];
    public bool ForGuide => missing != null;
    /// <summary>The route sailed, once the voyage knows it.</summary>
    public OceanRoute? Route => progress is { RouteId: > 0 } p ? Catalog?.Route(p.RouteId) : null;

    private OceanCatalog? Catalog => core.Plans.Catalog?.Part<OceanCatalog>();
    private static DateTimeOffset Now => DateTimeOffset.FromUnixTimeSeconds(GameState.ServerTime());
    private static bool Loading => Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51];
    private static bool InDuty => Services.Condition[ConditionFlag.BoundByDuty] || Services.Condition[ConditionFlag.BoundByDuty56]
        || Services.Condition[ConditionFlag.BoundByDuty95];

    public string? Start() => Start(null);

    public string? StartForGuide(FishGuideVoyage guide) => Start(guide);

    private string? Start(FishGuideVoyage? guide)
    {
        var guideIds = guide?.Missing;
        if (Active) return BusyMessage;
        if (core.Activities.Blocker(this, usesJournal: true) is { } busy) return busy;
        // The voyage fishes with Provenance's own rod: AutoHook (whose own ocean trips players may use otherwise) is paused for it.
        if (OtherPlugins.StartBlocker(RunWork.Fishing, lookFirst: true) is { } other) return other;
        if (core.PlaceTest.Running) return L("Finish the trip on the Places page first.");
        if (!Services.ClientState.IsLoggedIn || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId == 0
            || Loading || Services.Objects.LocalPlayer is not { IsDead: false }) return L("Wait for your character to finish loading.");
        if (core.Angler.Active || Fisher.GearInUse || core.Activities.All.Any(a => a.ReelingIn))
            return L("Put away your fishing gear before starting a voyage.");
        if (Catalog is not { Routes.Count: > 0 } catalog) return L("The voyage data is still loading.");
        var ship = OceanDuty.Read();
        if (ship == null && InDuty) return L("Leave your current duty before starting a voyage.");
        if (ship?.Finished == true) return L("This voyage is already over.");
        if (GameState.CurrentJob != FishAccess.Fisher && (ship != null || GameState.BestGearset(FishAccess.Fisher) < 0))
            return L("Equip Fisher or save a Fisher gearset first.");
        if (BagBlocker() is { } bags) return bags;

        var now = Now;
        var opens = now;
        var routeId = ship?.RouteId ?? 0;
        ruby = core.Config.Ocean.RubyRoute;
        var limit = core.Config.Security.MaxRunMinutes;
        if (ship == null)
        {
            if (Navigator.CantMove is { } cantMove) return cantMove;
            var available = new Dictionary<uint, bool>();
            var possible = new Dictionary<uint, int>();
            var level = PlanService.JobLevel(FishAccess.Fisher);
            int MissingOn(OceanRoute route)
            {
                if (!possible.TryGetValue(route.Id, out var count))
                {
                    bool Bait(uint id)
                    {
                        if (!available.TryGetValue(id, out var held))
                            available[id] = held = GameState.BagCount(id) > 0 || core.Config.Fishing.BuyBait && HarbourOffer(id) != null;
                        return held;
                    }
                    possible[route.Id] = count = OceanBoarding.RouteUnlocked(route) ?
                        OceanTargets.MissingOn(catalog, route, guideIds!, Bait, fish => CanFish(fish, level)) : 0;
                }
                return count;
            }
            var found = false;
            // Each family has one departure per slot. For a Fish Guide run compare the two by missing entries.
            foreach (var sailing in catalog.Sailings(now, guideIds == null ? 1 : 144))
            {
                if (!VoyageProgress.CanWait(now, sailing.Opens, limit)) break;
                if (guideIds == null)
                {
                    if (!OceanBoarding.RouteUnlocked(ruby ? sailing.Ruby : sailing.Indigo))
                        return L("The selected voyage is locked. Check the route with Dryskthota in Limsa Lominsa.");
                }
                else
                {
                    var indigo = MissingOn(sailing.Indigo);
                    var rubyCount = MissingOn(sailing.Ruby);
                    if (indigo == 0 && rubyCount == 0) continue;
                    ruby = rubyCount > indigo || rubyCount == indigo && core.Config.Ocean.RubyRoute;
                }
                opens = sailing.Opens;
                routeId = (ruby ? sailing.Ruby : sailing.Indigo).Id;
                found = true;
                break;
            }
            if (!found) return guideIds == null ? L("There is too little time left to register and finish this voyage.")
                : L("No unlocked sailing with a missing Fish Guide entry is available within the waiting time.");
        }
        missing = guideIds;
        recorded = guide?.Recorded ?? (_ => null);
        missions = guideIds == null && core.Config.Ocean.FocusVoyageMissions;
        character = Services.PlayerState.ContentId;
        registration = opens;
        log.Clear();
        var voyage = progress = new VoyageProgress(now, opens, limit, routeId);
        landing = guide == null ? null : new(guide.TrackCatches(() => angler.OwnsCatch(voyage.RouteId)), voyage.Deadline);
        shipTerritory = 0;
        landingOutcome = "";
        equipBy = now.AddSeconds(20);
        nextEquip = default;
        boardingStarted = false;
        prepared = false;
        tackleShop = null;
        tackleBudget.Reset(core.Config.Security.MaxGilPerRun);
        StopNumber = 0;
        Points = 0;
        Rewards = "";
        MissionLines = [];
        Problem = false;
        Detail = "";
        lastStage = null;
        lastPhase = null;
        lastResultRaw = null;
        lastResultLog = 0;
        settle.Reset();
        openStop = null;
        sawOpen = sawSailing = stopClockUsed = false;
        refreshPreset = default;
        waitingForResult = null;
        guideUnavailable = false;
        lastWater = default;
        preset = null;
        Travel.AdvancedUnstuck = core.Config.Security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(core.Config.Security.StuckSeconds, 3, 30));
        core.Config.LastLoop = Key;
        core.Config.Save();
        DebugLog.BeginSession(Key);
        Stage(ship == null ? L("Preparing for registration") : L("Joining the voyage already under way"));
        return null;
    }

    private string? BagBlocker() => Stock.FreeSlots() <= core.Config.Security.MinFreeSlots
        ? L("Your bags have reached the free-slot limit in Settings.") : null;

    public void Tick()
    {
        if (progress == null) { angler.TickStopping(); return; }
        var now = Now;
        if (!Services.ClientState.IsLoggedIn || Services.Condition[ConditionFlag.LoggingOut] ||
            Services.PlayerState.IsLoaded && Services.PlayerState.ContentId != 0 && Services.PlayerState.ContentId != character)
        {
            Stop(L("The character changed or logged out."), true, true);
            return;
        }
        var transferring = Loading || !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer == null;
        var ship = transferring ? null : OceanDuty.Read();
        if (ship != null) TracePhase(ship);
        if (ship != null && !progress.AcceptsRoute(ship.RouteId))
        {
            Stop(L("A different voyage started. Start again aboard to fish this route."), true);
            return;
        }
        if (landing != null)
        {
            landing.Observe();
            if (ship is { RouteId: > 0 }) shipTerritory = Services.ClientState.TerritoryType;
            if (landing.Returning)
            {
                if (!transferring && Services.Objects.LocalPlayer!.IsDead) { Stop(L("Your character is unable to continue."), true); return; }
                if (Settled(ship) is { } result && Rewards.Length == 0) RememberResult(result);
                angler.TickStopping();
                var place = FishGuideLanding.Place(transferring, ship != null, InDuty, Services.ClientState.TerritoryType, shipTerritory);
                landing.Tick(now, place, core.Config.LogbookSellWhenLow, transferring ? 0 : Stock.FreeSlots());
                if (landing.Finished) Stop(landingOutcome);
                else Stage(landing.Status);
                return;
            }
            // The player can leave the results window before the director supplies their reward totals.
            if (!transferring && !InDuty && ship == null && shipTerritory != 0 && Services.ClientState.TerritoryType == 129 &&
                TryLanding(now, L("Back at the harbour after the Fish Guide voyage."))) return;
        }
        var inDuty = InDuty;
        var state = progress.Observe(now, ship != null, ship?.Finished == true, inDuty, transferring,
            Catalog?.Route(progress.RouteId)?.DutyId ?? 0, inDuty && !transferring ? Services.Duty.ContentFinderCondition.RowId : 0);
        if (state == VoyageState.DifferentDuty) { Stop(L("A different duty started."), true); return; }
        if (state == VoyageState.Expired) { Stop(L("The voyage reached its run time limit.")); return; }
        if (state == VoyageState.Left) { Stop(L("The voyage could no longer be found. Check the duty and the results in game."), true); return; }
        if (transferring || state == VoyageState.ChangingArea) return;
        if (state == VoyageState.Completed && ship != null)
        {
            if (Settled(ship) is not { } result)
            {
                if (TryLanding(now, L("Voyage complete."))) return;
                waitingForResult ??= now;
                Stage(L("Waiting for the voyage results"));
                if (now - waitingForResult >= TimeSpan.FromSeconds(15)) Stop(L("Voyage complete. The final rewards were unavailable."));
                return;
            }
            RememberResult(result);
            if (!TryLanding(now, L($"Voyage complete. {Points:N0} points."))) Stop(L($"Voyage complete. {Points:N0} points."));
            return;
        }
        if (Services.Objects.LocalPlayer!.IsDead) { Stop(L("Your character is unable to continue."), true); return; }
        if (BagBlocker() is { } bags)
        {
            if (ship == null || !TryLanding(now, L("Fishing stopped at your free-slot limit."),
                    windingDownCast: landing != null && angler.OwnsCatch(progress.RouteId))) Stop(bags, true);
            return;
        }
        if (ship == null)
        {
            if (GameState.CurrentJob != FishAccess.Fisher)
            {
                if (now >= equipBy) { Stop(L("Could not change to Fisher."), true); return; }
                if (now >= nextEquip && !Scene.Busy)
                {
                    var set = GameState.BestGearset(FishAccess.Fisher);
                    if (set < 0) { Stop(L("Save a Fisher gearset first."), true); return; }
                    GameState.EquipGearset(set);
                    nextEquip = now.AddSeconds(3);
                }
                return;
            }
            if (!PrepareTackle(now)) return;
            if (!boardingStarted) { boarding.Start(Catalog?.Route(progress.RouteId), registration); boardingStarted = true; }
            boarding.Tick();
            if (boarding.Failure is { } failure) { Stop(failure, true); return; }
            Stage(boarding.Status);
            return;
        }
        if (ship.RouteId == 0) { Stage(L("Waiting for the ship’s route")); return; }
        if (GameState.CurrentJob != FishAccess.Fisher) { Stop(L("You are no longer on Fisher."), true); return; }
        AtSea(ship, now);
    }

    private bool TryLanding(DateTimeOffset now, string outcome, bool windingDownCast = false)
    {
        if (landing?.ReturnForSale(now, core.Config.LogbookSellWhenLow, Stock.FreeSlots(), windingDownCast) != true) return false;
        angler.Stop();
        Detail = landingOutcome = outcome;
        Stage(landing.Status);
        return true;
    }

    private void RememberResult(OceanVoyageResult result)
    {
        Points = result.Points;
        Rewards = L($"{result.Experience:N0} EXP · {result.PurpleScrips:N0} {core.Plans.Catalog!.ItemNamePlural(33914)} · {result.OrangeScrips:N0} {core.Plans.Catalog.ItemNamePlural(41785)}");
        var bonuses = result.Bonuses.Distinct().Select(id => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.IKDContentBonus>()
            .GetRowOrDefault(id)?.Objective.ExtractText()).Where(label => !string.IsNullOrWhiteSpace(label)).ToArray();
        if (bonuses.Length > 0) Rewards += "\n" + string.Join(" · ", bonuses);
    }

    private static bool CanFish(FishInfo fish, int level) => FishAccess.NeededActions(fish).All(action => FishAccess.Learned(action, level));

    /// <summary>Limsa Lominsa Lower Decks: the docks, and the bait vendors beside them.</summary>
    private const uint Harbour = 129;

    private VendorOffer? HarbourOffer(uint item)
        => core.Plans.Catalog?.Vendors.For(item).Where(o => o.TerritoryId == Harbour &&
            (core.Config.Buying.VendorMaxPrice == 0 || o.Price <= core.Config.Buying.VendorMaxPrice))
            .OrderBy(o => o.Price).FirstOrDefault();

    private bool PrepareTackle(DateTimeOffset now)
    {
        if (prepared) return true;
        if (now >= registration.AddMinutes(15)) { Stop(L("Registration closed before boarding."), true); return false; }
        if (tackleShop == null)
        {
            if (core.Config.Fishing.BuyBait)
            {
                var needed = new List<Purchase>();
                var level = PlanService.JobLevel(FishAccess.Fisher);
                var catalog = Catalog!;
                if (catalog.Route(progress!.RouteId) is not { } route) { Stop(L("The selected voyage could not be found."), true); return false; }
                foreach (var id in OceanTargets.TackleFor(catalog, route, missing,
                             bait => GameState.BagCount(bait) > 0 || HarbourOffer(bait) != null, fish => CanFish(fish, level)))
                    if (OceanTargets.BaitToBuy(GameState.BagCount(id), core.Config.Fishing.SpareBait) is > 0 and var amount && HarbourOffer(id) is { } offer)
                        needed.Add(new(id, amount, offer));
                if (needed.Count > 0)
                {
                    tackleShop = new Shopper(core, (text, _) => Note(text),
                        () => tackleBudget.Remaining(core.Config.Security.MaxGilPerRun), tackleBudget);
                    tackleWanted = needed.Select(p => p.ItemId).ToArray();
                    tackleShop.Begin(needed);
                }
            }
            if (tackleShop == null) { prepared = true; return true; }
        }
        tackleShop.Tick();
        Stage(tackleShop.Status);
        if (!tackleShop.Finished) return false;
        if (tackleShop.Failure is { } problem)
        {
            // Only a top-up failed: the voyage sails with the bait at hand, unless the player took over, the character isn't in Limsa
            // (registering would pay for a teleport there), a purchase is still to be checked or a window of the visit stays open.
            if (tackleShop.SteeredAway || core.Recovery.Blocker != null || Services.ClientState.TerritoryType != Harbour
                || !OceanTargets.SailsWithoutTopUp(tackleWanted.Select(id => GameState.BagCount(id)))) { Stop(problem, true); return false; }
            if (tackleShop.StillLeaving()) return false;
            if (Interact.Menu() != null || Interact.IsOpen("Shop") || Interact.IsOpen("Talk") || Interact.IsOpen("SelectYesno")) { Stop(problem, true); return false; }
            Note(L("Couldn't top up the bait; sailing with what's in your bags."));
        }
        tackleShop = null;
        return prepared = true;
    }

    private void AtSea(OceanDutySnapshot ship, DateTimeOffset now)
    {
        var catalog = Catalog!;
        UpdateScore(ship);
        if (!ship.Fishing || ship.StopIndex is < 0 or > 2)
        {
            if (preset != null) { angler.Stop(); preset = null; }
            refreshPreset = default;
            Stage(L("Sailing to the next fishing ground"));
            return;
        }
        ship = WithStopClock(ship);
        var water = (ship.RouteId, ship.StopIndex, ship.Spectral, ship.WeatherId);
        if (now >= refreshPreset || water != lastWater)
        {
            var unfinished = missions ? ship.Missions.Where(m => catalog.Missions.TryGetValue(m.Id, out var objective)
                && m.Count < objective.Required).Select(m => m.Id).ToArray() : null;
            var level = PlanService.JobLevel(FishAccess.Fisher);
            guideUnavailable = false;
            bool? ReadGuide(uint id)
            {
                if (missing?.Contains(id) != true) return true;
                var read = recorded(id);
                if (read == null) guideUnavailable = true;
                return read;
            }
            preset = OceanTargets.ForStop(catalog, ship.RouteId, ship.StopIndex, ship.Spectral, missing != null,
                ReadGuide, ship.WeatherId,
                id => GameState.BagCount(id) > 0, activeMissions: unfinished, canFish: fish => CanFish(fish, level));
            lastWater = water;
            refreshPreset = now.AddSeconds(2);
            MissionLines = ship.Missions.Where(m => catalog.Missions.ContainsKey(m.Id))
                .Select(m => $"{catalog.Missions[m.Id].Name}  {m.Count}/{catalog.Missions[m.Id].Required}").ToArray();
        }
        if (preset == null)
        {
            // Stopping only asks for the reel-in; its own tick carries it out, within its time limit.
            if (angler.ReelingIn) angler.TickStopping();
            else angler.Stop();
            Stage(L("Waiting for a catch with usable bait at this stop"));
            Detail = L("The next fishing ground and changes in weather or current are checked automatically.");
            return;
        }
        Stage(ship.Spectral ? L($"{preset.Stop.Name} · Spectral current") : preset.Stop.Name);
        angler.Tick(ship, preset);
        Detail = angler.Status;
        if (guideUnavailable) Detail += L(" · Fish Guide unavailable. Fishing for voyage points until it can be read.");
        if (preset.Skipped != null && !preset.Collection) Detail += $" · {preset.Skipped.Name}: {preset.SkipReason}";
        if (angler.Failure is { } problem) Stop(problem, true);
    }

    /// <summary>The snapshot with the stop's own clock standing in for a director clock still on the last stop (<see cref="OceanAngling.StopSecondsLeft"/>).</summary>
    private OceanDutySnapshot WithStopClock(OceanDutySnapshot ship)
    {
        var stop = (ship.RouteId, ship.StopIndex);
        if (openStop != stop)
        {
            // A stop seen opening after sailing has its whole length ahead; one joined part-way does not. The first stop
            // follows boarding, not a stop change, and keeps the director's clock.
            openStop = stop;
            openedAt = DateTime.UtcNow;
            sawOpen = sawSailing && ship.StopIndex > 0;
            sawSailing = false;
            DebugLog.Write(Key, $"stop {ship.StopIndex} open: seen opening {sawOpen}, seconds left {ship.SecondsLeft} (clock {ship.ClockLeft:0.0}, offset {ship.ClockOffset}, length {ship.StopSeconds})");
        }
        var since = (DateTime.UtcNow - openedAt).TotalSeconds;
        var seconds = OceanAngling.StopSecondsLeft(ship.SecondsLeft, since, sawOpen, ship.StopSeconds);
        var used = seconds != ship.SecondsLeft;
        if (used != stopClockUsed)
        {
            stopClockUsed = used;
            DebugLog.Write(Key, used ? $"[!] director clock says {ship.SecondsLeft} s left {since:0} s into stop {ship.StopIndex} (clock {ship.ClockLeft:0.0}, offset {ship.ClockOffset}); using the stop's own clock ({seconds} s)"
                : $"director clock agrees again: {ship.SecondsLeft} s left at stop {ship.StopIndex}");
        }
        return used ? ship with { SecondsLeft = seconds } : ship;
    }

    /// <summary>The voyage's result once a trusted read has held still (<see cref="VoyageResultSettle"/>); null meanwhile.</summary>
    private OceanVoyageResult? Settled(OceanDutySnapshot? ship)
    {
        var result = ship?.Result;
        return settle.Observe(result?.Source ?? VoyageResultSource.None, result?.Read ?? default, Environment.TickCount64 / 1000.0) ? result : null;
    }

    /// <summary>Debug log only, on change: the director's phase across stop changes, and every raw value a result was chosen from.</summary>
    private void TracePhase(OceanDutySnapshot ship)
    {
        // Any frame the director isn't fishing (sailing, a new zone) means the next stop is seen opening.
        if (!ship.Fishing) sawSailing = true;
        var phase = (ship.Status, ship.StopIndex, ship.Spectral, ship.Fishing);
        if (phase != lastPhase)
        {
            lastPhase = phase;
            DebugLog.Write(Key, $"duty: status {ship.Status} stop {ship.StopIndex} spot {ship.SpotId} route {ship.RouteId} fishing {ship.Fishing} "
                + $"spectral {ship.Spectral} weather {ship.WeatherId}; seconds left {ship.SecondsLeft} (clock {ship.ClockLeft:0.0}, offset {ship.ClockOffset})");
        }
        // While the game fills the result the values can change every frame: a new source at once, other changes once a second.
        if (ship.ResultRaw is { } raw && raw != lastResultRaw
            && (raw.Source != lastResultRaw?.Source || Environment.TickCount64 - lastResultLog >= 1000))
        {
            lastResultRaw = raw;
            lastResultLog = Environment.TickCount64;
            DebugLog.Write(Key, $"result read (raw, unchecked): director points 0x{raw.DirectorPoints:X8} exp {raw.DirectorExperience} scrips {raw.DirectorScrip1}/{raw.DirectorScrip2}; "
                + $"results table {raw.TableRows} rows, own row {raw.OwnRow} points {raw.TablePoints}; "
                + (raw.WindowShown ? $"result window score {raw.WindowScore} total {raw.WindowTotal} exp {raw.WindowExperience}" : "result window not shown")
                + $"; trusted source {raw.Source}");
        }
    }

    private void UpdateScore(OceanDutySnapshot ship)
    {
        Points = ship.Points;
        if (ship.StopIndex is >= 0 and <= 2) StopNumber = ship.StopIndex + 1;
    }

    private void Stage(string text)
    {
        Status = text;
        if (lastStage == text) return;
        lastStage = text;
        Note(text);
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        reason ??= L("Voyage stopped.");
        progress = null;
        landing?.Close();
        if (landing?.Failure is { } saleProblem) { reason = saleProblem; problem = true; }
        landing = null;
        tackleShop?.Cancel();
        tackleShop = null;
        if (boardingStarted && boarding.Stop() is { } queue) reason += " " + queue;
        angler.Stop(now);
        Problem = problem;
        Detail = "";
        Stage(reason);
    }

    private readonly RunLog log = new();

    /// <summary>What the run did, oldest first (the last 50 lines), for the page and the compact card.</summary>
    public IReadOnlyList<CompactLine> Lines => log.Lines;

    public void Note(string text)
    {
        DebugLog.Write(Key, text);
        log.Add(text, Problem);
    }
    public void Unload()
    {
        Stop(L("Provenance was unloaded."), now: true);
        angler.Stop(true);
    }
}
