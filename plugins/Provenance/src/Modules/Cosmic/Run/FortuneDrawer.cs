using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Enums;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Run;
using Provenance.Core.Logic.Text;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Run;

/// <summary>
/// Spends planet credits at the Cosmic Fortunes counter: walk to Orbitingway, "Draw a cosmic fortune" (a Big Bang
/// fortune first when a ticket is there), pay, pick the wheel with the better prizes, spin, and again while 1,000
/// credits are left. The menu entries are found by the game's own text. Ticked on the framework thread.
/// </summary>
internal sealed unsafe class FortuneDrawer
{
    private enum Step { Idle, Travel, Talk, Paying, Wheel, Spinning, Done, Failed }

    /// <summary>What a cosmic fortune costs in planet credits.</summary>
    public const int Price = 1000;

    /// <summary>Big Bang tickets per planet (a fortune's prize; each is a free draw).</summary>
    private static uint Ticket(Planet p) => 48092u + (uint)p;

    /// <summary>Seconds for the talk to begin: up to two steps nearer (eight seconds each) and the clicks between them.</summary>
    private const double TalkWithin = 30;

    private readonly Action<string, bool> log;
    private readonly Travel travel = new();
    private Step step = Step.Idle;
    private Planet planet;
    private DateTime waitUntil;
    private DateTime deadline;
    private int talkTries;
    private readonly ArrivalLook arrival = new();
    /// <summary>Planet credits and Big Bang tickets before a draw was paid for: a draw has happened once they're fewer.</summary>
    private int creditsBefore;
    private int ticketsBefore;
    private DateTime giveUpAt;

    public FortuneDrawer(Action<string, bool> log) => this.log = log;

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    public bool Finished => step is Step.Done or Step.Failed;
    private bool AtCounter => step is Step.Talk or Step.Paying or Step.Wheel or Step.Spinning;
    /// <summary>The draw failed at the counter: Orbitingway's menu may still be open, and is closed with the visit.</summary>
    private bool failedAtCounter;
    /// <summary>The time a failed draw's windows have to close.</summary>
    private readonly WindowLeaving leaving = new();
    public int Draws { get; private set; }

    /// <summary>A draw can be paid for on the planet: enough of its credits, or a Big Bang ticket.</summary>
    public static bool CanDraw(Planet p) => GameState.CurrencyCount(p.CreditItem()) >= Price || GameState.BagCount(Ticket(p)) > 0;

    public void Begin(Planet p)
    {
        planet = p;
        Failure = null;
        failedAtCounter = false;
        Draws = 0;
        talkTries = 0;
        spun = false;
        giveUpAt = DateTime.UtcNow.AddMinutes(8);
        var npc = CosmicData.Fortunes(p);
        travel.GoTo("Orbitingway", npc.Territory, new System.Numerics.Vector2(npc.Position.X, npc.Position.Z), 3.5f,
            () => Interact.Nearest(ObjectKind.EventNpc, id => CosmicData.FortuneIds.Contains(id))?.Position, variedEnd: true);
        step = Step.Travel;
        Status = L("Going to the Cosmic Fortunes counter");
    }

    public void Cancel()
    {
        travel.Cancel();
        if (step == Step.Talk) Interact.StopApproach();
        spun = false;
        var atCounter = AtCounter || step == Step.Failed && failedAtCounter;
        failedAtCounter = false;
        // A draw that failed, or whose wheels outlasted the wait for them, leaves them open.
        if ((atCounter || Finished) && Interact.IsOpen("WKSLottery")) Interact.Close("WKSLottery");
        foreach (var w in CounterWindows.ToClose(atCounter, ownQuestion: QuestionShape.AnyFits(Questions.Prompt(), DrawQuestions.Value)))
            if (Interact.IsOpen(w)) Interact.Close(w);
        // Those are closed once: wheels open later are the player's.
        step = Step.Idle;
    }

    public void Tick()
    {
        if (Finished || step == Step.Idle || DateTime.UtcNow < waitUntil) return;
        if (DateTime.UtcNow > giveUpAt) { Fail(L("Drawing took far too long.")); return; }
        switch (step)
        {
            case Step.Travel:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? L("Couldn't get to Orbitingway.")); return; }
                if (travel.Current == Travel.State.Arrived) { arrival.Begin(DateTime.UtcNow); step = Step.Talk; deadline = DateTime.UtcNow.AddSeconds(TalkWithin); }
                return;
            case Step.Talk: Talk(); return;
            case Step.Paying: Paying(); return;
            case Step.Wheel: Wheel(); return;
            case Step.Spinning: Spinning(); return;
        }
    }

    private void Talk()
    {
        if (Interact.Ready("WKSLottery") != null) { step = Step.Wheel; deadline = DateTime.UtcNow.AddSeconds(15); return; }
        // "Pay 1,000 … for a cosmic fortune?" and "Trade … for a Big Bang fortune?": yes.
        if (AnswerPrice()) return;
        if (MenuBusy(L("Couldn't talk to Orbitingway."))) return;
        if (PayEntry() != null)
        {
            DebugLog.Write("fortune", "the pay question is up straight away: paying");
            // Straight to "Pay … for a cosmic fortune?" (the game asks again after a spin): that's the payment.
            creditsBefore = GameState.CurrencyCount(planet.CreditItem());
            ticketsBefore = GameState.BagCount(Ticket(planet));
            step = Step.Paying;
            deadline = DateTime.UtcNow.AddSeconds(15);
            return;
        }
        if (Interact.Menu() != null)
        {
            var ticket = GameState.BagCount(Ticket(planet)) > 0;
            var credits = GameState.CurrencyCount(planet.CreditItem()) >= Price;
            creditsBefore = GameState.CurrencyCount(planet.CreditItem());
            ticketsBefore = GameState.BagCount(Ticket(planet));
            DebugLog.Write("fortune", $"menu: [{string.Join(" | ", Interact.Menu()?.Select(e => e.Text) ?? Array.Empty<string>())}], ticket {ticket}, credits {creditsBefore}");
            if (ticket && Interact.Choose(new[] { Text(6) }) || credits && Interact.Choose(new[] { Text(7) }))
            {
                DebugLog.Write("fortune", "picked a draw; paying next");
                step = Step.Paying;
                deadline = DateTime.UtcNow.AddSeconds(15);
                Wait(1);
                return;
            }
            Interact.Choose(new[] { Text(9), "Nothing" });
            if (ticket || credits) { Fail(L("Orbitingway's menu had no fortune to draw.")); return; }
            Done();
            return;
        }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        if (!CanDraw(planet)) { Done(); return; }
        var npc = Interact.Nearest(ObjectKind.EventNpc, id => CosmicData.FortuneIds.Contains(id));
        if (arrival.Waiting(npc != null, DateTime.UtcNow)) { Wait(0.3); return; }
        if (npc == null) { Fail(L("Couldn't find Orbitingway here.")); return; }
        if (Interact.RefusalOnFoot(npc) is { } why) { Fail(L($"Couldn't talk to Orbitingway: {why}.")); return; }
        if (DateTime.UtcNow > deadline || talkTries >= 6) { Fail(L("Couldn't talk to Orbitingway.")); return; }
        // Only a click that went out counts as a try: the character may still be stepping nearer after a refused one.
        if (Interact.TryStart(npc).HasValue) talkTries++;
        Status = L("Talking to Orbitingway");
        Wait(1.2);
    }

    /// <summary>
    /// A menu is up while the game has scene tasks pending: picking an entry is a callback, so the pick waits, until the
    /// step's time is up and the draw fails with <paramref name="failure"/>. True when it took the step.
    /// </summary>
    private bool MenuBusy(string failure)
    {
        if (!Scene.Busy || Interact.Menu() == null) return false;
        if (DateTime.UtcNow > deadline) Fail(failure);
        else Wait(0.3);
        return true;
    }

    /// <summary>After a paid choice: yes to the price, then the wheels (whatever the credits now say).</summary>
    private void Paying()
    {
        if (Interact.Ready("WKSLottery") != null) { step = Step.Wheel; deadline = DateTime.UtcNow.AddSeconds(15); return; }
        if (MenuBusy(L("The fortune wheels didn't show after paying."))) return;
        // "Pay 1,000 … credits for a cosmic fortune?" comes as a menu with Yes and No (a Yes/No window on some clients).
        if (PayEntry() is { } pay) { DebugLog.Write("fortune", $"answered yes to the price (known by its text: {pay.KnownText})"); pay.Pick(); Wait(0.8); return; }
        if (AnswerPrice()) return;
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        if (DateTime.UtcNow > deadline)
        {
            if (Interact.Menu() != null) DebugLog.Write("fortune", "the open menu isn't known as the price question: left alone");
            Fail(L("The fortune wheels didn't show after paying."));
            return;
        }
        Wait(0.3);
    }

    /// <summary>The wheel window's prize slots (item id every 7th value from here; the left wheel's first at 89, the right's at 138).</summary>
    private const int LeftPrizes = 89, RightPrizes = 138;
    /// <summary>A wheel button's "checked" bit: the wheel picked for the spin.</summary>
    private const uint CheckedBit = 1u << 18;

    /// <summary>
    /// Picks the wheel whose prizes are worth more (unlockables and rarer items first), then spins. Nothing here sends
    /// a click to a wheel: the pick is the wheel button's own checked state (as the game keeps it), set only on
    /// buttons that are there and enabled, and the prizes are read only from values that are there and hold numbers.
    /// A click sent to a wheel with the wrong event data took the game down before (0.19.8).
    /// </summary>
    private void Wheel()
    {
        var addon = Interact.Ready("WKSLottery");
        if (addon == null)
        {
            if (DateTime.UtcNow > deadline) Fail(L("The fortune wheels didn't show."));
            else Wait(0.3);
            return;
        }
        var lottery = new AddonMaster.WKSLottery((nint)addon);
        var leftButton = lottery.WheelLeftButton;
        var rightButton = lottery.WheelRightButton;
        var leftOn = Usable(leftButton);
        var rightOn = Usable(rightButton);
        if (!leftOn && !rightOn)
        {
            // Nothing to pick (a single wheel, or the window still setting up): spin once Spin comes on.
            if (Usable(lottery.SpinWheelButton)) { DebugLog.Write("fortune", "no wheel to pick; spinning what's there"); ToSpin(); return; }
            if (DateTime.UtcNow > deadline) Fail(L("The fortune wheels didn't come on."));
            else Wait(0.3);
            return;
        }
        var leftItems = Prizes(addon, LeftPrizes);
        var rightItems = Prizes(addon, RightPrizes);
        if (leftItems.Count == 0 && rightItems.Count == 0)
        {
            if (DateTime.UtcNow > deadline) Fail(L("The fortune wheels showed no prizes."));
            else Wait(0.3);
            return;
        }
        var left = leftItems.Sum(Worth);
        var right = rightItems.Sum(Worth);
        DebugLog.Write("fortune", $"wheels ({addon->AtkValuesCount} values, buttons {(leftOn ? "on" : "off")}/{(rightOn ? "on" : "off")}): "
                                  + $"left {left} [{string.Join(", ", leftItems.Select(i => $"{i} {ItemName(i)}"))}], right {right} [{string.Join(", ", rightItems.Select(i => $"{i} {ItemName(i)}"))}]");
        // A wheel with no prizes (a draw can come with just one) isn't one to pick.
        var pickRight = rightOn && rightItems.Count > 0 && (leftItems.Count == 0 || !leftOn || right > left);
        var pick = pickRight ? rightButton : leftButton;
        var other = pickRight ? leftButton : rightButton;
        if (Usable(pick))
        {
            pick->Flags |= CheckedBit;
            if (Usable(other)) other->Flags &= ~CheckedBit;
            DebugLog.Write("fortune", $"picked the {(pickRight ? "right" : "left")} wheel");
        }
        ToSpin();
    }

    private void ToSpin()
    {
        Status = L("Spinning a cosmic fortune");
        step = Step.Spinning;
        spun = false;
        deadline = DateTime.UtcNow.AddSeconds(10);
        Wait(0.5);
    }

    /// <summary>A button that's there, shown and enabled (each pointer checked before it's followed).</summary>
    private static bool Usable(AtkComponentButton* b)
        => b != null && b->AtkComponentBase.OwnerNode != null && b->AtkResNode != null && b->IsEnabled && b->AtkResNode->IsVisible();

    /// <summary>The Spin button can take a click: usable, with the event the click goes through.</summary>
    private static bool Clickable(AtkComponentButton* b)
        => Usable(b) && b->AtkComponentBase.OwnerNode->AtkResNode.AtkEventManager.Event != null;

    /// <summary>A wheel's prize item ids, read only from values that are there and hold numbers.</summary>
    private static List<uint> Prizes(AtkUnitBase* addon, int first)
    {
        var list = new List<uint>();
        for (var i = 0; i < 7; i++)
        {
            var at = first + i * 7;
            if (at >= addon->AtkValuesCount) break;
            var v = addon->AtkValues[at];
            var id = v.Type switch { AtkValueType.UInt => v.UInt, AtkValueType.Int => (uint)Math.Max(0, v.Int), _ => 0u };
            if (id != 0) list.Add(id);
        }
        return list;
    }

    private static string ItemName(uint id)
        => Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id)?.Name.ExtractText() ?? "?";

    private bool spun;

    private void Spinning()
    {
        var addon = Interact.Ready("WKSLottery");
        if (addon != null && !spun)
        {
            var lottery = new AddonMaster.WKSLottery((nint)addon);
            if (!Clickable(lottery.SpinWheelButton))
            {
                if (DateTime.UtcNow > deadline) Fail(L("The fortune wheel's Spin button didn't come on."));
                else Wait(0.3);
                return;
            }
            DebugLog.Write("fortune", "spinning");
            lottery.ConfirmButton();
            spun = true;
            deadline = DateTime.UtcNow.AddSeconds(30);
            Wait(1.5);
            return;
        }
        if (Interact.Ready("SelectYesno") != null)
        {
            // After a spin the game can offer another draw on the spot: yes while one can be paid for, else no. Only
            // that question (and the price question) is answered; any other is left for the player.
            var again = !(spun && !CanDraw(planet));
            var answer = Questions.Answer(again ? DrawQuestions.Value : AgainQuestion.Value, yes: again);
            if (answer == QuestionAnswer.Held) { Wait(0.3); return; }
            if (answer == QuestionAnswer.NotOurs) { Fail(L($"Stopped at the fortune wheels: {Questions.NotOursReason}.")); return; }
            if (answer == QuestionAnswer.Unclickable) { Fail(L($"Stopped at the fortune wheels: {Questions.UnclickableReason}.")); return; }
            if (!again) { DebugLog.Write("fortune", "asked for another draw: no (nothing left to pay with)"); Wait(1); return; }
            DebugLog.Write("fortune", $"yes/no: yes (spun {spun}, credits {GameState.CurrencyCount(planet.CreditItem())})");
            if (spun)
            {
                // Another round on the same window: count the one just drawn and pick again.
                Draws++;
                creditsBefore = GameState.CurrencyCount(planet.CreditItem());
                ticketsBefore = GameState.BagCount(Ticket(planet));
                spun = false;
                step = Step.Wheel;
                deadline = DateTime.UtcNow.AddSeconds(15);
            }
            Wait(1);
            return;
        }
        if (addon != null && DateTime.UtcNow < deadline) { Wait(0.5); return; }
        // The wheel is done (the prize is in the bags): the first draw must have cost something, else nothing was drawn.
        spun = false;
        if (Draws == 0 && GameState.CurrencyCount(planet.CreditItem()) >= creditsBefore && GameState.BagCount(Ticket(planet)) >= ticketsBefore)
        {
            Fail(L("The fortune didn't go through."));
            return;
        }
        Draws++;
        DebugLog.Write("fortune", $"draw {Draws} done; credits {GameState.CurrencyCount(planet.CreditItem())} (were {creditsBefore}), tickets {GameState.BagCount(Ticket(planet))}");
        if (CanDraw(planet))
        {
            step = Step.Talk;
            talkTries = 0;
            deadline = DateTime.UtcNow.AddSeconds(TalkWithin);
            Wait(1.5);
            return;
        }
        Done();
    }

    /// <summary>How much a prize counts: unlockables (mounts, minions, emotes, orchestrion rolls, outfits) most, then rarity.</summary>
    private static int Worth(uint itemId)
    {
        if (Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId) is not { } item) return 0;
        var unlock = item.ItemAction.ValueNullable?.Action.RowId is 1322 or 853 or 2633 or 25183 or 20086 or 1013 ? 50 : 0;
        return unlock + item.Rarity * 10;
    }

    private void Done()
    {
        if (Draws > 0) log(Draws == 1 ? L($"Drew {Draws} cosmic fortune with {planet.Name()} credits.") : L($"Drew {Draws} cosmic fortunes with {planet.Name()} credits."), false);
        Status = L("Fortunes drawn");
        step = Step.Done;
    }

    private void Fail(string why)
    {
        DebugLog.Write("fortune", "[!] " + why);
        travel.Cancel();
        Failure = why;
        if (AtCounter)
        {
            failedAtCounter = true;
            leaving.Begin(DateTime.UtcNow, WindowLeaving.Within);
            Interact.StopApproach();
        }
        step = Step.Failed;
    }

    /// <summary>
    /// After a draw that failed at the counter: true while a window of the visit is still open or the game holds the character (his menu
    /// can come back a moment after another window closed), for <see cref="WindowLeaving.Within"/> at most. Nothing closes while the
    /// game has scene tasks pending, which is why some of the draws fail.
    /// </summary>
    public bool StillLeaving()
    {
        if (step != Step.Failed || !failedAtCounter || leaving.Late(DateTime.UtcNow)) return false;
        if (DateTime.UtcNow < waitUntil) return true;
        var windows = CounterWindows.ToClose(atCounter: true, ownQuestion: QuestionShape.AnyFits(Questions.Prompt(), DrawQuestions.Value))
            .Append("WKSLottery").ToList();
        if (CounterVisit.Leave(leaving, windows) is LeavingStep.Done or LeavingStep.TimedOut) return false;
        Wait(0.3);
        return true;
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);

    /// <summary>Orbitingway's price questions: "Pay … for a cosmic fortune?" and "Trade … for a Big Bang fortune?" (rows 24 and 25).</summary>
    private static readonly Lazy<IReadOnlyList<QuestionShape>> PriceQuestion = new(() => Questions.Raw("custom/009/CtsWksLot_00918", 1, 24, 25));

    /// <summary>After a spin: "Pay … to draw another cosmic fortune?" and "Trade … to draw another Big Bang fortune?" (Addon 16915, 16934).</summary>
    public static readonly uint[] AgainQuestionRows = { 16915, 16934 };

    private static readonly Lazy<IReadOnlyList<QuestionShape>> AgainQuestion = new(() => Questions.Addon(AgainQuestionRows));

    /// <summary>Either of them (the wheels' Yes/No may be either).</summary>
    private static readonly Lazy<IReadOnlyList<QuestionShape>> DrawQuestions = new(() => PriceQuestion.Value.Concat(AgainQuestion.Value).ToList());

    /// <summary>Yes to the price question; any other Yes/No is left alone and the draw stops with the reason. True when a Yes/No was up.</summary>
    private bool AnswerPrice()
    {
        switch (Questions.Answer(PriceQuestion.Value))
        {
            case QuestionAnswer.Answered: Wait(0.8); return true;
            case QuestionAnswer.Held: Wait(0.3); return true;
            case QuestionAnswer.NotOurs: Fail(L($"Stopped at Orbitingway: {Questions.NotOursReason}.")); return true;
            case QuestionAnswer.Unclickable: Fail(L($"Stopped at Orbitingway: {Questions.UnclickableReason}.")); return true;
            default: return false;
        }
    }

    /// <summary>The entry that pays in the open menu; null when none is open or it isn't the price question (<see cref="DrawMenu"/>).</summary>
    private static (Action Pick, bool KnownText)? PayEntry()
    {
        if (QuestSteps.Menu() is not { } menu) return null;
        // Not the player's target: that is Orbitingway since the click, whoever the menu is from.
        var atOrbitingway = Services.Objects.SearchById(FailureWindow.SceneActor()) is { } npc && CosmicData.FortuneIds.Contains(npc.BaseId);
        var entry = DrawMenu.YesEntry(menu.Prompt, menu.Entries, DrawQuestions.Value, Text(26), atOrbitingway);
        return entry < 0 ? null : (() => menu.Select(entry), QuestionShape.AnyFits(menu.Prompt, DrawQuestions.Value));
    }

    /// <summary>Orbitingway's menu text (row 6 Big Bang fortune, 7 cosmic fortune, 9 nothing, 26 yes), up to its first placeholder.</summary>
    private static string Text(uint row)
    {
        try
        {
            var s = Services.Data.Excel.GetSheet<RawRow>(Dalamud.Utility.ClientLanguageExtensions.ToLumina(Services.Data.Language), "custom/009/CtsWksLot_00918");
            var text = s.GetRowOrDefault(row)?.ReadStringColumn(1).ExtractText() ?? "";
            var cut = text.IndexOf('(');
            return (cut > 0 ? text[..cut] : text).Trim().TrimEnd('.');
        }
        catch (Exception e)
        {
            Services.Log.Debug("Couldn't read Orbitingway's menu: {Message}", e.Message);
            return row switch { 6 => "Big Bang fortune", 7 => "cosmic fortune", 26 => "Yes", _ => "Nothing" };
        }
    }
}
