using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.Chat;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Text;
using Provenance.Core.Workers;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Run;

internal sealed class ArtifactRun
{
    private enum Step { Idle, Buy, Deploy, Scan, Field, Examine, Find, Trader, Talk, List, Confirm, Receipt, Close }
    private readonly CoreContext core;
    private readonly BookBuyer buyer;
    private readonly Travel travel = new();
    private CosmicReadWait readWait = new();
    private Step step;
    private Planet planet;
    private ulong character;
    private CosmicShopItem module = null!;
    private CosmicNpc kaede = null!;
    private uint[] records = [];
    private int[] beforeRecords = [];
    private uint record;
    private int beforeModules, beforeBits, owned;
    private ushort listId;
    private Vector3 mark;
    private bool spoke, menu, quantity, prize, holding;
    private IReadOnlyList<QuestionShape> allowed = [];
    private DateTime by, next;

    public ArtifactRun(CoreContext core)
    {
        this.core = core;
        buyer = new BookBuyer(core, (s, _) => DebugLog.Write("cosmic", s)) { ExactMenu = true, BeforeExchange = SavePurchase };
    }

    public bool Done => step == Step.Idle;
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }

    public bool TryStart(Planet p)
    {
        var catalog = core.Plans.Catalog;
        if (Owner == 0 || core.Config.Cosmic.PendingPurchase != null ||
            catalog?.Cosmic().Shop.FirstOrDefault(x => x.Planet == p && x.Dronebits && x.Count == 1) is not { } entry ||
            CosmicData.DroneTrader(p) is not { } npc || Game.Cosmic.ActiveMission != 0 || MechOperation.PlayerOwns(false, false) != null ||
            ArtifactSearch.AppraisalOpen || ArtifactSearch.Dialogue) return false;
        records = ArtifactSearch.Records(p);
        if (records.Length != 3 || GameState.CurrentJob is < 8 or > 18) return false;
        var marker = ArtifactSearch.Mark(p);
        beforeRecords = Counts();
        beforeBits = GameState.CurrencyCount(p.Dronebit());
        beforeModules = GameState.BagCount(entry.ItemId);
        Failure = null;
        planet = p; module = entry; kaede = npc; character = Owner;
        readWait = new();
        var saved = SavedModule();
        if (saved != null && (saved.Consumed(Owner, entry.ItemId, beforeModules, marker.HasValue || beforeRecords.Sum() > 0) ||
            !saved.Issued && beforeModules <= saved.Keep))
        { ReplaceModule(null); saved = null; }
        if (saved is { Issued: true })
        {
            if (saved.NeedsReview) return false;
            Listen();
            Set(Step.Scan, L("Checking the previous drone launch and its marked site"), 35);
            return true;
        }
        var action = CosmicSideRules.Artifact(marker.HasValue, beforeRecords.Sum(), beforeModules, beforeBits, entry.Cost,
            ProtectModules, CosmicPlanner.DronebitCost(core.Config.Cosmic, catalog.Cosmic(), p));
        if (saved != null && action is not (ArtifactWork.Retrieve or ArtifactWork.Appraise))
        {
            if (!saved.CanLaunch(Owner, entry.ItemId, beforeModules))
            { Fail(L("The drone module count changed after purchase. Check your modules and map before starting another search.")); return true; }
            action = ArtifactWork.Deploy;
        }
        if (action == ArtifactWork.None) return false;
        if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots)
        { Fail(L("Make room in your bags before starting an artifact search.")); return true; }
        Listen();
        Game.Cosmic.CloseBoard();
        switch (action)
        {
            case ArtifactWork.Retrieve: Field(marker!.Value); break;
            case ArtifactWork.Appraise: Appraise(records[Array.FindIndex(beforeRecords, n => n > 0)]); break;
            case ArtifactWork.Deploy: Set(Step.Deploy, L("Launching the reconnaissance drone")); break;
            case ArtifactWork.Buy:
                var offer = CosmicExchange.Offer(entry, p, catalog);
                if (offer == null) { Fail(L("Could not read Kaede's drone module exchange.")); break; }
                buyer.Begin([new BookOrder(entry.ItemId, offer, 1)]);
                Set(Step.Buy, L("Buying one drone module from Kaede"), 240); break;
        }
        return true;
    }

    private int[] Counts() => records.Select(id => GameState.BagCount(id)).ToArray();
    private void Listen()
    {
        if (holding) return;
        Services.Chat.LogMessage += OnLog;
        holding = true;
    }
    private bool ProtectModules => core.Config.Cosmic.Goal == CosmicGoal.ShoppingList || core.Config.Cosmic.Shopping.Count > 0;
    private static ulong Owner => Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
    private ArtifactModule? SavedModule() => (core.Config.Cosmic.ArtifactModules ??= []).FirstOrDefault(r => r.Owner == Owner && r.Item == module.ItemId);

    private void ReplaceModule(ArtifactModule? value)
    {
        var list = core.Config.Cosmic.ArtifactModules;
        list.RemoveAll(r => r.Owner == Owner && r.Item == module.ItemId);
        if (value != null) list.Add(value);
        core.Config.Save();
    }

    private bool SavePurchase(int held, int balance, int count)
    {
        var settings = core.Config.Cosmic;
        if (settings.PendingPurchase != null || Owner == 0 || count != 1 || SavedModule() != null || held != beforeModules || balance != beforeBits ||
            core.Plans.Catalog is not { } catalog || (long)balance - CosmicPlanner.DronebitCost(settings, catalog.Cosmic(), planet) < module.Cost) return false;
        settings.PendingPurchase = new(module.ItemId, module.Currency, held, balance, 1, module.Cost, 1);
        settings.PurchaseOwner = Owner; settings.PendingArtifactModule = true;
        core.Config.Save();
        return true;
    }

    // Both the live exchange and the normal run's interrupted-exchange recovery call this after the exact bag and currency receipt.
    internal static bool RecordPurchased(CosmicSettings settings, ExchangeBalance receipt)
    {
        if (!settings.PendingArtifactModule) return false;
        var modules = settings.ArtifactModules ??= [];
        modules.RemoveAll(r => r.Owner == settings.PurchaseOwner && r.Item == receipt.Item);
        modules.Add(new(settings.PurchaseOwner, receipt.Item, receipt.OwnedBefore));
        return true;
    }
    private void OnLog(ILogMessage message)
    {
        if (step is Step.Confirm or Step.Receipt && message.LogMessageId == 11383) prize = true;
    }

    private void Field(Vector3 at)
    {
        mark = at;
        travel.GoTo(L("the marked artifact"), planet.Territory(), new(at.X, at.Z), 3f,
            () => ArtifactSearch.AtMark(mark)?.Position, at.Y == 0 ? null : at.Y);
        Set(Step.Field, L("Travelling to the marked artifact"), 240);
    }

    private void Appraise(uint identified)
    {
        record = identified; owned = GameState.BagCount(record); spoke = menu = quantity = prize = false;
        allowed = Questions.Raw(ArtifactSearch.Appraisal, 1, 6);
        travel.GoTo("Kaede", planet.Territory(), new(kaede.Position.X, kaede.Position.Z), 3f, () => ArtifactSearch.Npc(kaede.Id)?.Position, kaede.Position.Y, variedEnd: true);
        Set(Step.Trader, L("Taking the ancient record to Kaede"), 240);
    }

    public void Tick()
    {
        if (Done) return;
        var now = DateTime.UtcNow;
        var unavailable = StellarPlayer.Unavailable(character, planet.Territory(), waitForRevival: false);
        if (readWait.Pending(now, !unavailable)) return;
        if (by != default) by += readWait.ResumedAfter;
        if (unavailable) { Fail(L("The character or mission data could not be read in time.")); return; }
        if (StellarPlayer.LoggedOut || Owner != character || Game.Cosmic.CurrentPlanet != planet || Game.Cosmic.ActiveMission != 0 || MechOperation.PlayerOwns(false, false) != null)
        { Fail(L("An active mission, mech operation or planet change interrupted the artifact search.")); return; }
        if (now >= by)
        {
            if (step == Step.Scan && SavedModule() is { Issued: true } launch)
            {
                ReplaceModule(launch with { NeedsReview = true });
                Fail(L($"The drone launch on {planet.Name()} could not be confirmed. Check your map and modules under Extras."));
            }
            else Fail(L($"Timed out while {Status.TrimEnd('.').ToLowerInvariant()}. Check your map and inventory."));
            return;
        }
        if (step == Step.Buy)
        {
            if (GameState.BagCount(module.ItemId) == beforeModules && GameState.CurrencyCount(planet.Dronebit()) == beforeBits &&
                (long)beforeBits - CosmicPlanner.DronebitCost(core.Config.Cosmic, core.Plans.Catalog!.Cosmic(), planet) < module.Cost)
            { Fail(L("The shopping list now needs the dronebits set aside for the artifact search.")); return; }
            buyer.Tick(); Status = buyer.Status;
            if (!buyer.Finished) return;
            var settings = core.Config.Cosmic;
            if (buyer.Failure != null || settings.PurchaseOwner != Owner || settings.PendingPurchase is not { } receipt ||
                !receipt.Received(GameState.BagCount(module.ItemId), GameState.CurrencyCount(planet.Dronebit())) || !RecordPurchased(settings, receipt))
            { Fail(buyer.Failure ?? L("Could not confirm the drone module and its dronebit price. Check the last planetary exchange.")); return; }
            settings.PendingPurchase = null; settings.PurchaseOwner = 0; settings.PendingArtifactModule = false;
            core.Config.Save();
            beforeModules++;
            Set(Step.Deploy, L("Launching the purchased reconnaissance drone"));
            return;
        }
        if (step is Step.Field or Step.Trader)
        {
            travel.Tick(); Status = travel.Status;
            if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? L("Could not reach the artifact search destination.")); return; }
            if (travel.Current == Travel.State.Arrived)
            {
                if (step == Step.Field) Set(Step.Examine, L("Examining the marked artifact"));
                else Set(Step.Talk, L("Speaking to Kaede about the ancient record"), 50);
            }
            return;
        }
        if (now < next) return;
        next = now.AddMilliseconds(350);
        switch (step)
        {
            case Step.Deploy:
                if (ArtifactSearch.Mark(planet) is { } existing) { Field(existing); break; }
                var saved = SavedModule();
                if (saved == null && ProtectModules) { Finish(L("Kept the drone module for the shopping list.")); break; }
                if (Scene.Busy || ArtifactSearch.Dialogue || beforeModules < 1 || GameState.BagCount(module.ItemId) != beforeModules ||
                    !GameState.CanUse(ActionType.Item, module.ItemId)) break;
                var permit = saved ?? new ArtifactModule(Owner, module.ItemId, beforeModules - 1);
                if (!permit.CanLaunch(Owner, module.ItemId, beforeModules)) { Fail(L("The saved drone module no longer matches your bag.")); break; }
                ReplaceModule(permit with { Issued = true });
                if (!GameState.UseItem(module.ItemId, false)) { ReplaceModule(saved); break; }
                Set(Step.Scan, L("Waiting for the drone's marked site"), 35);
                break;
            case Step.Scan:
                var found = ArtifactSearch.Mark(planet);
                var recovered = found.HasValue ? 0u : records.FirstOrDefault(id => GameState.BagCount(id) > 0);
                if (SavedModule()?.Consumed(Owner, module.ItemId, GameState.BagCount(module.ItemId), found.HasValue || recovered != 0) == true)
                {
                    ReplaceModule(null);
                    if (found.HasValue) Field(found.Value); else Appraise(recovered);
                }
                break;
            case Step.Examine:
                if (Scene.Busy || ArtifactSearch.Dialogue || ArtifactSearch.Mark(planet) is not { } current || Vector3.Distance(current, mark) >= 1 ||
                    ArtifactSearch.AtMark(mark) is not { } target) break;
                if (Interact.RefusalOnFoot(target) is { } refused) { Fail(refused); break; }
                beforeRecords = Counts();
                if (Interact.With(target)) Set(Step.Find, L("Checking the recovered record"), 35);
                break;
            case Step.Find:
                var after = Counts();
                var changed = Enumerable.Range(0, after.Length).Where(i => after[i] != beforeRecords[i]).ToArray();
                if (changed.Length == 1 && after[changed[0]] == beforeRecords[changed[0]] + 1 && ArtifactSearch.Mark(planet) == null)
                    Appraise(records[changed[0]]);
                break;
            case Step.Talk: Talk(); break;
            case Step.List:
                if (GameState.BagCount(record) != owned) { Fail(L("Your ancient record count changed before appraisal.")); break; }
                if (ArtifactSearch.SelectRecord(record, owned, core.Plans.Catalog!.ItemName(record), out listId))
                    Set(Step.Confirm, L("Checking the record and appraisal quantity"));
                break;
            case Step.Confirm:
                if (GameState.BagCount(record) != owned) { Fail(L("The selected record changed before appraisal.")); break; }
                if (Interact.IsOpen("InputNumeric"))
                {
                    if (!quantity && ArtifactSearch.One(listId)) quantity = true;
                    break;
                }
                if (Interact.IsOpen("SelectYesno") && ArtifactSearch.Confirm(listId, core.Plans.Catalog!.ItemName(record), allowed))
                    Set(Step.Receipt, L("Checking Kaede's appraisal and compensation"), 35);
                break;
            case Step.Receipt:
                if (!prize || GameState.BagCount(record) != owned - 1) break;
                if (Interact.IsOpen("ItemInspectionResult") && !ArtifactSearch.CloseResult()) break;
                Set(Step.Close, L("Closing the ancient record appraisal"));
                break;
            case Step.Close:
                if (Interact.IsOpen("ItemInspectionResult") || Scene.Busy) break;
                if (Interact.IsOpen("ItemInspectionList")) { Interact.Close("ItemInspectionList"); break; }
                if (Interact.IsOpen("SelectString")) { ArtifactSearch.Choose(ArtifactSearch.Text(ArtifactSearch.Trader, 14)); break; }
                if (Interact.SkipTalk() || ArtifactSearch.Dialogue) break;
                Finish(L("Kaede appraised the ancient record and awarded compensation."));
                break;
        }
    }

    private void Talk()
    {
        if (!spoke)
        {
            if (Scene.Busy || ArtifactSearch.Dialogue || ArtifactSearch.AppraisalOpen || ArtifactSearch.Npc(kaede.Id) is not { } target) return;
            if (Interact.RefusalOnFoot(target) is { } why) { Fail(why); return; }
            spoke = Interact.With(target); return;
        }
        if (Services.Targets.Target?.BaseId != kaede.Id) { Fail(L("Kaede is no longer selected.")); return; }
        if (menu && Interact.IsOpen("ItemInspectionList")) { Set(Step.List, L("Selecting the ancient record")); return; }
        if (!menu && Interact.IsOpen("SelectString")) menu = ArtifactSearch.Choose(ArtifactSearch.Text(ArtifactSearch.Trader, 11));
        else if (!Interact.IsOpen("SelectYesno")) Interact.SkipTalk();
    }

    private void Set(Step s, string status, int seconds = 22) { step = s; Status = status; by = DateTime.UtcNow.AddSeconds(seconds); next = default; }
    private void Finish(string reason) { Stop(); Status = reason; }
    private void Fail(string reason) { Failure = reason; Finish(reason); }
    public void Stop()
    {
        if (step == Step.Buy) buyer.Cancel();
        if (step is Step.Field or Step.Trader) travel.Cancel();
        if (step is Step.Examine or Step.Talk) Interact.StopApproach();
        if (holding) { Services.Chat.LogMessage -= OnLog; holding = false; }
        step = Step.Idle;
    }
}
