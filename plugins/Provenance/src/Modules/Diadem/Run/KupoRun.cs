using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.Chat;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Text;
using Provenance.Core.Workers;
using Provenance.Modules.Diadem.Data;
using Provenance.Modules.Diadem.Game;
using Provenance.Modules.Diadem.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Diadem.Run;

/// <summary>Earn one additional voucher with the chosen recipe, and redeem held vouchers on the player's chosen side.</summary>
internal sealed class KupoRun(CoreContext core)
{
    private enum Step { Idle, Equip, Travel, Talk, Supply, CloseSupply, Craft, BeforeDelivery, Offer, Picker, Pick, HandIn, Receipt, Invite, Card, Reveal, Prize, Farewell, Stopping }
    private readonly Travel travel = new();
    private Step step;
    private uint npc;
    private int? chest, expectedCards, beforeStamps;
    private (int Stage, int Selected)? reveal;
    private int beforeScrips, startingCards, handIns, prizes, drawLimit;
    private RestorationSupply? supply;
    private List<KupoItem> originals = [];
    private KupoItem? made;
    private DateTime by, next;
    private bool spoke, held, tab, voucherMessage, prizeMessage, confirmation, clearingCap, earned, closed;
    private IReadOnlyList<QuestionShape> play = [], replay = [];
    public IRecipeProduction? Production { get; set; }
    public bool AwaitingScore => step == Step.BeforeDelivery;
    public bool Done => step == Step.Idle;
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public SkywardFailure FailureAction { get; private set; } = SkywardFailure.Stop;
    private bool skyward, declinedReplay;
    public int? EarnedBalance => earned && handIns > 0 ? startingCards + 1 : null;
    private int Scrips => GameState.CurrencyCount(RestorationShop.Scrip);

    public void Begin(FortuneStamp side, uint recipeId = 0, bool forScore = false, int? earnedBalance = null)
    {
        if (!Done) return;
        Failure = null;
        FailureAction = SkywardFailure.Stop;
        skyward = forScore;
        supply = recipeId == 0 ? null : core.Plans.Catalog?.Part<RestorationSupplies>().Rows.FirstOrDefault(r => r.RecipeId == recipeId);
        if (recipeId != 0 && supply == null)
        { Refuse(L("Potkin's supply list does not include the chosen recipe.")); return; }
        if (recipeId != 0 && Production == null)
        { Refuse(L("The crafting service isn't loaded.")); return; }
        if (supply != null && !supply.Eligible(GameState.JobLevel(supply.JobId)))
        { Refuse(L("This recipe does not earn stamps at your crafter's current level.")); return; }
        chest = side switch { FortuneStamp.Left => 0, FortuneStamp.Right => 1, _ => null };
        if (supply == null && chest == null) { Finish(L("Choose a recipe to earn stamps or a side to redeem your vouchers.")); return; }
        if (DiademWindows.AnyDialogue || KupoWindow.Supply || KupoWindow.Request || KupoWindow.Picker || KupoWindow.Card)
        { Fail(L("Close the current dialogue, supply or prize window before starting.")); return; }
        originals = []; made = null; expectedCards = earnedBalance; reveal = null;
        drawLimit = KupoFortune.SkywardDraws(earnedBalance ?? 0, earned: true, play: true);
        declinedReplay = false;
        handIns = prizes = 0; startingCards = -1;
        earned = clearingCap = voucherMessage = prizeMessage = confirmation = false;
        play = Questions.Raw(KupoWindow.LotteryText, 1, 18);
        replay = Questions.Raw(KupoWindow.LotteryText, 1, 22);
        // Skyward supplies share the whole expedition's gil limit, including across jobs.
        if (!skyward) Production?.StartSession();
        Services.Chat.LogMessage += OnLog;
        OtherPlugins.HoldForHandIn(true);
        held = true;
        if (supply == null) Go(KupoWindow.Lizbeth);
        else Set(Step.Equip, L("Preparing for Potkin's supplies"), 30);
    }

    private void OnLog(ILogMessage entry)
    {
        if ((step == Step.Receipt || handIns > 0) && entry.LogMessageId == 3985) voucherMessage = true;
        if (step is Step.Reveal or Step.Prize && entry.LogMessageId == 3988) prizeMessage = true;
    }

    private void Go(uint target)
    {
        npc = target; spoke = false; tab = false;
        var lizbeth = target == KupoWindow.Lizbeth;
        var name = lizbeth ? "Lizbeth" : "Potkin";
        // Current Firmament planevent, independently of which zone the child crafter finished in.
        travel.GoTo(name, Travel.Firmament, lizbeth ? new Vector2(52.80828f, 170.6196f) : new Vector2(50.5531f, 168.4494f),
            3f, () => DiademWindows.Npc(target)?.Position, lizbeth ? -16f : -16.00671f, variedEnd: true);
        Set(Step.Travel, L($"Travelling to {name}"), 420);
    }

    public void Tick()
    {
        if (Done) return;
        if (step == Step.Stopping)
        {
            Production?.Tick();
            if (Production is { Finished: true, NeedsReview: true } unsettled) Fail(unsettled.Failure ?? L("Check the last craft before continuing."));
            else if (Production?.Finished != false) Finish(L("Crafting stopped."));
            return;
        }
        if (DateTime.UtcNow >= by) { Fail(L($"Timed out while {Status.TrimEnd('.').ToLowerInvariant()}. Check the current step in game.")); return; }
        if (!DiademWindows.Ready) return;
        if (step == Step.Craft) { Craft(); return; }
        if (step == Step.Travel)
        {
            travel.Tick(); Status = travel.Status;
            if (travel.Current == Travel.State.Failed) Fail(travel.Failure ?? L("Could not reach the Firmament counter."));
            else if (travel.Current == Travel.State.Arrived) Set(Step.Talk, L($"Speaking to {(npc == KupoWindow.Potkin ? "Potkin" : "Lizbeth")}"), 55);
            return;
        }
        if (DateTime.UtcNow < next) return;
        next = DateTime.UtcNow.AddMilliseconds(350);
        if (step is not (Step.Equip or Step.CloseSupply) && (Services.ClientState.TerritoryType != Travel.Firmament ||
            spoke && Services.Targets.Target?.BaseId != npc)) { Fail(L("The counter or your selected NPC changed.")); return; }
        switch (step)
        {
            case Step.Equip: Equip(); break;
            case Step.Talk: Talk(); break;
            case Step.Supply: Supply(); break;
            case Step.CloseSupply: AfterClosingSupply(); break;
            case Step.Offer:
                if (!ValidItem()) break;
                if (KupoWindow.SelectSupply(supply!, ref tab)) Set(Step.Picker, L("Checking Potkin's item request"));
                break;
            case Step.Picker:
                if (!ValidItem() || !KupoWindow.Request) break;
                if (!KupoWindow.ExactRequest(supply!.ItemId, made!.Value.Rating) || ItemRequest.CanHandOver)
                { Fail(L("Potkin's request has changed or already contains an item.")); break; }
                if (KupoWindow.OpenPicker(supply, made.Value)) Set(Step.Pick, L("Selecting the newly crafted item"));
                break;
            case Step.Pick:
                if (ValidItem() && KupoWindow.Pick(supply!, made!.Value)) Set(Step.HandIn, L("Handing the newly crafted item to Potkin"));
                break;
            case Step.HandIn: HandIn(); break;
            case Step.Receipt: Receipt(); break;
            case Step.Invite: Invite(); break;
            case Step.Card:
                if (chest is { } choice && KupoWindow.Scratch(choice))
                { reveal = null; prizeMessage = false; Set(Step.Reveal, L("Revealing the chosen chest"), 30); }
                break;
            case Step.Reveal:
                if (KupoWindow.CardState() is { Stage: 3 } card)
                {
                    if (card.Selected != chest) { Fail(L("The opened chest differs from the one selected. Check your card.")); break; }
                    if (KupoWindow.CloseResult(card.Selected)) { reveal = card; Set(Step.Prize, L("Checking the prize with Lizbeth"), 30); }
                }
                break;
            case Step.Prize: Prize(); break;
            case Step.Farewell: Farewell(); break;
        }
    }

    private void Equip()
    {
        if (supply == null) { Fail(L("Choose a restoration recipe first.")); return; }
        if (GameState.CurrentJob == supply.JobId) { Go(KupoWindow.Potkin); return; }
        var gearset = GameState.BestGearset(supply.JobId);
        if (gearset < 0) { Refuse(L("Save a gearset for the chosen crafting job first.")); return; }
        if (!Scene.Busy) { GameState.EquipGearset(gearset); next = DateTime.UtcNow.AddSeconds(3); }
    }

    private void Talk()
    {
        if (!spoke)
        {
            if (Scene.Busy || DiademWindows.AnyDialogue || KupoWindow.Supply || KupoWindow.Request || KupoWindow.Card ||
                DiademWindows.Npc(npc) is not { } target) return;
            if (Interact.RefusalOnFoot(target) is { } reason) { Fail(reason); return; }
            spoke = Interact.With(target);
            return;
        }
        if (npc == KupoWindow.Potkin && KupoWindow.Supply) { Set(Step.Supply, L("Checking vouchers at Potkin's counter")); return; }
        if (npc == KupoWindow.Lizbeth)
        {
            if (KupoWindow.TalkMatches(16))
            {
                if (skyward && expectedCards > 0) Fail(L("Lizbeth's voucher count changed. Check it before drawing."));
                else Finish(L("There are no kupo vouchers to redeem."));
                return;
            }
            if (KupoWindow.TalkMatches(17)) { Fail(L("Make room in your bags for the Kupo of Fortune prize.")); return; }
            if (Interact.IsOpen("SelectYesno")) { Set(Step.Invite, L("Checking Lizbeth's invitation")); return; }
        }
        if (!Interact.IsOpen("SelectYesno")) Interact.SkipTalk();
    }

    private void Supply()
    {
        if (KupoWindow.Vouchers() is not { } cards || supply == null) return;
        if (!supply.Eligible(GameState.JobLevel(supply.JobId))) { Fail(L("Your current level no longer earns a stamp for this supply.")); return; }
        if (startingCards < 0) startingCards = cards;
        switch (KupoFortune.NextSupply(startingCards, cards, made.HasValue, voucherMessage))
        {
            case KupoSupplyStep.Redeem: earned = true; expectedCards = startingCards + 1; break;
            case KupoSupplyStep.Changed: Fail(L("The voucher balance changed unexpectedly. Check it with Potkin.")); return;
            case KupoSupplyStep.Offer: Set(Step.Offer, L($"Finding {supply.Name} in Potkin's supply list")); return;
        }
        if (cards >= KupoFortune.CardLimit && !earned)
        {
            if (chest == null) { Interact.Close("HWDSupply"); Finish(L("You hold ten kupo vouchers. Redeem one before earning more stamps.")); return; }
            clearingCap = true; expectedCards = cards;
            drawLimit = cards;
        }
        CloseSupply();
    }

    private void CloseSupply()
    {
        if (Scene.Busy) return;
        Interact.Close("HWDSupply");
        closed = false;
        Set(Step.CloseSupply, L("Closing Potkin's supply list"));
    }

    private bool SupplyOpen => skyward
        ? Interact.IsOpen("HWDSupply") || Interact.IsOpen("Request") || Interact.IsOpen("ContextIconMenu")
        : KupoWindow.Supply || KupoWindow.Request || KupoWindow.Picker;

    private void AfterClosingSupply()
    {
        if (SupplyOpen || Scene.Busy) return;
        if (Interact.SkipTalk()) return;
        if (DiademWindows.AnyDialogue) return;
        if (voucherMessage) { earned = true; expectedCards = startingCards + 1; }
        if (skyward && handIns > 0) { Finish(L("Checking the score for this delivery")); return; }
        if (skyward && earned) { Fail(L("The voucher balance changed unexpectedly. Check it with Potkin.")); return; }
        if (earned || clearingCap)
        {
            if (chest == null) Finish(L($"Earned one kupo voucher from {handIns} deliveries."));
            else Go(KupoWindow.Lizbeth);
            return;
        }
        if (supply == null || core.Plans.Catalog?.Recipe(supply.RecipeId) is not { } recipe)
        { Refuse(L("The recipe could not be read from the game data.")); return; }
        if (Production == null) { Refuse(L("The crafting service isn't loaded.")); return; }
        if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots)
        { Fail(L("Make room in your bags for the next collectable."), beforeCraft: true); return; }
        if (KupoWindow.Copies(supply.ItemId) is not { } copies) return;
        originals = copies;
        Production.Begin(recipe, (skyward ? supply.HighCollectability : supply.MinCollectability) * 10);
        Set(Step.Craft, L($"Crafting {supply.Name}"), 3600);
    }

    private void Craft()
    {
        var production = Production!;
        production.Tick(); Status = production.Status;
        if (!production.Finished) return;
        if (production.NeedsReview) { Fail(production.Failure ?? L("Check the last craft before continuing.")); return; }
        if (production.Failure != null) { Refuse(production.Failure); return; }
        if (supply == null || KupoWindow.Copies(supply.ItemId) is not { } copies) return;
        made = KupoFortune.NewCraft(originals, copies, supply.MinCollectability);
        if (made == null) { Fail(L("Could not identify one new collectable of the required quality in your bags.")); return; }
        if (skyward) step = Step.BeforeDelivery;
        else ResumeDelivery();
    }

    public void ResumeDelivery() => Set(Step.Equip, L("Returning the crafted item to Potkin"), 30);

    private bool ValidItem()
    {
        if (supply != null && made is { } item && KupoWindow.Copies(supply.ItemId) is { } copies &&
            KupoFortune.NewCraft(originals, copies, supply.MinCollectability) == item &&
            GameState.CurrentJob == supply.JobId && supply.Eligible(GameState.JobLevel(supply.JobId))) return true;
        Fail(L("The crafted item, bag slots or crafting job changed. Check the hand-in with Potkin."));
        return false;
    }

    private void HandIn()
    {
        if (!ValidItem() || Scene.Busy || KupoWindow.Picker || !KupoWindow.ExactRequest(supply!.ItemId, made!.Value.Rating)) return;
        if (KupoWindow.Vouchers() is not { } cards) return;
        if (KupoFortune.NextSupply(startingCards, cards, true, voucherMessage) != KupoSupplyStep.Offer)
        { Fail(L("A kupo voucher was awarded before the hand-in. The new collectable is still in your bags.")); return; }
        beforeScrips = Scrips;
        if (!supply.Fits(beforeScrips, made.Value.Rating)) { Fail(L("Spend some skybuilders' scrips before handing this item to Potkin.")); return; }
        if (!ItemRequest.CanHandOver) return;
        beforeStamps = KupoWindow.Stamps();
        confirmation = false;
        // Arm the receipt before the click in case the game emits a synchronous log message.
        Set(Step.Receipt, L("Checking Potkin's hand-in and scrip reward"), 30);
        if (!ItemRequest.HandOver()) Set(Step.HandIn, L("Waiting for Potkin's hand-over button"));
    }

    private void Receipt()
    {
        if (Interact.IsOpen("SelectYesno"))
        {
            if (!confirmation && ValidItem() && Questions.Answer(Questions.Addon(12762)) == QuestionAnswer.Answered) confirmation = true;
            return;
        }
        if (KupoWindow.Request || KupoWindow.Picker || supply == null || made is not { } item ||
            KupoWindow.Copies(supply.ItemId) is not { } copies || !KupoFortune.Received(originals, copies, beforeScrips, Scrips, supply.Reward(item.Rating)) ||
            KupoWindow.Vouchers() is not { } cards) return;
        if (cards < startingCards || cards > startingCards + 1) { Fail(L("The voucher balance changed unexpectedly. Check it with Potkin.")); return; }
        if (cards == startingCards && !voucherMessage &&
            (handIns + 1 >= KupoFortune.StampsPerCard || !KupoFortune.PartialStamp(beforeStamps, KupoWindow.Stamps()))) return;
        handIns++;
        made = null;
        earned = voucherMessage || cards == startingCards + 1;
        if (earned) expectedCards = startingCards + 1;
        CloseSupply();
        if (step == Step.Receipt) Set(Step.Supply, L("Finishing the supply hand-in"));
    }

    private void Invite()
    {
        if (chest == null || KupoWindow.Card) return;
        if (Stock.FreeSlots() <= core.Config.Security.MinFreeSlots) { Fail(L("Make room in your bags for the prize.")); return; }
        if (Interact.IsOpen("SelectYesno"))
        {
            if (KupoWindow.OfferedCards() is { } offered)
            {
                if (expectedCards.HasValue && expectedCards != offered) { Fail(L("Lizbeth's voucher count changed. Check it before drawing.")); return; }
                expectedCards = offered;
                if (Questions.Answer(play) == QuestionAnswer.Answered) Set(Step.Card, L("Opening the chosen Kupo of Fortune chest"), 35);
            }
            else if (expectedCards is > 0 && prizes > 0 && Questions.Answer(replay) == QuestionAnswer.Answered)
                Set(Step.Card, L("Opening the next Kupo of Fortune chest"), 35);
            return;
        }
        Interact.SkipTalk();
    }

    private void Prize()
    {
        if (KupoWindow.Card) return;
        if (!prizeMessage) { if (!Interact.IsOpen("SelectYesno")) Interact.SkipTalk(); return; }
        if (expectedCards is not > 0 || reveal is not { } card || !KupoFortune.DrawReceived(card.Stage, card.Selected, chest!.Value, prizeMessage))
        { Fail(L("Could not confirm Lizbeth's prize.")); return; }
        expectedCards--;
        prizes++;
        if (KupoFortune.FinishDrawing(expectedCards.Value, skyward && prizes >= drawLimit)) { closed = false; Set(Step.Farewell, L("Finishing the last prize")); }
        else Set(Step.Invite, L("Checking Lizbeth's next invitation"), 35);
    }

    private void Farewell()
    {
        // Below the cap, leave previously held vouchers alone.
        if (skyward && expectedCards > 0 && !declinedReplay && Interact.IsOpen("SelectYesno"))
        {
            declinedReplay = Questions.Answer(replay, yes: false) == QuestionAnswer.Answered;
            return;
        }
        if (KupoWindow.Card || Scene.Busy && !Interact.IsOpen("Talk")) return;
        if (Interact.SkipTalk()) return;
        if (DiademWindows.AnyDialogue) return;
        if (!closed) { closed = true; next = DateTime.UtcNow.AddSeconds(1); return; }
        if (clearingCap) { clearingCap = false; expectedCards = null; startingCards = -1; Set(Step.Equip, L("Preparing to earn one more voucher")); return; }
        Finish(earned ? L($"Earned one kupo voucher and received {prizes} prizes.") : L($"Received {prizes} Kupo of Fortune prizes."));
    }

    private void Set(Step value, string status, int seconds = 20)
    { step = value; Status = status; by = DateTime.UtcNow.AddSeconds(seconds); next = default; }

    public void Stop(bool now = false)
    {
        if (Done) return;
        if (step is Step.Craft or Step.Stopping && Production is { Finished: false } production)
        {
            if (!now) { production.RequestStop(); Set(Step.Stopping, L("Finishing the current craft")); return; }
            production.Cancel();
        }
        Finish(L("Kupo of Fortune stopped."));
    }

    private void Finish(string status)
    {
        if (step == Step.Travel) travel.Cancel();
        if (step == Step.Talk) Interact.StopApproach();
        if (held) { OtherPlugins.HoldForHandIn(false); Services.Chat.LogMessage -= OnLog; held = false; }
        Status = status; step = Step.Idle;
    }

    private void Refuse(string reason) => Fail(reason, recipeRefused: true);

    private void Fail(string reason, bool beforeCraft = false, bool recipeRefused = false)
    {
        if (skyward)
        {
            var beforeCounter = step is Step.Equip or Step.Travel || step == Step.Talk && !spoke;
            var windowOpen = DiademWindows.AnyDialogue || SupplyOpen || Interact.IsOpen("HWDLottery");
            FailureAction = SkywardPlan.CounterFailure(windowOpen, recipeRefused, beforeCounter || beforeCraft);
        }
        if (step == Step.Craft && Production is { Finished: false } production) production.Cancel();
        Failure = reason; Finish(reason);
    }
}
