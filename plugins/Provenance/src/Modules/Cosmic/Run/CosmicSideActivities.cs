using System;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic.Run;

/// <summary>Between stellar missions, take the live mech directive before a single artifact search.</summary>
internal sealed class CosmicSideActivities(CoreContext core)
{
    private readonly ArtifactRun artifacts = new(core);
    private readonly MechRun mech = new(core);
    private bool workingMech;
    private (uint Id, long Ends) finishedOp;
    private DateTime poll;
    public bool Done => workingMech ? mech.Done : artifacts.Done;
    public string Status => workingMech ? mech.Status : artifacts.Status;
    public string? Failure => workingMech ? mech.Failure : artifacts.Failure;

    public bool TryStart(bool mechOps, bool applyAsPilot, bool artifactSearch)
    {
        if (!Done || DateTime.UtcNow < poll || !Services.Framework.IsInFrameworkUpdateThread || !Services.ClientState.IsLoggedIn ||
            !Services.PlayerState.IsLoaded || Services.Objects.LocalPlayer is not { IsDead: false } || GameState.CurrentJob is < 8 or > 18 ||
            Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.InDutyQueue] ||
            Game.Cosmic.ActiveMission != 0 || Game.Cosmic.CurrentPlanet is not { } p) return false;
        poll = DateTime.UtcNow.AddSeconds(1);
        if (mechOps)
        {
            var op = MechOperation.Read();
            if ((op.Id, op.Ends) != finishedOp && CosmicSideRules.Mech(op, GameState.ServerTime(), applyAsPilot, false) != MechWork.None &&
                mech.TryStart(p, op, applyAsPilot))
            {
                workingMech = true;
                return true;
            }
        }
        if (!artifactSearch || !artifacts.TryStart(p)) return false;
        workingMech = false;
        return true;
    }

    public void Tick()
    {
        if (!workingMech) { artifacts.Tick(); return; }
        mech.Tick();
        if (mech.Done) finishedOp = mech.Event;
    }
    public void Stop() { mech.Stop(); artifacts.Stop(); }
    public void ResetSession() { Stop(); finishedOp = default; poll = default; workingMech = false; }
}
