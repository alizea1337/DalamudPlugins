using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Cosmic.Data;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Run;

/// <summary>
/// Upgrades one class's cosmic tool at Researchingway: walk to him, "Report research data" (his first entry, checked
/// by what comes next: the list of classes), the class by its name, then the confirmation, answered only when it names
/// the tool. Done when the game's stage for the class goes up; his main menu, which the game shows again after the
/// exchange, is then left through "Nothing." before the gearset changes, and his windows are closed whenever the
/// upgrade ends (one that won't close stops it with a plain reason). Research comes in whether the tool is worn or not, so the
/// new tool goes on (and the gearset is saved with it) only when its item level beats the gearset's main hand. Every
/// wait is bounded and anything unexpected stops with the reason (and the menu entries seen, in the debug log; never a
/// question's text). Ticked on the framework thread.
/// <para>
/// Two kinds of upgrade (his texts say which): most stages hand over a new tool ("obtain the corresponding cosmic tool",
/// which needs a free bag slot), the v1.1 and v1.2 stages enhance the tool held ("have your hypersaw enhanced?"). An
/// enhancement asks with a tick box that has to be ticked before Yes works, and the game refuses it while the tool is
/// worn ("Unable to complete trade. The selected gear is currently equipped."), so a worn tool comes off first (another
/// class's gearset). The enhanced tool replaces the old one, so it goes back into the gearset that held the old one.
/// </para>
/// </summary>
/// <remarks>
/// ICE's turn-in task was the reference for the order of the windows; the class is picked by its name here rather
/// than by counting unlocked classes, and the confirmation only from a whitelist.
/// </remarks>
internal sealed unsafe class ToolUpgrade
{
    private enum Step { Idle, Away, Travel, Talk, Report, Class, Confirm, Wait, Leave, Gearset, Equip, Done, Failed }

    private readonly Action<string, bool> log;
    private readonly Travel travel = new() { RoofAware = true };
    private Step step = Step.Idle;
    private uint classJob;
    private Planet planet;
    private int heldBefore;
    private uint newTool;
    private uint oldTool;
    /// <summary>The gearset whose main hand is the old tool, or -1: an enhancement takes the old tool away.</summary>
    private int oldGearset = -1;
    private int awayGearset = -1;
    private bool awaySent;
    private int ticks;
    private int gearset = -1;
    private uint savedMainHand;
    private bool saving;
    private bool saveSent;
    private DateTime waitUntil;
    private DateTime deadline;
    private DateTime giveUpAt;
    private int tries;
    private CosmicData data = null!;
    /// <summary>His main menu's entries as the upgrade first saw them: a menu with these is his.</summary>
    private IReadOnlyList<string> hisMenu = [];
    /// <summary>This upgrade talked to him, so leaving waits for his event to let the character go.</summary>
    private bool talked;
    private readonly ArrivalLook arrival = new();
    /// <summary>What comes once his counter is left (<see cref="Step.Leave"/>).</summary>
    private Action? afterLeave;

    public ToolUpgrade(Action<string, bool> log) => this.log = log;

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    /// <summary>The class's tool was upgraded at Researchingway: a failure from then on (putting it on, leaving his counter) is no failed upgrade.</summary>
    public bool Upgraded { get; private set; }
    /// <summary>It stopped at a question that isn't Researchingway's, left open for the player: the run can't go on past it.</summary>
    public bool LeftQuestion { get; private set; }
    /// <summary>The class whose tool is being upgraded.</summary>
    public uint ClassJob => classJob;
    public bool Finished => step is Step.Done or Step.Failed;

    /// <summary>The class's tool has materia melded in it (an enhancement loses it, his question says).</summary>
    public static bool HasMateria(CosmicData data, ToolProgress tool)
    {
        var item = data.ToolItem(tool.ClassJob, tool.Held);
        if (item == 0) return false;
        var inv = InventoryManager.Instance();
        if (inv == null) return false;
        foreach (var place in new[] { InventoryType.EquippedItems, InventoryType.ArmoryMainHand, InventoryType.Inventory1, InventoryType.Inventory2,
                     InventoryType.Inventory3, InventoryType.Inventory4 })
        {
            var c = inv->GetInventoryContainer(place);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
                if (c->GetInventorySlot(i) is var s && s != null && s->GetBaseItemId() == item && s->Materia[0] != 0) return true;
        }
        return false;
    }

    public void Begin(CosmicData cosmic, uint job, Planet where, ToolProgress tool)
    {
        data = cosmic;
        classJob = job;
        planet = where;
        heldBefore = tool.Held;
        newTool = data.ToolItem(job, tool.Held + 1);
        oldTool = tool.Held >= 0 ? data.ToolItem(job, tool.Held) : 0;
        oldGearset = GearsetHolding(job, oldTool);
        awayGearset = -1;
        awaySent = false;
        ticks = 0;
        gearset = -1;
        tries = 0;
        Failure = null;
        Upgraded = false;
        LeftQuestion = false;
        hisMenu = [];
        talked = false;
        afterLeave = null;
        giveUpAt = DateTime.UtcNow.AddMinutes(5);
        DebugLog.Write("tools", $"upgrade {classJob}: stage {heldBefore} -> {heldBefore + 1}, old tool {oldTool} (worn {GameState.Wearing(oldTool)}, "
                                + $"gearset {(oldGearset < 0 ? "none" : (oldGearset + 1).ToString())}), new tool {newTool}, on {where}, free bag slots {Stock.FreeSlots()}");
        if (Stock.FreeSlots() < 1) { Fail(L("There's no free bag slot for the new tool.")); return; }
        // The game won't enhance a tool that's worn: another class's gearset on first (not mounted, so before the walk).
        if (GameState.Wearing(oldTool)) { To(Step.Away, 15); Status = L("Taking the tool off"); return; }
        StartTravel();
    }

    /// <summary>To the spot in front of his counter, at its height: there's no floor where he stands, and the floor nearest
    /// to him is the balcony above (on Sinus Ardorum), where a walk to him ends otherwise.</summary>
    private void StartTravel()
    {
        var npc = CosmicData.Researcher(planet);
        var stand = npc.Stand ?? npc.Position;
        travel.GoTo("Researchingway", npc.Territory, new System.Numerics.Vector2(stand.X, stand.Z), 1.5f, () => stand, stand.Y);
        step = Step.Travel;
        Status = L("Going to Researchingway");
    }

    /// <summary>Another class's gearset on, so the old tool isn't worn when he enhances it.</summary>
    private void TakeOff()
    {
        if (!GameState.Wearing(oldTool) && !Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Casting])
        {
            DebugLog.Write("tools", $"old tool {oldTool} off (gearset {awayGearset + 1} on)");
            StartTravel();
            return;
        }
        var name = CosmicPlanner.JobName(classJob);
        if (awayGearset < 0) awayGearset = OtherGearset(classJob, oldTool);
        if (awayGearset < 0)
        {
            Fail(L($"{name}'s tool is worn, and Researchingway can't enhance a tool in use: save a gearset for another crafting or gathering class."));
            return;
        }
        var busy = Scene.Busy || Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInEvent]
                   || Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Mounted] || GameState.InCraftingStance;
        if (!awaySent && !busy)
        {
            GameState.EquipGearset(awayGearset);
            awaySent = true;
        }
        if (DateTime.UtcNow > deadline) { Fail(L($"Couldn't take {name}'s tool off (Researchingway can't enhance a tool in use).")); return; }
        Wait(0.5);
    }

    /// <summary>The class's gearset whose main hand is this item, or -1.</summary>
    private static int GearsetHolding(uint job, uint item)
    {
        var module = RaptureGearsetModule.Instance();
        if (module == null || item == 0) return -1;
        for (var i = 0; i < 100; i++)
        {
            var e = module->Entries[i];
            if ((e.Flags & RaptureGearsetModule.GearsetFlag.Exists) != 0 && e.ClassJob == job && e.Items[0].ItemId % 1_000_000 == item) return i;
        }
        return -1;
    }

    /// <summary>The best gearset of another crafting or gathering class that doesn't hold this item, or -1.</summary>
    private static int OtherGearset(uint job, uint item)
    {
        var module = RaptureGearsetModule.Instance();
        if (module == null) return -1;
        var best = -1;
        for (var i = 0; i < 100; i++)
        {
            var e = module->Entries[i];
            if ((e.Flags & RaptureGearsetModule.GearsetFlag.Exists) == 0 || e.ClassJob == job || e.ClassJob is < 8 or > 18) continue;
            if (e.Items[0].ItemId % 1_000_000 == item) continue;
            if (best < 0 || e.ItemLevel > module->Entries[best].ItemLevel) best = i;
        }
        return best;
    }

    public void Cancel()
    {
        travel.Cancel();
        if (step == Step.Talk) Interact.StopApproach();
        var atCounter = step is Step.Talk or Step.Report or Step.Class or Step.Confirm or Step.Wait or Step.Leave;
        foreach (var w in CounterWindows.ToClose(atCounter, ownQuestion: Questions.Prompt() is { } asked && OwnQuestion(asked) >= 0))
            if (Interact.IsOpen(w)) Interact.Close(w);
        if (!Finished) step = Step.Idle;
    }

    public void Tick()
    {
        if (Finished || step == Step.Idle || DateTime.UtcNow < waitUntil) return;
        // Leaving his counter has a bound of its own (and is where a failure ends up).
        if (step != Step.Leave && DateTime.UtcNow > giveUpAt) { Fail(L("The upgrade took far too long.")); return; }
        switch (step)
        {
            case Step.Away: TakeOff(); return;
            case Step.Travel:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? L("Couldn't get to Researchingway.")); return; }
                if (travel.Current == Travel.State.Arrived) { arrival.Begin(DateTime.UtcNow); To(Step.Talk, 20); }
                return;
            case Step.Talk: Talk(); return;
            case Step.Report: Report(); return;
            case Step.Class: PickClass(); return;
            case Step.Confirm: Confirm(); return;
            case Step.Wait: WaitForStage(); return;
            case Step.Leave: LeaveCounter(); return;
            case Step.Gearset: SwitchGearset(); return;
            case Step.Equip: EquipTool(); return;
        }
    }

    private void Talk()
    {
        if (Interact.Ready("SelectString") != null) { To(Step.Report, 8); return; }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        if (Scene.Busy) { Wait(0.3); return; }
        var npc = Interact.Nearest(ObjectKind.EventNpc, id => data.ResearcherIds.Contains(id));
        if (arrival.Waiting(npc != null, DateTime.UtcNow)) { Wait(0.3); return; }
        if (npc == null) { Fail(L("Couldn't find Researchingway here.")); return; }
        if (Interact.RefusalOnFoot(npc) is { } why) { Fail(L($"Couldn't talk to Researchingway: {why}.")); return; }
        if (DateTime.UtcNow > deadline || tries >= VendorTalkBudget.MaxClicks) { Fail(L("Couldn't talk to Researchingway.")); return; }
        // Only a click that went out counts as a try: the character may still be stepping nearer after a refused one.
        if (Interact.TryStart(npc).HasValue) { tries++; talked = true; }
        Status = L("Talking to Researchingway");
        Wait(1.2);
    }

    /// <summary>His menu: the first entry reports research data (the next window, the list of classes, confirms it).</summary>
    private void Report()
    {
        if (Interact.Ready("SelectIconString") != null) { To(Step.Class, 8); return; }
        var menu = Interact.Menu();
        if (menu is { Count: >= 2 } && Interact.Ready("SelectString") != null && !Scene.Busy)
        {
            DebugLog.Write("tools", $"Researchingway's menu: [{string.Join(" | ", menu.Select(e => e.Text.Trim()))}]");
            hisMenu = menu.Select(e => e.Text).ToList();
            menu[0].Select();
            To(Step.Class, 8);
            Wait(1);
            return;
        }
        if (DateTime.UtcNow > deadline) { Fail(L("Researchingway's menu didn't show.")); return; }
        Wait(0.3);
    }

    /// <summary>The list of classes: the one being upgraded, by its name.</summary>
    private void PickClass()
    {
        var menu = Interact.Ready("SelectIconString") != null ? Interact.Menu() : null;
        if (menu == null)
        {
            if (Interact.Ready("SelectString") != null && DateTime.UtcNow > deadline.AddSeconds(-6))
            {
                // Still his first menu (or another one): not the list of classes, so the first entry wasn't the report.
                DebugLog.Write("tools", $"[!] expected the list of classes, got: [{string.Join(" | ", Interact.Menu()?.Select(e => e.Text.Trim()) ?? Array.Empty<string>())}]");
                Interact.Close("SelectString");
                Fail(L("Researchingway's menu wasn't the one expected (see the debug log)."));
                return;
            }
            if (DateTime.UtcNow > deadline) { Fail(L("The list of classes didn't show at Researchingway.")); return; }
            Wait(0.3);
            return;
        }
        var name = CosmicPlanner.JobName(classJob);
        var at = menu.FindIndex(e => e.Text.Trim().Equals(name, StringComparison.CurrentCultureIgnoreCase));
        if (at < 0) at = menu.FindIndex(e => e.Text.Contains(name, StringComparison.CurrentCultureIgnoreCase));
        DebugLog.Write("tools", $"classes: [{string.Join(" | ", menu.Select(e => e.Text.Trim()))}], picking {name} at {at}");
        if (at < 0)
        {
            Interact.Close("SelectIconString");
            Fail(L($"{name} isn't in Researchingway's list of classes."));
            return;
        }
        if (Scene.Busy) { Wait(0.3); return; }
        menu[at].Select();
        To(Step.Confirm, 10);
        Wait(1);
    }

    /// <summary>
    /// The confirmation ("Report N-6 Weaver Data and obtain the corresponding cosmic tool?"): Yes only when it's one of
    /// Researchingway's own questions (his talk sheet, the game's placeholders standing for anything) and names the class.
    /// Any other question is left open for the player, and its text never goes into the debug log (it can name a player).
    /// </summary>
    private void Confirm()
    {
        if (Interact.Ready("SelectYesno") is var yn && yn != null)
        {
            var text = new ECommons.UIHelpers.AddonMasterImplementations.AddonMaster.SelectYesno((nint)yn).Text ?? "";
            if (Scene.Busy) { Wait(0.3); return; }
            var row = OwnQuestion(text);
            var key = row >= 0 ? OwnQuestions()[row].Key : "";
            var named = text.Contains(CosmicPlanner.JobName(classJob), StringComparison.CurrentCultureIgnoreCase);
            var question = CosmicTools.Question(his: row >= 0, named);
            if (ticks == 0)
                DebugLog.Write("tools", $"confirmation: {question} (his text {row} of {OwnQuestions().Count}, {(key.Length > 0 ? key : "no key")}, names the class {named})");
            if (question == UpgradeQuestion.Leave)
            {
                LeftQuestion = true;
                Fail(L($"Stopped at Researchingway: {Questions.NotOursReason}."));
                return;
            }
            if (question == UpgradeQuestion.Decline)
            {
                Interact.No();
                Fail(L("Researchingway asked something unexpected, so it was declined (see the debug log)."));
                return;
            }
            // An enhancement's question has a tick box ("Report research data.") that Yes waits for.
            var addon = (AddonSelectYesno*)yn;
            var box = addon->ConfirmCheckBox;
            var action = CosmicTools.Confirmation(ReadBox(box), Interact.ButtonReady(addon->YesButton));
            if (action == ToolConfirmation.Confirm && Interact.Yes(yn, respectDisabled: true))
            {
                To(Step.Wait, 20);
                Wait(1);
                return;
            }
            if (DateTime.UtcNow > deadline)
            {
                Interact.No(yn);
                Fail(action == ToolConfirmation.Tick
                    ? L("The tick box on Researchingway's question wouldn't tick, so the upgrade stopped.")
                    : L("Yes wasn't available on Researchingway's question, so the upgrade stopped."));
                return;
            }
            if (action == ToolConfirmation.Tick && ticks < 4)
            {
                ++ticks;
                var clicked = TickConfirmationBox(yn, box);
                DebugLog.Write("tools", $"confirmation tick {ticks}: {(clicked ? "clicked" : "no click registered on the box")}");
            }
            Wait(0.4);
            return;
        }
        // Straight to his talk (no confirmation): wait for the stage to change.
        if (Interact.SkipTalk()) { Wait(0.3); To(Step.Wait, 20); return; }
        if (DateTime.UtcNow > deadline) { Fail(L("Researchingway didn't ask to confirm the upgrade.")); return; }
        Wait(0.3);
    }

    private static UpgradeBox ReadBox(AtkComponentCheckBox* box)
    {
        if (box == null) return UpgradeBox.Hidden;
        if (box->OwnerNode == null) return UpgradeBox.Unavailable;
        if (!box->OwnerNode->AtkResNode.IsVisible()) return UpgradeBox.Hidden;
        if (box->IsChecked) return UpgradeBox.Ticked;
        return box->IsEnabled ? UpgradeBox.Unticked : UpgradeBox.Unavailable;
    }

    // The checkbox normally changes its state before the window receives ButtonClick.
    // Sending the first registered event alone leaves it unticked (#25).
    private static bool TickConfirmationBox(AtkUnitBase* window, AtkComponentCheckBox* box)
    {
        var evt = box->OwnerNode->AtkEventManager.Event;
        for (var i = 0; evt != null && i < 64; ++i, evt = evt->NextEvent)
        {
            if (evt->State.EventType != AtkEventType.ButtonClick || evt->Listener != &window->AtkEventListener
                || (evt->State.StateFlags & AtkEventStateFlags.IsGlobalEvent) != 0) continue;
            var click = *evt;
            AtkEventData input = default;
            box->SetChecked(true);
            window->ReceiveEvent(AtkEventType.ButtonClick, (int)click.Param, &click, &input);
            return true;
        }
        return false;
    }

    /// <summary>His talk clicked through until the class's stage has gone up; then his counter is left before anything else.</summary>
    private void WaitForStage()
    {
        if (CosmicResearch.Tool(classJob) is { } now && now.Held > heldBefore)
        {
            Upgraded = true;
            log(L($"Upgraded {CosmicPlanner.JobName(classJob)}'s tool to {ItemName(newTool)}."), false);
            // The game shows his main menu again after the exchange and holds the character in his event while it is
            // open: no gearset change goes through, and nobody else can be talked to, until it's closed.
            Leave(AfterUpgrade);
            return;
        }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        if (DateTime.UtcNow > deadline)
        {
            Fail(L($"{CosmicPlanner.JobName(classJob)}'s tool didn't change at Researchingway (see the debug log)."));
            return;
        }
        Wait(0.3);
    }

    /// <summary>The new tool into the gearset, once his counter is left.</summary>
    private void AfterUpgrade()
    {
        // An enhancement takes the old tool away: the gearset that held it gets the new one, whatever its item level.
        var replaced = oldGearset >= 0 && !Holds(oldTool);
        gearset = replaced ? oldGearset : GameState.BestGearset(classJob);
        if (gearset < 0 || newTool == 0)
        {
            log(gearset < 0 ? L("The new tool isn't in a gearset (no gearset saved for the class); research comes in all the same.") : L("The new tool isn't in a gearset (its item wasn't found); research comes in all the same."), false);
            Done();
            return;
        }
        // Research comes in whether the tool is worn or not: the new one goes on only when it beats the gearset's main hand
        // (the early prototypes are far below the tools crafters use, and wearing one would cost golds).
        if (!replaced && !BeatsGearset(gearset, newTool)) { Done(); return; }
        if (replaced) DebugLog.Write("tools", $"old tool {oldTool} is gone (enhanced): new tool {newTool} into gearset {gearset + 1}");
        savedMainHand = Gearsets.SavedMainHand(gearset);
        saving = saveSent = false;
        To(Step.Gearset, 15);
        switchSent = switchedClass = false;
        Wait(0.5);
    }

    /// <summary>Leaves his counter (bounded), then <paramref name="then"/>.</summary>
    private void Leave(Action then)
    {
        afterLeave = then;
        To(Step.Leave, 10);
    }

    /// <summary>
    /// His talk clicked through, his list of classes closed, his menu left through its last entry, "Nothing."
    /// (<see cref="CosmicTools.Leaving"/>), until nothing of his is open and the game lets the character go. When the
    /// bound runs out with a window still open, the upgrade stops with a plain reason; held without a window, it goes on.
    /// </summary>
    private void LeaveCounter()
    {
        var menuOpen = Interact.IsOpen("SelectString");
        var classList = Interact.IsOpen("SelectIconString");
        var entries = menuOpen && !classList ? Interact.Menu() : null;
        var target = Services.Targets.Target;
        var targetIsHim = target != null && data.ResearcherIds.Contains(target.BaseId);
        var view = new CounterView(
            Talk: Interact.IsOpen("Talk"),
            Menu: menuOpen,
            MenuLeavable: entries != null && CosmicTools.LeavableMenu(hisMenu, entries.Select(e => e.Text).ToList(), targetIsHim, talked),
            ClassList: classList,
            Question: Interact.IsOpen("SelectYesno"),
            SceneBusy: Scene.Busy,
            Occupied: Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInEvent]
                      || Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInQuestEvent],
            Talked: talked,
            TimedOut: DateTime.UtcNow > deadline);
        var action = CosmicTools.Leaving(view);
        if (action == CounterLeave.Done)
        {
            if (view.TimedOut) DebugLog.Write("tools", $"[!] leaving Researchingway: still held after 10 s ({view}); going on");
            var then = afterLeave;
            afterLeave = null;
            then?.Invoke();
            return;
        }
        if (action == CounterLeave.GiveUp)
        {
            var entriesSeen = entries == null ? "" : $", menu [{string.Join(" | ", entries.Select(e => e.Text.Trim()))}]";
            DebugLog.Write("tools", $"[!] leaving Researchingway: a window still open after 10 s ({view}{entriesSeen})");
            afterLeave = null;
            // An earlier failure keeps its own reason; either way the upgrade ends here, not in another round of leaving.
            Failure ??= L("A window at Researchingway stayed open and couldn't be closed (see the debug log).");
            step = Step.Failed;
            return;
        }
        switch (action)
        {
            case CounterLeave.SkipTalk:
                Interact.SkipTalk();
                Wait(0.3);
                return;
            case CounterLeave.CloseClassList:
                DebugLog.Write("tools", "leaving Researchingway: closing his list of classes");
                Interact.Close("SelectIconString");
                Wait(0.5);
                return;
            case CounterLeave.PickLast:
                DebugLog.Write("tools", $"leaving Researchingway: \"{entries![^1].Text.Trim()}\" in his menu");
                entries[^1].Select();
                Wait(0.8);
                return;
            default:
                Wait(0.3);
                return;
        }
    }

    private bool switchSent;
    private bool switchedClass;

    /// <summary>
    /// The chosen gearset on, once his talk is over and nothing else holds the character. A set whose saved main hand is gone
    /// may not count as worn once on, so after a switch from another class being on the class is enough to put the tool on;
    /// the set is then saved only if the game counts it as worn, otherwise the player is asked to save it.
    /// </summary>
    private void SwitchGearset()
    {
        if ((GameState.CurrentGearset == gearset || switchedClass && GameState.CurrentJob == classJob) && !Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Casting])
        {
            To(Step.Equip, 8);
            return;
        }
        if (!switchSent)
        {
            if (Interact.SkipTalk()) { Wait(0.3); return; }
            var busy = Scene.Busy || Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInEvent]
                       || Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInQuestEvent];
            if (!busy)
            {
                switchedClass = GameState.CurrentJob != classJob;
                GameState.EquipGearset(gearset);
                switchSent = true;
            }
            if (DateTime.UtcNow <= deadline) { Wait(0.5); return; }
        }
        if (DateTime.UtcNow > deadline)
        {
            log(L($"Couldn't switch to {CosmicPlanner.JobName(classJob)} to put the new tool on; put it on and save the gearset yourself."), true);
            Done();
            return;
        }
        Wait(0.3);
    }

    /// <summary>The new tool on, then the gearset saved with it when the tool is all that differs from it.</summary>
    private void EquipTool()
    {
        if (GameState.Wearing(newTool))
        {
            // Saving gets its own bound once the tool is on. The native return value isn't reliable, so the saved entry is read back.
            if (!saving) { saving = true; deadline = DateTime.UtcNow.AddSeconds(8); }
            if (Gearsets.SavedMainHand(gearset) == newTool)
            {
                DebugLog.Write("tools", $"new tool {newTool} on, gearset {gearset + 1} saved");
                Done();
                return;
            }
            var onlyTool = Gearsets.OnlyMainHandChanged(gearset, classJob, savedMainHand, newTool);
            if (DateTime.UtcNow > deadline)
            {
                DebugLog.Write("tools", $"new tool {newTool} on, gearset {gearset + 1} not saved: current set {GameState.CurrentGearset + 1}, "
                    + $"saved main hand {Gearsets.SavedMainHand(gearset)} (was {savedMainHand}), main hand only {onlyTool}, save sent {saveSent}, "
                    + $"gearset window {Gearsets.WindowOpen()}, scene {Scene.Busy}");
                log(onlyTool || GameState.CurrentGearset != gearset
                    ? L($"{ItemName(newTool)} is on, but gearset {gearset + 1} couldn't be saved. Save it yourself.")
                    : L($"{ItemName(newTool)} is on, but gearset {gearset + 1} wasn't saved because more than the tool differs from it. Check it and save it yourself."), true);
                Done();
                return;
            }
            if (onlyTool && !saveSent && Gearsets.SaveMainHand(gearset, classJob, savedMainHand, newTool)) { saveSent = true; Wait(0.8); return; }
            Wait(0.3);
            return;
        }
        if (tries < 100 && GameState.Equip(newTool)) { tries = 100; Wait(0.8); return; }
        if (DateTime.UtcNow > deadline)
        {
            log(L($"Couldn't put {ItemName(newTool)} on; put it on and save the gearset yourself (crafting is judged on the gearset)."), true);
            Done();
            return;
        }
        Wait(0.3);
    }

    /// <summary>The tool's item level is above the main hand saved in the gearset.</summary>
    private static bool BeatsGearset(int index, uint tool)
    {
        var module = RaptureGearsetModule.Instance();
        if (module == null) return false;
        var items = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        var saved = module->Entries[index].Items[0].ItemId % 1_000_000;
        var savedLevel = items.GetRowOrDefault(saved)?.LevelItem.RowId ?? 0;
        var toolLevel = items.GetRowOrDefault(tool)?.LevelItem.RowId ?? 0;
        DebugLog.Write("tools", $"new tool {tool} item level {toolLevel}; gearset {index + 1} main hand {saved} item level {savedLevel}");
        return toolLevel > savedLevel;
    }

    private void To(Step next, double seconds)
    {
        step = next;
        deadline = DateTime.UtcNow.AddSeconds(seconds);
    }

    /// <summary>Finished once his counter is left: nothing of his may be open when the loop takes over again.</summary>
    private void Done()
    {
        Status = L("Tool upgraded");
        Leave(() => step = Step.Done);
    }

    /// <summary>Failed once his counter is left: a declined question or a wrong menu can bring his main menu back.</summary>
    private void Fail(string why)
    {
        DebugLog.Write("tools", "[!] " + why);
        travel.Cancel();
        if (step == Step.Talk) Interact.StopApproach();
        Failure = why;
        Leave(() => step = Step.Failed);
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);

    private static string ItemName(uint id)
        => id == 0 ? "" : Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id)?.Name.ExtractText() ?? "";

    /// <summary>The item is worn, in the armoury chest or in the bags.</summary>
    private static bool Holds(uint item)
    {
        var inv = InventoryManager.Instance();
        if (inv == null || item == 0) return false;
        foreach (var place in new[] { InventoryType.EquippedItems, InventoryType.ArmoryMainHand, InventoryType.Inventory1, InventoryType.Inventory2,
                     InventoryType.Inventory3, InventoryType.Inventory4 })
        {
            var c = inv->GetInventoryContainer(place);
            if (c == null || !c->IsLoaded) continue;
            for (var i = 0; i < c->Size; i++)
                if (c->GetInventorySlot(i) is var s && s != null && s->GetBaseItemId() == item) return true;
        }
        return false;
    }

    private static List<(string Key, string[] Pieces)>? ownQuestions;

    /// <summary>Which of his texts a question is (its fixed pieces all there, in order, enough of them to tell), or -1.</summary>
    private static int OwnQuestion(string text)
    {
        var all = OwnQuestions();
        for (var i = 0; i < all.Count; i++)
        {
            var pieces = all[i].Pieces;
            if (pieces.Sum(p => p.Length) < 15) continue;
            var at = 0;
            var found = true;
            foreach (var piece in pieces)
            {
                var hit = text.IndexOf(piece, at, StringComparison.CurrentCultureIgnoreCase);
                if (hit < 0) { found = false; break; }
                at = hit + piece.Length;
            }
            if (found) return i;
        }
        return -1;
    }

    /// <summary>
    /// Researchingway's own texts (his talk sheet, in the game's language), each as its fixed pieces: the game fills the
    /// gaps between them (a dataset's name, a class).
    /// </summary>
    private static List<(string Key, string[] Pieces)> OwnQuestions()
    {
        if (ownQuestions != null) return ownQuestions;
        ownQuestions = new List<(string Key, string[] Pieces)>();
        try
        {
            var sheet = Services.Data.Excel.GetSheet<RawRow>(Dalamud.Utility.ClientLanguageExtensions.ToLumina(Services.Data.Language), "custom/009/CtsWksSdgAttendant_00920");
            foreach (var row in sheet)
            {
                var pieces = new List<string>();
                var piece = new System.Text.StringBuilder();
                foreach (var payload in row.ReadStringColumn(1))
                {
                    if (payload.Type == Lumina.Text.ReadOnly.ReadOnlySePayloadType.Text)
                    {
                        piece.Append(System.Text.Encoding.UTF8.GetString(payload.Body.Span));
                        continue;
                    }
                    if (piece.ToString().Trim() is { Length: > 0 } done) pieces.Add(done);
                    piece.Clear();
                }
                if (piece.ToString().Trim() is { Length: > 0 } last) pieces.Add(last);
                if (pieces.Count > 0) ownQuestions.Add((row.ReadStringColumn(0).ExtractText(), pieces.ToArray()));
            }
        }
        catch (Exception e)
        {
            Services.Log.Debug("Couldn't read Researchingway's texts: {Message}", e.Message);
        }
        return ownQuestions;
    }
}
