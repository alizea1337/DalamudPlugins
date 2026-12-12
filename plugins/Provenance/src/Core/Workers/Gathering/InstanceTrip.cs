using System;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Logic.Gathering;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers.Gathering;

internal sealed unsafe class InstanceTrip(CoreContext core)
{
    private enum Stage { Idle, Offered, Travel, Click, Menu, Instances, Changing }
    private readonly Travel travel = new() { AllowInZoneTeleport = false, GiveUpOnMapAnswer = true };
    private Stage stage;
    private uint zone, crystal;
    private int original, destination;
    private ulong character, actor;
    private DateTime until, nextClick;

    public bool Departed { get; private set; }
    public bool Busy => stage != Stage.Idle;
    public string Status { get; private set; } = "";
    public string? Failure { get; private set; }
    private static bool UnsafeToTravel => Services.Condition[ConditionFlag.InCombat] || Services.Condition[ConditionFlag.BoundByDuty]
        || Services.Condition[ConditionFlag.BoundByDuty56] || Services.Condition[ConditionFlag.BoundByDuty95];
    private static int Instance => UIState.Instance() is var ui && ui != null ? (int)ui->PublicInstance.InstanceId : 0;

    public bool Offer(Vector3 at)
    {
        var threshold = core.Config.Run.CrowdedSpotPlayers;
        if (threshold <= 0 || !Services.PlayerState.IsLoaded || Instance == 0) return false;
        var me = Services.Objects.LocalPlayer;
        if (me == null || UnsafeToTravel) return false;
        var nearby = Services.Objects.Count(o => o.ObjectKind == ObjectKind.Pc && o.GameObjectId != me.GameObjectId
            && Vector3.DistanceSquared(at, o.Position) <= 20 * 20);
        zone = Services.ClientState.TerritoryType;
        original = Instance;
        if (!core.InstanceOffers.Offer(zone, original, nearby, threshold, DateTime.UtcNow)) return false;
        if (Teleporter.NearestTo(zone, at) is not { } stop || !Teleporter.IsMainAetheryte(stop.AetheryteId)
            || Teleporter.Position(stop.AetheryteId) == null) return false;
        crystal = stop.AetheryteId;
        character = Services.PlayerState.ContentId;
        stage = Stage.Offered;
        until = DateTime.UtcNow.AddSeconds(15);
        Failure = null;
        Departed = false;
        Status = L($"{nearby} players near this node. Use /prov instance within 15 seconds to travel to the aetheryte and try another instance, or wait to keep gathering here.");
        Services.Chat.Print("[Provenance] " + Status);
        core.OfferedInstanceTrip = this;
        return true;
    }

    public void Accept()
    {
        if (stage != Stage.Offered || DateTime.UtcNow >= until || !SameCharacterAndZone()
            || Instance != original || core.Config.Run.CrowdedSpotPlayers <= 0 || UnsafeToTravel
            || Teleporter.Position(crystal) is not { } at) return;
        if (!core.Activities.AnyWorking || Services.Condition[ConditionFlag.Gathering] || Interact.Menu() != null || Interact.IsOpen("SelectYesno")) return;
        core.OfferedInstanceTrip = null;
        Departed = true;
        stage = Stage.Travel;
        until = DateTime.UtcNow.AddMinutes(2);
        travel.GoTo(L("the aetheryte"), zone, new Vector2(at.X, at.Z), 7, () => Interact.Nearest(ObjectKind.Aetheryte, id => id == crystal)?.Position,
            height: at.Y, useAethernet: false, useSavedLanding: false);
    }

    private bool SameCharacterAndZone() => Services.PlayerState.IsLoaded && Services.PlayerState.ContentId == character
        && Services.ClientState.TerritoryType == zone;

    public void Tick()
    {
        var now = DateTime.UtcNow;
        if (!SameCharacterAndZone() || UnsafeToTravel)
        { Fail(); return; }
        if (stage == Stage.Changing && Instance == destination) { Cancel(); return; }
        if (Instance != original || core.Config.Run.CrowdedSpotPlayers <= 0 || now >= until)
        {
            if (stage == Stage.Offered) Cancel(); else Fail();
            return;
        }
        if (stage == Stage.Offered) return;
        if (stage == Stage.Travel)
        {
            travel.Tick();
            Status = travel.Status;
            if (travel.Current == Travel.State.Failed) { Fail(); return; }
            if (travel.Current == Travel.State.Arrived) { stage = Stage.Click; until = now.AddSeconds(12); }
            return;
        }
        if (stage == Stage.Changing || Scene.Busy || now < nextClick) return;
        if (stage == Stage.Click)
        {
            if (Interact.Menu() != null || Interact.IsOpen("SelectYesno")) { Fail(); return; }
            var obj = Interact.Nearest(ObjectKind.Aetheryte, id => id == crystal);
            if (obj == null) { Fail(); return; }
            actor = obj.GameObjectId;
            var sent = Interact.TryStart(obj);
            if (sent == true) stage = Stage.Menu;
            nextClick = now.AddSeconds(1);
            return;
        }
        if (Services.Targets.Target?.GameObjectId != actor) { Fail(); return; }
        var addon = Interact.Ready("SelectString");
        if (addon == null) return;
        var menu = new AddonMaster.SelectString((nint)addon);
        var entries = menu.Entries;
        var list = menu.ListComponent;
        if (list == null || list->GetItemCount() != entries.Length) return;
        if (stage == Stage.Menu)
        {
            var labels = Services.Data.Excel.GetSheet<RawRow>(Dalamud.Utility.ClientLanguageExtensions.ToLumina(Services.Data.Language),
                "transport/Aetheryte");
            string? Option(uint row) => labels?.GetRowOrDefault(row)?.ReadStringColumn(1).ExtractText().Trim();
            var label = Option(16);
            var matches = entries.Where(e => !list->GetItemDisabledState(e.Index) && e.Text.Trim() == label).ToArray();
            if (matches.Length != 1)
            {
                if (entries.Any(e => e.Text.Trim() == Option(5)))
                {
                    Interact.Close("SelectString");
                    Cancel();
                }
                else Fail();
                return;
            }
            matches[0].Select();
            stage = Stage.Instances;
            nextClick = now.AddMilliseconds(500);
            return;
        }
        var prompt = Services.Data.GetExcelSheet<Addon>().GetRowOrDefault(2090)?.Text.ExtractText().Trim();
        if (string.IsNullOrEmpty(prompt) || menu.Text.Trim() != prompt) return;
        if (CrowdChoice.Destination(entries.Select(e => list->GetItemDisabledState(e.Index) ? "" : e.Text).ToArray(), original) is not { } picked)
        {
            Interact.Close("SelectString");
            Cancel();
            return;
        }
        destination = picked.Instance;
        entries[picked.Index].Select();
        stage = Stage.Changing;
        Status = L("Waiting for the area instance to change");
        until = now.AddSeconds(30);
    }

    private void Fail()
    {
        Failure = L("The instance change could not be confirmed. Close any open menu before resuming.");
        Cancel();
    }

    public void Cancel()
    {
        if (ReferenceEquals(core.OfferedInstanceTrip, this)) core.OfferedInstanceTrip = null;
        if (stage == Stage.Travel) travel.Cancel();
        if (actor != 0) Interact.StopApproach(actor);
        actor = 0;
        stage = Stage.Idle;
    }
}
