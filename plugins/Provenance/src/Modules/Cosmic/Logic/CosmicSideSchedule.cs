namespace Provenance.Modules.Cosmic.Logic;

/// <summary>Remembers the last directive and gives artifact searches one turn between reported stellar missions.</summary>
internal sealed class CosmicSideSchedule
{
    private (uint Id, long Ends) finishedMech;
    public bool CanSearch { get; private set; } = true;
    public void Searched() => CanSearch = false;
    public void ReportedMission() => CanSearch = true;

    public bool CanWork(MechEvent op) => op.Id != 0 && (op.Id, op.Ends) != finishedMech;
    public void FinishedMech((uint Id, long Ends) op) => finishedMech = op;

    public bool WaitingForExit(MechEvent op, long now, bool personalReceipt = false) => op.Id != 0 &&
        (op.Id, op.Ends) == finishedMech && op.Ends > now && (op.Joined || op.Submitted || op.Accepted || personalReceipt);
}
