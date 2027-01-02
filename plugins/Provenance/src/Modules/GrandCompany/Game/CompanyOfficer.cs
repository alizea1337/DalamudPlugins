using System;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Provenance.Core.Game;
using Provenance.Modules.GrandCompany.Data;
using Provenance.Modules.GrandCompany.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.GrandCompany.Game;

/// <summary>A visit to the character's own personnel officer. All methods run on the framework thread.</summary>
internal sealed unsafe partial class CompanyOfficer
{
    private readonly ActionReview review;
    /// <summary>For the items reserved for another activity (<see cref="Reservations"/>): never handed in.</summary>
    private readonly Configuration config;

    public CompanyOfficer(ActionReview review, Configuration config)
    {
        this.review = review;
        this.config = config;
    }

    private enum Step
    {
        Idle, Travel, Talk, Menu, Board, Ready, Tab, Row, Request, Options, Filled, Reward, Verify,
        Delivered, Leave, Closed, Limit, Failed,
    }

    private const string BoardWindow = "GrandCompanySupplyList";
    private const string RewardWindow = "GrandCompanySupplyReward";
    private readonly Travel travel = new();
    private Step step;
    private DateTime deadline, nextAction, quietSince;
    private byte company;
    private uint npcId, territory;
    private ulong actor;
    private ushort boardId;
    private readonly CompanyDismissal dismissal = new();
    private string menuText = "";
    private bool cap, holding, closedMenu;

    public bool Ready => step is Step.Ready or Step.Delivered;
    public bool Delivered => step == Step.Delivered;
    public bool Closed => step is Step.Closed or Step.Limit;
    public bool SealLimit => step == Step.Limit;
    public uint? SealsToSpend { get; private set; }
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }

    public void BeginVisit(byte company)
    {
        Cancel();
        SealsToSpend = null;
        this.company = company;
        if (!CurrentCompany() || CompanyOfficers.Location(company) is not { } location)
        {
            Fail(L("Couldn't find your company's personnel officer in the game data."));
            return;
        }
        npcId = location.Object.RowId;
        territory = location.Territory.RowId;
        menuText = CompanyOfficers.MenuText();
        if (menuText.Length == 0) { Fail(L("Couldn't read the officer's delivery menu in your language.")); return; }

        var board = Interact.Ready(BoardWindow);
        var live = CompanyMissions.Read(); // Also expires a previous board that has since closed.
        if (Services.Targets.Target is { } target && target.ObjectKind == ObjectKind.EventNpc
            && target.BaseId == npcId && Interact.Distance(target) <= 8f && Services.ClientState.TerritoryType == territory)
        {
            if (board != null && !OtherWindow())
            {
                actor = target.GameObjectId;
                InspectBoard(board, live);
                return;
            }
            if (board == null && !Interact.IsOpen("SelectYesno") && !Interact.IsOpen("Request")
                && Interact.Menu() is { } entries && entries.Any(e => SameMenuText(e.Text)))
            {
                actor = target.GameObjectId;
                Enter(Step.Menu, L("Opening the officer's delivery menu"));
                return;
            }
        }
        if (board != null || OtherWindow()) { Fail(L("Close the open conversation or hand-over window, then start the visit again.")); return; }
        travel.GoTo(L("your company's personnel officer"), territory, new Vector2(location.X, location.Z),
            3.5f, () => FindOfficer()?.Position, location.Y, variedEnd: true);
        Enter(Step.Travel, travel.Status, 420);
    }

    public void TickVisit()
    {
        if (step is not (Step.Travel or Step.Talk or Step.Menu or Step.Board) || !CanTick()) return;
        if (!CurrentCompany()) { Fail(L("Your Grand Company changed during the visit.")); return; }
        if (step == Step.Travel)
        {
            travel.Tick();
            Status = travel.Status;
            if (travel.Current == Travel.State.Failed) { Fail(travel.Failure ?? L("Couldn't reach the personnel officer.")); return; }
            if (travel.Current == Travel.State.Arrived) Enter(Step.Talk, L("Talking to your company's personnel officer"));
            return;
        }
        if (step == Step.Menu && WithOfficer() && !Interact.IsOpen("SelectYesno") && !Interact.IsOpen("SelectString")
            && !Interact.IsOpen("SelectIconString") && Interact.SkipTalk()) { Delay(); return; }
        if (Scene.Busy) return;
        if (step == Step.Talk)
        {
            if (OtherWindow() || Interact.IsOpen(BoardWindow)) { Fail(L("Another conversation opened before the officer could be contacted.")); return; }
            if (FindOfficer() is not { } officer || Interact.Distance(officer) > 8f) return;
            if (Interact.RefusalOnFoot(officer) is { } why) { Fail(why); return; }
            if (Interact.With(officer))
            {
                actor = officer.GameObjectId;
                Enter(Step.Menu, L("Waiting for the officer's delivery menu"));
            }
            Delay();
            return;
        }
        if (!WithOfficer()) { Fail(L("The conversation with your personnel officer changed.")); return; }
        if (Interact.IsOpen("SelectYesno") || Interact.IsOpen("Request"))
        {
            Fail(L("A different question opened while speaking to the personnel officer."));
            return;
        }
        if (step == Step.Menu)
        {
            if (Interact.Menu() is { Count: > 0 } entries)
            {
                var choices = entries.Where(e => SameMenuText(e.Text)).ToArray();
                if (choices.Length != 1) { Fail(L("The officer's menu has no matching supply and provisioning entry.")); return; }
                choices[0].Select();
                Enter(Step.Board, L("Waiting for today's delivery list"));
                return;
            }
        }
        if (step != Step.Board) return;
        var board = Interact.Ready(BoardWindow);
        if (boardId != 0 && (board == null || board->Id != boardId))
        { Fail(L("The officer's delivery list changed during the visit.")); return; }
        if (board != null && !OtherWindow()) InspectBoard(board, CompanyMissions.Read());
    }

    public void Leave()
    {
        if (step is Step.Closed or Step.Limit or Step.Leave) return;
        if (actor == 0) { Cancel(); step = Step.Closed; return; }
        dismissal.Reset();
        closedMenu = false;
        quietSince = default;
        Enter(Step.Leave, L("Leaving the personnel officer"));
    }

    public void TickLeave()
    {
        if (step != Step.Leave || !CanTick() || Scene.Busy) return;
        var hasWindow = OtherWindow() || Interact.IsOpen(BoardWindow);
        if (hasWindow)
        {
            quietSince = default;
            if (!WithOfficer() || !DismissOwned()) Fail(L("Close the open window to finish leaving the personnel officer."));
            return;
        }
        if (Services.Condition[ConditionFlag.OccupiedInQuestEvent]) { quietSince = default; return; }
        if (quietSince == default) quietSince = DateTime.UtcNow;
        if (DateTime.UtcNow - quietSince < TimeSpan.FromMilliseconds(450)) return;
        CompanyMissions.Read();
        ReleaseHold();
        actor = 0;
        boardId = 0;
        if (cap) review.Confirm(this); // The officer's loss warning was declined.
        Enter(cap ? Step.Limit : Step.Closed, cap ? L("Spend some company seals, then resume.") : L("Left the personnel officer"));
    }

    // Stop may be called while another worker is travelling or a stranger's prompt is open.
    public void Cancel()
    {
        StopMoving();
        if (actor != 0 && WithOfficer() && !Scene.Busy) DismissOwned();
        ReleaseHold();
        actor = 0;
        boardId = 0;
        dismissal.Reset();
        request = null;
        cap = false;
        Failure = null;
        step = Step.Idle;
    }

    private bool DismissOwned()
    {
        if (Interact.IsOpen("SelectYesno"))
        {
            var question = Interact.Ready("SelectYesno");
            return question == null || cap && DismissQuestion(question);
        }
        if (Interact.IsOpen("ContextIconMenu"))
        {
            var picker = Interact.Ready("ContextIconMenu");
            if (picker == null) return true;
            var parent = Interact.Ready("Request");
            if (parent == null || !handOver.Owns(parent->Id) || !handOver.OwnsMenu(picker->ParentId, picker->BlockedParentId, picker->HostId)
                || RequestMatches(parent) != true) return false;
            if (Dismiss(picker)) Interact.Close("ContextIconMenu");
            return true;
        }
        if (Interact.IsOpen("Request"))
        {
            var trade = Interact.Ready("Request");
            if (trade == null) return true;
            if (!handOver.Owns(trade->Id) || RequestMatches(trade) != true) return false;
            var cancel = ((AddonRequest*)trade)->CancelButton;
            if (Interact.ButtonReady(cancel) && Dismiss(trade)) cancel->ClickAddonButton(trade);
            return true;
        }
        if (Interact.IsOpen(RewardWindow))
        {
            var reward = Interact.Ready(RewardWindow);
            if (reward == null) return true;
            if (!RewardMatches(reward)) return false;
            var cancel = ((AddonGrandCompanySupplyReward*)reward)->CancelButton;
            if (Interact.ButtonReady(cancel) && Dismiss(reward)) cancel->ClickAddonButton(reward);
            return true;
        }
        if (Interact.IsOpen("SelectString") || Interact.IsOpen("SelectIconString"))
        {
            var dialog = Interact.Ready("SelectIconString");
            if (dialog == null) dialog = Interact.Ready("SelectString");
            if (dialog == null) return true;
            if (Interact.Menu() is not { } menu || !menu.Any(e => SameMenuText(e.Text))) return false;
            if (Dismiss(dialog))
            {
                closedMenu = true;
                Callback.Fire(dialog, true, -1);
            }
            return true;
        }
        if (Interact.IsOpen("Talk")) return closedMenu && Interact.SkipTalk();
        if (Interact.IsOpen(BoardWindow))
        {
            var board = Interact.Ready(BoardWindow);
            if (board == null) return true;
            if (boardId == 0 || board->Id != boardId) return false;
            if (Dismiss(board)) Callback.Fire(board, true, -1);
            return true;
        }
        return false;
    }

    private bool Dismiss(AtkUnitBase* addon)
    {
        if (!dismissal.Next(addon->Id, DateTime.UtcNow)) return false;
        Delay();
        return true;
    }

    private bool CurrentCompany() => company != 0 && CompanyMissions.CurrentCompany == company;
    private IGameObject? FindOfficer() => Services.ClientState.TerritoryType == territory ? Interact.Nearest(ObjectKind.EventNpc, id => id == npcId) : null;
    private bool WithOfficer()
    {
        if (actor == 0 || !CurrentCompany() || Services.ClientState.TerritoryType != territory
            || Services.Objects.SearchById(actor) is not { } npc || npc.BaseId != npcId || Interact.Distance(npc) > 8f) return false;
        var events = EventFramework.Instance();
        return CompanyMissionBoard.WithOfficer(actor, Services.Targets.Target?.GameObjectId ?? 0,
            events == null ? 0 : events->SceneGameObjectId.Id);
    }

    private static bool OtherWindow() => Interact.IsOpen("SelectString") || Interact.IsOpen("SelectIconString")
        || Interact.IsOpen("Talk") || Interact.IsOpen("Request") || Interact.IsOpen("ContextIconMenu")
        || Interact.IsOpen("SelectYesno") || Interact.IsOpen(RewardWindow);
    /// <summary>Which of the officer's windows are open, for the debug log.</summary>
    private static string OpenWindows()
        => string.Join(", ", new[] { "SelectYesno", "ContextIconMenu", "Request", RewardWindow, "SelectString", "SelectIconString", "Talk", BoardWindow }
            .Where(Interact.IsOpen).Select(w => Interact.Ready(w) != null ? w : w + " (not ready)"));
    private bool SameMenuText(string text) => menuText.Length > 0 && text.Trim().Replace("\u00ad", "") == menuText.Replace("\u00ad", "");
    public CompanyDay? ReadBoard()
    {
        var board = Interact.Ready(BoardWindow);
        return board != null && board->Id == boardId && WithOfficer() ? CompanyMissions.Read() : null;
    }

    private void InspectBoard(AtkUnitBase* board, CompanyDay? rows)
    {
        switch (CompanyMissionBoard.Inspect(WithOfficer(), boardId, board->Id, company, rows))
        {
            case OfficerBoard.Foreign:
                Fail(L("The open delivery list belongs to a different conversation."));
                return;
            case OfficerBoard.Waiting:
                boardId = board->Id;
                if (step != Step.Board) Enter(Step.Board, L("Waiting for today's delivery list"));
                return;
            case OfficerBoard.Ready:
                boardId = board->Id;
                Enter(Step.Ready, L("Reading today's delivery list"));
                return;
        }
    }

    private void Enter(Step next, string status, int seconds = 15)
    {
        step = next;
        Status = status;
        deadline = DateTime.UtcNow.AddSeconds(seconds);
        nextAction = default;
        fillWait = "not looked yet";
    }

    private bool CanTick()
    {
        if (DateTime.UtcNow < deadline) return DateTime.UtcNow >= nextAction;
        if (step is Step.Request or Step.Options or Step.Filled)
            DebugLog.Write("gc-supply", $"[!] filling the request timed out: {fillWait}, scene busy {Scene.Busy}, windows [{OpenWindows()}]");
        if (step == Step.Verify) DebugLog.Write("gc-supply", $"[!] hand-in confirmation timed out: {verifyWait}");
        if (step == Step.Leave) DebugLog.Write("gc-supply", $"[!] leaving timed out: scene busy {Scene.Busy}, in the talk {Services.Condition[ConditionFlag.OccupiedInQuestEvent]}, windows [{OpenWindows()}]");
        Fail(L($"Timed out. {Status}."));
        return false;
    }
    private void Delay() => nextAction = DateTime.UtcNow.AddMilliseconds(350);
    private void Fail(string reason)
    {
        StopMoving();
        if (holding && actor != 0 && WithOfficer() && !Scene.Busy) DismissOwned();
        ReleaseHold();
        Failure = Status = reason;
        step = Step.Failed;
    }
    /// <summary>Only the visit's own movement: its trip, or a refused talk's step nearer to the officer.</summary>
    private void StopMoving()
    {
        if (step == Step.Travel) travel.Cancel();
        if (step == Step.Talk) Interact.StopApproach();
    }
    private void ReleaseHold()
    {
        if (holding) OtherPlugins.HoldForHandIn(false);
        holding = false;
    }
}
