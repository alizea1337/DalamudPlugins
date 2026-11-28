using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Objects.Enums;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel;
using Provenance.Core.Cosmic;
using Provenance.Data;
using Provenance.Integrations;

namespace Provenance.Run.Cosmic;

/// <summary>
/// Upgrades one class's cosmic tool at Researchingway: walk to him, "Report research data" (his first entry, checked
/// by what comes next: the list of classes), the class by its name, then the confirmation, answered only when it names
/// the tool. Done when the game's stage for the class goes up. Research comes in whether the tool is worn or not, so the
/// new tool goes on (and the gearset is saved with it) only when its item level beats the gearset's main hand. Every
/// wait is bounded and anything unexpected stops with the reason (and the texts seen, in the debug log). Ticked on the
/// framework thread.
/// </summary>
/// <remarks>
/// ICE's turn-in task was the reference for the order of the windows; the class is picked by its name here rather
/// than by counting unlocked classes, and the confirmation only from a whitelist.
/// </remarks>
internal sealed unsafe class ToolUpgrade
{
    private enum Step { Idle, Travel, Talk, Report, Class, Confirm, Wait, Gearset, Equip, Done, Failed }

    private readonly Action<string, bool> log;
    private readonly Travel travel = new() { RoofAware = true };
    private Step step = Step.Idle;
    private uint classJob;
    private Planet planet;
    private int heldBefore;
    private uint newTool;
    private int gearset = -1;
    private DateTime waitUntil;
    private DateTime deadline;
    private DateTime giveUpAt;
    private int tries;
    private CosmicData data = null!;

    public ToolUpgrade(Action<string, bool> log) => this.log = log;

    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    /// <summary>The class whose tool is being upgraded.</summary>
    public uint ClassJob => classJob;
    public bool Finished => step is Step.Done or Step.Failed;

    /// <summary>The class's tool has materia melded in it (what an upgrade does with materia isn't known yet).</summary>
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
        gearset = -1;
        tries = 0;
        Failure = null;
        giveUpAt = DateTime.UtcNow.AddMinutes(5);
        // To the spot in front of his counter, at its height: there's no floor where he stands, and the floor nearest to
        // him is the balcony above (on Sinus Ardorum), where a walk to him ends otherwise.
        var npc = CosmicData.Researcher(where);
        var stand = npc.Stand ?? npc.Position;
        travel.GoTo("Researchingway", npc.Territory, new System.Numerics.Vector2(stand.X, stand.Z), 1.5f, () => stand, stand.Y);
        step = Step.Travel;
        Status = "Going to Researchingway";
        DebugLog.Write("tools", $"upgrade {classJob}: stage {heldBefore} -> {heldBefore + 1}, new tool {newTool}, on {where}");
    }

    public void Cancel()
    {
        travel.Cancel();
        foreach (var w in new[] { "SelectYesno", "SelectString", "SelectIconString" })
            if (Interact.IsOpen(w)) Interact.Close(w);
        if (!Finished) step = Step.Idle;
    }

    public void Tick()
    {
        if (Finished || step == Step.Idle || DateTime.UtcNow < waitUntil) return;
        if (DateTime.UtcNow > giveUpAt) { Fail("The upgrade took far too long."); return; }
        switch (step)
        {
            case Step.Travel:
                travel.Tick();
                Status = travel.Status;
                if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? "Couldn't get to Researchingway."); return; }
                if (travel.Current == Travel.State.Arrived) To(Step.Talk, 20);
                return;
            case Step.Talk: Talk(); return;
            case Step.Report: Report(); return;
            case Step.Class: PickClass(); return;
            case Step.Confirm: Confirm(); return;
            case Step.Wait: WaitForStage(); return;
            case Step.Gearset: SwitchGearset(); return;
            case Step.Equip: EquipTool(); return;
        }
    }

    private void Talk()
    {
        if (Interact.Ready("SelectString") != null) { To(Step.Report, 8); return; }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        if (DeliveryWindow.SceneBusy) { Wait(0.3); return; }
        if (DateTime.UtcNow > deadline || ++tries > 6) { Fail("Couldn't talk to Researchingway."); return; }
        var npc = Interact.Nearest(ObjectKind.EventNpc, id => data.ResearcherIds.Contains(id));
        if (npc == null) { Fail("Couldn't find Researchingway here."); return; }
        Interact.With(npc);
        Status = "Talking to Researchingway";
        Wait(1.2);
    }

    /// <summary>His menu: the first entry reports research data (the next window, the list of classes, confirms it).</summary>
    private void Report()
    {
        if (Interact.Ready("SelectIconString") != null) { To(Step.Class, 8); return; }
        var menu = Interact.Menu();
        if (menu is { Count: >= 2 } && Interact.Ready("SelectString") != null && !DeliveryWindow.SceneBusy)
        {
            DebugLog.Write("tools", $"Researchingway's menu: [{string.Join(" | ", menu.Select(e => e.Text.Trim()))}]");
            menu[0].Select();
            To(Step.Class, 8);
            Wait(1);
            return;
        }
        if (DateTime.UtcNow > deadline) { Fail("Researchingway's menu didn't show."); return; }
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
                Fail("Researchingway's menu wasn't the one expected (see the debug log).");
                return;
            }
            if (DateTime.UtcNow > deadline) { Fail("The list of classes didn't show at Researchingway."); return; }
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
            Fail($"{name} isn't in Researchingway's list of classes.");
            return;
        }
        if (DeliveryWindow.SceneBusy) { Wait(0.3); return; }
        menu[at].Select();
        To(Step.Confirm, 10);
        Wait(1);
    }

    /// <summary>
    /// The confirmation ("Report N-6 Weaver Data and obtain the corresponding cosmic tool?"): Yes only when it's one of
    /// Researchingway's own questions (his talk sheet, the game's placeholders standing for anything) and names the class.
    /// </summary>
    private void Confirm()
    {
        if (Interact.Ready("SelectYesno") is var yn && yn != null)
        {
            var text = new ECommons.UIHelpers.AddonMasterImplementations.AddonMaster.SelectYesno((nint)yn).Text ?? "";
            if (DeliveryWindow.SceneBusy) { Wait(0.3); return; }
            var row = OwnQuestion(text);
            var named = text.Contains(CosmicPlanner.JobName(classJob), StringComparison.CurrentCultureIgnoreCase);
            var known = row >= 0 && named;
            DebugLog.Write("tools", $"confirmation: \"{text.Trim()}\" -> {(known ? $"yes (his text {row})" : $"not on the list (his text {row}, names the class {named})")}");
            if (!known)
            {
                if (row < 0) DebugLog.Write("tools", "his texts: " + string.Join(" | ", OwnQuestions().Select((q, i) => $"{i}: {string.Join(" ~ ", q)}")));
                Interact.No();
                Fail("Researchingway asked something unexpected, so it was declined (see the debug log).");
                return;
            }
            Interact.Yes();
            To(Step.Wait, 20);
            Wait(1);
            return;
        }
        // Straight to his talk (no confirmation): wait for the stage to change.
        if (Interact.SkipTalk()) { Wait(0.3); To(Step.Wait, 20); return; }
        if (DateTime.UtcNow > deadline) { Fail("Researchingway didn't ask to confirm the upgrade."); return; }
        Wait(0.3);
    }

    /// <summary>His talk clicked through until the class's stage has gone up.</summary>
    private void WaitForStage()
    {
        if (CosmicResearch.Tool(classJob) is { } now && now.Held > heldBefore)
        {
            if (Interact.SkipTalk()) { Wait(0.3); return; }
            log($"Upgraded {CosmicPlanner.JobName(classJob)}'s tool to {ItemName(newTool)}.", false);
            gearset = GameState.BestGearset(classJob);
            if (gearset < 0 || newTool == 0)
            {
                log($"The new tool isn't in a gearset ({(gearset < 0 ? "no gearset saved for the class" : "its item wasn't found")}); research comes in all the same.", false);
                Done();
                return;
            }
            // Research comes in whether the tool is worn or not: the new one goes on only when it beats the gearset's main hand
            // (the early prototypes are far below the tools crafters use, and wearing one would cost golds).
            if (!BeatsGearset(gearset, newTool)) { Done(); return; }
            To(Step.Gearset, 15);
            switchSent = false;
            Wait(1);
            return;
        }
        if (Interact.SkipTalk()) { Wait(0.3); return; }
        if (DateTime.UtcNow > deadline)
        {
            Fail($"{CosmicPlanner.JobName(classJob)}'s tool didn't change at Researchingway (is all the research there?).");
            return;
        }
        Wait(0.3);
    }

    private bool switchSent;

    /// <summary>The class's gearset on, once his talk is over and nothing else holds the character.</summary>
    private void SwitchGearset()
    {
        if (GameState.CurrentJob == classJob && !Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.Casting])
        {
            To(Step.Equip, 8);
            return;
        }
        if (!switchSent)
        {
            if (Interact.SkipTalk()) { Wait(0.3); return; }
            var busy = DeliveryWindow.SceneBusy || Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInEvent]
                       || Services.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.OccupiedInQuestEvent];
            if (!busy)
            {
                GameState.EquipGearset(gearset);
                switchSent = true;
            }
            if (DateTime.UtcNow <= deadline) { Wait(0.5); return; }
        }
        if (DateTime.UtcNow > deadline)
        {
            log($"Couldn't switch to {CosmicPlanner.JobName(classJob)} to put the new tool on; put it on and save the gearset yourself.", true);
            Done();
            return;
        }
        Wait(0.3);
    }

    /// <summary>The new tool on, then the gearset saved with it.</summary>
    private void EquipTool()
    {
        if (GameState.Wearing(newTool))
        {
            var module = RaptureGearsetModule.Instance();
            if (module != null && gearset >= 0) module->UpdateGearset(gearset);
            DebugLog.Write("tools", $"new tool {newTool} on, gearset {gearset + 1} saved");
            Done();
            return;
        }
        if (tries < 100 && GameState.Equip(newTool)) { tries = 100; Wait(0.8); return; }
        if (DateTime.UtcNow > deadline)
        {
            log($"Couldn't put {ItemName(newTool)} on; put it on and save the gearset yourself (crafting is judged on the gearset).", true);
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

    private void Done()
    {
        Status = "Tool upgraded";
        step = Step.Done;
    }

    private void Fail(string why)
    {
        DebugLog.Write("tools", "[!] " + why);
        travel.Cancel();
        Failure = why;
        step = Step.Failed;
    }

    private void Wait(double seconds) => waitUntil = DateTime.UtcNow.AddSeconds(seconds);

    private static string ItemName(uint id)
        => id == 0 ? "" : Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id)?.Name.ExtractText() ?? "";

    private static List<string[]>? ownQuestions;

    /// <summary>Which of his texts a question is (its fixed pieces all there, in order, enough of them to tell), or -1.</summary>
    private static int OwnQuestion(string text)
    {
        var all = OwnQuestions();
        for (var i = 0; i < all.Count; i++)
        {
            var pieces = all[i];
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
    private static List<string[]> OwnQuestions()
    {
        if (ownQuestions != null) return ownQuestions;
        ownQuestions = new List<string[]>();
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
                if (pieces.Count > 0) ownQuestions.Add(pieces.ToArray());
            }
        }
        catch (Exception e)
        {
            Services.Log.Debug("Couldn't read Researchingway's texts: {Message}", e.Message);
        }
        return ownQuestions;
    }
}
