using System.Collections.Generic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

internal enum RelicPhase
{
    Check, ChangeClass, Coffer, Produce, Travel, Accept, LeaveQuest, Shop, Row, Trade, Payment, CloseShop,
    WearSpare, Deliver, Verify, EquipSet, EquipTool, UpdateSet, Quality, ConfirmPurchases, NextStage,
    BaseShop, BaseReceipt, LeaveBaseShop, RestoreSet, Diadem, Swap, SwapReceipt, LeaveSwap, Supply, SupplyReceipt, LeaveSupply,
}

internal enum RelicStep { Contact, Talk, Menu, ClassChoice, Request, Confirm, Result, ItemArrival, BaseList }

internal enum ToolAction { Work, Equip, Wait, Stop }

/// <summary>Another class may make a material. Each return must prove the main hand again before work.</summary>
internal sealed class RelicProductionTool
{
    private long? deadline;
    private bool pressed;

    public ToolAction Check(long now, bool chosenClass, bool wearing)
    {
        if (pressed && !chosenClass) return ToolAction.Stop;
        if (!chosenClass || wearing)
        {
            deadline = null;
            pressed = false;
            return ToolAction.Work;
        }
        deadline ??= now + RelicGuard.GearsetWait;
        if (now >= deadline) return ToolAction.Stop;
        return pressed ? ToolAction.Wait : ToolAction.Equip;
    }

    public void Pressed() => pressed = true;
}

/// <summary>One deadline per phase in monotonic milliseconds. Count only fired presses.</summary>
internal sealed class RelicGuard
{
    public const int GearsetWait = 10000;
    public const int ProductionLimit = 8 * 60 * 60 * 1000;
    private readonly Dictionary<string, int> presses = new();
    private long deadline;
    private long next;
    private long visitDeadline;
    private RelicStep? step;

    public void Enter(long now, int milliseconds)
    {
        step = null;
        deadline = now + milliseconds;
        presses.Clear();
    }

    public void BeginVisit(long now)
    {
        Enter(now, 10000);
        step = RelicStep.Contact;
        visitDeadline = now + 90000;
    }

    // A window can stay visible for many frames. Moving between windows never restores press budgets.
    public void Step(RelicStep current, long now)
    {
        if (step == null || step == current || step == RelicStep.BaseList || ResultComplete || Expired(now)) return;
        step = current;
        var duration = current switch { RelicStep.Talk => 30000, RelicStep.ItemArrival => 20000, RelicStep.BaseList => 5000, _ => 10000 };
        deadline = System.Math.Min(now + duration, visitDeadline);
    }

    public bool ResultComplete => presses.ContainsKey("complete");
    public bool SetRequested => presses.ContainsKey("set");

    public void Completed(long now)
    {
        Step(RelicStep.ItemArrival, now);
        Pressed("complete", now);
    }

    public string? Timeout(long now, bool choosing) => !Expired(now) ? null
        : choosing ? L("No choice was made in time.")
        : step == RelicStep.BaseList ? L("The shop list didn’t load. Close the shop and try again.")
        : L("The game didn’t confirm the last step. Check your journal and bags.");

    public static RelicPhase AfterChoice(bool shopOpen) => shopOpen ? RelicPhase.Shop : RelicPhase.Check;
    public static int SectionAttempts(RelicSeries series) => series == RelicSeries.Splendorous ? 2 : 1;

    /// <summary>
    /// Shard menus are allowed on the way to the Firmament and to a zone with no aetheryte of its own (Old Gridania's
    /// Calamity Salvager): a teleport to the nearby city, then its aethernet. Elsewhere the trip is a plain teleport.
    /// </summary>
    public static bool UseAethernet(bool firmament, bool directAetheryte) => firmament || !directAetheryte;

    // Let the exit handler decide whether to close a vendor menu or leave it to the player.
    public static IReadOnlyList<string> ExitMenus { get; } = ["SelectString", "SelectIconString"];
    public static string[] ExitWindows(string shop) => [shop, "Talk", .. ExitMenus];

    public bool Expired(long now) => now >= deadline;
    public void FinishAction(long now) => deadline = System.Math.Min(deadline, now + 120000);
    public bool Waiting(long now) => now < next;
    public bool CanPress(string action, long now, int limit = 1)
        => !Expired(now) && !Waiting(now) && presses.GetValueOrDefault(action) < (action == "talk" ? 40 : limit);

    public void Pressed(string action, long now)
    {
        presses[action] = presses.GetValueOrDefault(action) + 1;
        next = now + 450;
    }
}
