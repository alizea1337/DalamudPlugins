using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Provenance.Core.Game;
using Provenance.Modules.Tribes.Data;
using Provenance.Modules.Tribes.Game;
using Provenance.Modules.Tribes.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.Run;

internal sealed partial class TribeRun
{
    private RankReading? rankBefore;
    private TribeQuest? reported;
    private RankCheckpoint? rankCheck;
    private string? rankPrompt;
    private TribeRankQuest? rankDestination;
    private RankTrip? rankTrip;

    private static RankReading Standing(TribeData data, Tribe tribe)
    {
        var (rank, _, value) = Game.Tribes.Reputation(tribe.Id);
        return new(Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0, Game.Tribes.DayNumber,
            rank, value, Game.Tribes.Needed(data, tribe.Id, rank), tribe.MaxRank);
    }

    private void WatchReport(TribeQuest daily)
    {
        if (Catalog?.Tribes() is not { } data || data.Tribe(daily.TribeId) is not { } tribe) return;
        var before = Standing(data, tribe);
        var another = batch!.Quests.Any(q => q.State == BatchState.AtReport && q.Quest != daily.RowId
            && batchQuests[q.Quest].Quest.TribeId == tribe.Id);
        if (!before.Watch(Settings.PauseForRankQuest, plan.Goal, daily.Reputation, another)) return;
        reported = daily;
        rankBefore = before;
    }

    // Only the confirmed Done transition arms this check. Never resubmit the report to provoke an update.
    private bool CheckRank(DateTime now)
    {
        if (reported == null || Catalog?.Tribes() is not { } data || data.Tribe(reported.TribeId) is not { } tribe)
        {
            Finish(L("The society data changed. Start again to check the journal."), true);
            return true;
        }
        var live = Standing(data, tribe);
        switch (rankCheck!.Read(live, QuestSteps.Accepted(reported.RowId), now))
        {
            case RankAction.Wait: Wait(0.25); return true;
            case RankAction.Restart: RestartDay(); return true;
            case RankAction.Continue: rankCheck = null; return false;
            case RankAction.Review:
                rankPrompt = L("Check your journal and reputation bar. If you resume while the last daily is still in your journal, the run will stop.");
                break;
            default:
                rankPrompt = L($"{tribe.Name} reputation is full. Complete the rank quest first, or resume now for the other rewards.");
                if (tribe.RankQuest(live.Rank) is { } next)
                {
                    if (next.OneOfFirst.Count > 0 && !next.OneOfFirst.Any(q => Game.Tribes.QuestDone(q.QuestId)))
                    {
                        var names = string.Join(", ", next.OneOfFirst.Select(q => q.Name));
                        rankPrompt += " " + L($"Complete one of these quests first: {names}.");
                    }
                    else
                    {
                        rankPrompt += " " + L($"{next.Name} starts with {next.NpcName} in {next.Place}.");
                        if (next.Npc != 0 && next.Territory != 0 && !QuestSteps.Accepted(next.QuestId)
                            && !Game.Tribes.QuestDone(next.QuestId)) rankDestination = next;
                    }
                }
                break;
        }
        AwaitUser(rankPrompt);
        return true;
    }

    private void RestartDay() => Finish(L("The day or character changed. Start again to check the journal."), true);

    private bool CanResumeReports()
    {
        if (!Game.Tribes.Ready || QuestSteps.Loading || !Services.PlayerState.IsLoaded || Scene.Busy)
        {
            Status = L("Wait for the game to finish loading or the scene to end, then try again.");
            Log(Status, false);
            return false;
        }
        if (rankCheck?.Before.SameDay(Services.PlayerState.ContentId, Game.Tribes.DayNumber) != true)
        {
            RestartDay();
            return false;
        }
        if (reported != null && QuestSteps.Accepted(reported.RowId))
        {
            Finish(L("The last daily is still in the journal. Check it before starting again."), true);
            return false;
        }
        return true;
    }

    public bool CanTravelForRank => Active && Paused && rankDestination != null && rankTrip == null;

    // Both buttons can queue work from the draw thread. Ignore a click if the checkpoint has changed.
    private async Task RunRankAction(Action action)
    {
        var pending = rankCheck;
        try
        {
            await Services.Framework.RunOnFrameworkThread(() =>
            {
                if (ReferenceEquals(pending, rankCheck) && rankPrompt != null) action();
            }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "Could not handle the rank quest prompt");
        }
    }

    public void TravelForRank() => _ = RunRankAction(() =>
    {
        if (!CanTravelForRank || !CanResumeReports()) return;
        rankTrip = new RankTrip(DateTime.UtcNow);
        Paused = false;
        Waiting = null;
    });

    private bool StartRankTrip()
    {
        if (rankDestination is not { } next || reported == null) return false;
        var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Quest>().GetRowOrDefault(next.QuestId);
        if (row?.IssuerLocation.ValueNullable is not { } at || at.Territory.RowId != next.Territory
            || row.Value.IssuerStart.RowId != next.Npc || QuestSteps.Accepted(next.QuestId) || Game.Tribes.QuestDone(next.QuestId)
            || Game.Tribes.Reputation(reported.TribeId).Rank != next.Rank)
            return false;
        if (at.X == 0 && at.Y == 0 && at.Z == 0) return false;
        travel.OnFoot = travel.NoFly = travel.KeepMount = false;
        travel.GoTo(next.NpcName, next.Territory, new Vector3(at.X, at.Y, at.Z), StepRules.TalkWithin, null,
            knownHeight: true, giver: next.Npc);
        return true;
    }

    private void TickRankTrip()
    {
        if (Services.PlayerState.IsLoaded && rankCheck?.Before.SameDay(Services.PlayerState.ContentId, Game.Tribes.DayNumber) != true)
        { RestartDay(); return; }
        var ready = Services.PlayerState.IsLoaded && Game.Tribes.Ready && !QuestSteps.Loading && !Scene.Busy;
        var action = rankTrip!.Next(DateTime.UtcNow, travel.Current == QuestTravel.State.Idle, ready);
        switch (action)
        {
            case RankTravel.Wait: return;
            case RankTravel.Start:
                if (StartRankTrip()) return;
                break;
            case RankTravel.Tick:
                travel.Tick();
                Status = travel.Status;
                if (!travel.Done) return;
                break;
        }
        rankTrip = null;
        rankDestination = null;
        if (action == RankTravel.Expired)
            Log(L("The trip to the rank quest timed out. Travel there yourself or resume."), false);
        else if (travel.Current != QuestTravel.State.Arrived)
            Log(L("Could not reach the rank quest. Travel there yourself or resume."), true);
        AwaitUser(rankPrompt!);
    }
}
