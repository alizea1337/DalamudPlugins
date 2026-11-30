using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.Chat;
using FFXIVClientStructs.FFXIV.Client.Game;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Text;
using Provenance.Core.Workers;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic.Run;

internal sealed class ArtifactRun
{
    private enum Step { Idle, Buy, Deploy, Scan, Field, Examine, Find, Trader, Talk, List, Confirm, Receipt, Close }
    private readonly CoreContext core;
    private readonly BookBuyer buyer;
    private readonly Travel travel = new();
    private Step step;
    private Planet planet;
    private CosmicShopItem module = null!;
    private CosmicNpc kaede = null!;
    private uint[] records = [];
    private int[] beforeRecords = [];
    private uint record;
    private int beforeModules, beforeBits, owned;
    private ushort listId;
    private Vector3 mark;
    private bool spoke, menu, quantity, prize, holding, boughtExtra;
    private IReadOnlyList<QuestionShape> allowed = [];
    private DateTime by, next;

    public ArtifactRun(CoreContext core)
    {
        this.core = core;
        buyer = new BookBuyer(core, (s, _) => DebugLog.Write("cosmic", s)) { ExactMenu = true };
    }

    public bool Done => step == Step.Idle;
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }

    public bool TryStart(Planet p)
    {
        var catalog = core.Plans.Catalog;
        if (catalog?.Cosmic().Shop.FirstOrDefault(x => x.Planet == p && x.Dronebits && x.Count == 1) is not { } entry ||
            CosmicData.DroneTrader(p) is not { } npc || Game.Cosmic.ActiveMission != 0 || ArtifactSearch.AppraisalOpen || ArtifactSearch.Dialogue) return false;
        records = ArtifactSearch.Records(p);
        if (records.Length != 3 || GameState.CurrentJob is < 8 or > 18) return false;
        var marker = ArtifactSearch.Mark(p);
        beforeRecords = Counts();
        beforeBits = GameState.CurrencyCount(p.Dronebit());
        beforeModules = GameState.BagCount(entry.ItemId);
        boughtExtra = false;
        var action = CosmicSideRules.Artifact(marker.HasValue, beforeRecords.Sum(), beforeModules, beforeBits, entry.Cost,
            ProtectModules, CosmicPlanner.DronebitCost(core.Config.Cosmic, catalog.Cosmic(), p));
        if (action == ArtifactWork.None) return false;
        Failure = null;
        planet = p; module = entry; kaede = npc;
        if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots)
        { Fail("Make room in your bags before starting an artifact search."); return true; }
        Services.Chat.LogMessage += OnLog;
        holding = true;
        Game.Cosmic.CloseBoard();
        switch (action)
        {
            case ArtifactWork.Retrieve: Field(marker!.Value); break;
            case ArtifactWork.Appraise: Appraise(records[Array.FindIndex(beforeRecords, n => n > 0)]); break;
            case ArtifactWork.Deploy: Set(Step.Deploy, "Launching the reconnaissance drone"); break;
            case ArtifactWork.Buy:
                var offer = CosmicExchange.Offer(entry, p, catalog);
                if (offer == null) { Fail("Could not read Kaede's drone module exchange."); break; }
                buyer.Begin([new BookOrder(entry.ItemId, offer, 1)]);
                Set(Step.Buy, "Buying one drone module from Kaede", 240); break;
        }
        return true;
    }

    private int[] Counts() => records.Select(id => GameState.BagCount(id)).ToArray();
    private bool ProtectModules => core.Config.Cosmic.Goal == CosmicGoal.ShoppingList || core.Config.Cosmic.Shopping.Count > 0;
    private void OnLog(ILogMessage message)
    {
        if (step is Step.Confirm or Step.Receipt && message.LogMessageId == 11383) prize = true;
    }

    private void Field(Vector3 at)
    {
        mark = at;
        travel.GoTo("the marked artifact", planet.Territory(), new(at.X, at.Z), 3f,
            () => ArtifactSearch.Object(ArtifactSearch.Artifact) is { } artifact && Vector3.Distance(artifact.Position, mark) < 20f ? artifact.Position : null, at.Y);
        Set(Step.Field, "Travelling to the marked artifact", 240);
    }

    private void Appraise(uint identified)
    {
        record = identified; owned = GameState.BagCount(record); spoke = menu = quantity = prize = false;
        allowed = Questions.Raw(ArtifactSearch.Appraisal, 1, 6);
        travel.GoTo("Kaede", planet.Territory(), new(kaede.Position.X, kaede.Position.Z), 3f, () => ArtifactSearch.Npc(kaede.Id)?.Position, kaede.Position.Y);
        Set(Step.Trader, "Taking the ancient record to Kaede", 240);
    }

    public void Tick()
    {
        if (Done) return;
        var now = DateTime.UtcNow;
        if (Game.Cosmic.CurrentPlanet != planet || Game.Cosmic.ActiveMission != 0) { Fail("An active mission or planet change interrupted the artifact search."); return; }
        if (now >= by) { Fail($"Timed out while {Status.TrimEnd('.').ToLowerInvariant()}. Check your map and inventory."); return; }
        if (step == Step.Buy)
        {
            if (GameState.BagCount(module.ItemId) == beforeModules && GameState.CurrencyCount(planet.Dronebit()) == beforeBits &&
                (long)beforeBits - CosmicPlanner.DronebitCost(core.Config.Cosmic, core.Plans.Catalog!.Cosmic(), planet) < module.Cost)
            { Fail("The shopping list now needs the dronebits set aside for the artifact search."); return; }
            buyer.Tick(); Status = buyer.Status;
            if (!buyer.Finished) return;
            if (buyer.Failure != null || !CosmicSideRules.Bought(beforeBits, GameState.CurrencyCount(planet.Dronebit()), beforeModules,
                GameState.BagCount(module.ItemId), module.Cost)) { Fail(buyer.Failure ?? "Could not confirm the drone module and its dronebit price."); return; }
            beforeModules++; boughtExtra = true;
            Set(Step.Deploy, "Launching the purchased reconnaissance drone");
            return;
        }
        if (step is Step.Field or Step.Trader)
        {
            travel.Tick(); Status = travel.Status;
            if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? "Could not reach the artifact search destination."); return; }
            if (travel.Current == Travel.State.Arrived)
            {
                if (step == Step.Field) Set(Step.Examine, "Examining the marked artifact");
                else Set(Step.Talk, "Speaking to Kaede about the ancient record", 50);
            }
            return;
        }
        if (now < next) return;
        next = now.AddMilliseconds(350);
        switch (step)
        {
            case Step.Deploy:
                if (ArtifactSearch.Mark(planet) is { } existing) { Field(existing); break; }
                if (!boughtExtra && ProtectModules) { Finish("Kept the drone module for the shopping list."); break; }
                if (!Scene.Busy && !ArtifactSearch.Dialogue && GameState.BagCount(module.ItemId) == beforeModules && beforeModules > 0 &&
                    GameState.CanUse(ActionType.Item, module.ItemId) && GameState.UseItem(module.ItemId, false))
                    Set(Step.Scan, "Waiting for the drone's marked site", 35);
                break;
            case Step.Scan:
                if (GameState.BagCount(module.ItemId) == beforeModules - 1 && ArtifactSearch.Mark(planet) is { } found) Field(found);
                break;
            case Step.Examine:
                if (Scene.Busy || ArtifactSearch.Dialogue || ArtifactSearch.Mark(planet) is not { } current || Vector3.Distance(current, mark) >= 1 ||
                    ArtifactSearch.Object(ArtifactSearch.Artifact) is not { IsTargetable: true } target || Vector3.Distance(target.Position, mark) >= 20f) break;
                beforeRecords = Counts();
                if (Interact.With(target)) Set(Step.Find, "Checking the recovered record", 35);
                break;
            case Step.Find:
                var after = Counts();
                var changed = Enumerable.Range(0, after.Length).Where(i => after[i] != beforeRecords[i]).ToArray();
                if (changed.Length == 1 && after[changed[0]] == beforeRecords[changed[0]] + 1 && ArtifactSearch.Mark(planet) == null)
                    Appraise(records[changed[0]]);
                break;
            case Step.Talk: Talk(); break;
            case Step.List:
                if (GameState.BagCount(record) != owned) { Fail("Your ancient record count changed before appraisal."); break; }
                if (ArtifactSearch.SelectRecord(record, owned, core.Plans.Catalog!.ItemName(record), out listId))
                    Set(Step.Confirm, "Checking the record and appraisal quantity");
                break;
            case Step.Confirm:
                if (GameState.BagCount(record) != owned) { Fail("The selected record changed before appraisal."); break; }
                if (Interact.IsOpen("InputNumeric"))
                {
                    if (!quantity && ArtifactSearch.One(listId)) quantity = true;
                    break;
                }
                if (Interact.IsOpen("SelectYesno") && ArtifactSearch.Confirm(listId, core.Plans.Catalog!.ItemName(record), allowed))
                    Set(Step.Receipt, "Checking Kaede's appraisal and compensation", 35);
                break;
            case Step.Receipt:
                if (!prize || GameState.BagCount(record) != owned - 1) break;
                if (Interact.IsOpen("ItemInspectionResult") && !ArtifactSearch.CloseResult()) break;
                Set(Step.Close, "Closing the ancient record appraisal");
                break;
            case Step.Close:
                if (Interact.IsOpen("ItemInspectionResult") || Scene.Busy) break;
                if (Interact.IsOpen("ItemInspectionList")) { Interact.Close("ItemInspectionList"); break; }
                if (Interact.IsOpen("SelectString")) { ArtifactSearch.Choose(ArtifactSearch.Text(ArtifactSearch.Trader, 14)); break; }
                if (Interact.SkipTalk() || ArtifactSearch.Dialogue) break;
                Finish("Kaede appraised the ancient record and awarded compensation.");
                break;
        }
    }

    private void Talk()
    {
        if (!spoke)
        {
            if (Scene.Busy || ArtifactSearch.Dialogue || ArtifactSearch.AppraisalOpen || ArtifactSearch.Npc(kaede.Id) is not { } target) return;
            spoke = Interact.With(target); return;
        }
        if (Services.Targets.Target?.BaseId != kaede.Id) { Fail("Kaede is no longer selected."); return; }
        if (menu && Interact.IsOpen("ItemInspectionList")) { Set(Step.List, "Selecting the ancient record"); return; }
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
        if (holding) { Services.Chat.LogMessage -= OnLog; holding = false; }
        step = Step.Idle;
    }
}
