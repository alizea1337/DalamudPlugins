using System.Collections.Generic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

internal enum RelicPhase
{
    Check, ChangeClass, Travel, Accept, LeaveQuest, Shop, Row, Trade, Payment, CloseShop,
    WearSpare, Deliver, Verify, EquipSet, EquipTool, UpdateSet, Quality,
}

internal enum RelicStep { Contact, Talk, Menu, ClassChoice, Request, Confirm, Result, ItemArrival }

/// <summary>One deadline per phase in monotonic milliseconds. Count only fired presses.</summary>
internal sealed class RelicGuard
{
    public const int GearsetWait = 10000;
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
        if (step == null || step == current || ResultComplete || Expired(now)) return;
        step = current;
        var duration = current switch { RelicStep.Talk => 30000, RelicStep.ItemArrival => 20000, _ => 10000 };
        deadline = System.Math.Min(now + duration, visitDeadline);
    }

    public bool ResultComplete => presses.ContainsKey("complete");
    public bool SetRequested => presses.ContainsKey("set");

    public void Completed(long now)
    {
        Step(RelicStep.ItemArrival, now);
        Pressed("complete", now);
    }

    public string? Timeout(long now, bool choosing) => !Expired(now) ? null : choosing
        ? L("No choice was made in time.") : L("The game didn’t confirm the last step. Check your journal and bags.");

    public static RelicPhase AfterChoice(bool shopOpen) => shopOpen ? RelicPhase.Shop : RelicPhase.Check;

    public bool Expired(long now) => now >= deadline;
    public bool Waiting(long now) => now < next;
    public bool CanPress(string action, long now, int limit = 1)
        => !Expired(now) && !Waiting(now) && presses.GetValueOrDefault(action) < (action == "talk" ? 40 : limit);

    public void Pressed(string action, long now)
    {
        presses[action] = presses.GetValueOrDefault(action) + 1;
        next = now + 450;
    }
}
