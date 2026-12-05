using System;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Run;

/// <summary>Between stellar missions, take the live mech directive before a single artifact search.</summary>
internal sealed class CosmicSideActivities(CoreContext core)
{
    private readonly ArtifactRun artifacts = new(core);
    private readonly MechRun mech = new(core);
    private bool workingMech;
    private CosmicSideSchedule schedule = new();
    private ulong character;
    private Planet planet;
    private DateTime poll;
    public bool Done => workingMech ? mech.Done : artifacts.Done;
    public string Status => workingMech ? mech.Status : artifacts.Status;
    public string? Failure => workingMech ? mech.Failure : artifacts.Failure;

    public bool TryStart(bool mechOps, bool applyAsPilot, bool artifactSearch)
    {
        if (!Done || DateTime.UtcNow < poll || !Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn ||
            !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer is not { IsDead: false } || GameState.CurrentJob is < 8 or > 18 ||
            Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.InDutyQueue] ||
            !Game.Cosmic.MissionReadable || Game.Cosmic.ActiveMission != 0 || Game.Cosmic.CurrentPlanet is not { } p) return false;
        poll = DateTime.UtcNow.AddSeconds(1);
        if (mechOps)
        {
            var op = MechOperation.Read();
            if (schedule.CanWork(op) && CosmicSideRules.Mech(op, GameState.ServerTime(), applyAsPilot, false) != MechWork.None &&
                mech.TryStart(p, op, applyAsPilot))
            {
                workingMech = true;
                character = Services.PlayerState.ContentId;
                planet = p;
                return true;
            }
        }
        if (!artifactSearch || !schedule.CanSearch || !artifacts.TryStart(p)) return false;
        workingMech = false;
        character = Services.PlayerState.ContentId;
        planet = p;
        return true;
    }

    public void Tick()
    {
        if (workingMech)
        {
            mech.Tick();
            if (mech.Done) schedule.FinishedMech(mech.Event);
        }
        else
        {
            artifacts.Tick();
            if (artifacts.Done) schedule.Searched();
        }
    }
    public void ReportedMission() => schedule.ReportedMission();

    public bool WaitingForExit => workingMech && mech.Done && schedule.WaitingForExit(MechOperation.Read(), GameState.ServerTime(), mech.OwnsOperation);

    public bool RecoveryUnreadable => StellarPlayer.Unavailable(character, planet.Territory(), waitForRevival: false);
    public string? RecoveryProblem()
    {
        if (StellarPlayer.LoggedOut || !Services.PlayerState.IsLoaded || Services.PlayerState.ContentId != character ||
            Game.Cosmic.CurrentPlanet != planet || Services.Objects.LocalPlayer is not { IsDead: false } ||
            Services.Condition[ConditionFlag.InDutyQueue] || Services.Condition[ConditionFlag.BetweenAreas] ||
            Services.Condition[ConditionFlag.BetweenAreas51])
            return L("The character, planet or duty changed during the side activity.");
        if (Game.Cosmic.ActiveMission != 0) return L("A stellar mission started during the side activity.");
        if (Failure != null && (ArtifactSearch.Dialogue || ArtifactSearch.AppraisalOpen || Interact.IsOpen("ShopExchangeItemDialog") ||
            Interact.IsOpen("ShopExchangeCurrencyDialog"))) return "Check the open game window before continuing.";
        return null;
    }

    public void Stop() { mech.Stop(); artifacts.Stop(); }
    public void ResetSession() { Stop(); schedule = new(); poll = default; workingMech = false; }
}
