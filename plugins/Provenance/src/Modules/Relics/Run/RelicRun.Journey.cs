using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Modules.Relics.Data;
using Provenance.Modules.Relics.Game;
using Provenance.Modules.Relics.Logic;
using Phase = Provenance.Modules.Relics.Logic.RelicPhase;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Run;

internal sealed partial class RelicRun
{
    private RelicSettings Settings => core.Config.Relics;
    private RelicJourney Journey => run.Journey!;
    public RelicSeries Series => State?.Series ?? Settings.Series;
    private RelicCatalogue? Selected => core.Plans.Catalog?.FindPart<RelicCatalogues>()?.For(Series);
    private RelicGilLimits GilLimit => new(Settings.MaxGilPerRun, core.Config.Security.MaxGilPerRun, core.Config.Buying.VendorMaxPrice);
    private readonly Dictionary<RelicSeries, RelicStorage> storage = new();

    private RelicSnapshot? Read(RelicCatalogue data, IReadOnlyList<uint> jobs, out RelicStock stock,
        RelicRunState? saved, bool preview = false)
    {
        if (!storage.TryGetValue(data.Track.Series, out var seen)) storage[data.Track.Series] = seen = new();
        return RelicReader.Read(data, jobs, core.Reservations.Current, seen, out stock, saved, CanProduce,
            preview ? CheckProduction : null, Settings.AllowExchange ? Settings.MaxScripsPerRun : 0,
            Settings.AllowExchange ? GilLimit : default, Settings.Earned(data.Track.Series).GetValueOrDefault(Character),
            RetainerCache.Counted(core.Config, Character), Settings.AllowLucisBuyBack, Settings.MaxSealsPerRun);
    }

    // Build the longer forecast only on request, never every frame while the page is open.
    private RelicRoute? Forecast(uint job, RelicCatalogue data, out RelicSnapshot? snapshot, out RelicStock stock)
    {
        snapshot = Progress(data, out stock);
        if (snapshot?.Reading is not { InventoryLoaded: true } reading || snapshot.FirstReady != job || job == 0) return null;
        var classes = snapshot.Classes;
        var lines = data.CurrentLines(classes.Keys).ToList();
        // Keep the existing round-robin Start when the player still wants one stage.
        if (Settings.StagesPerRun == 1) lines = lines.OrderByDescending(line => line.ClassJob == job).ToList();
        var route = RelicRoute.Plan(lines, data.Coffer, reading, stock, Settings.StagesPerRun, CanProduce,
            (id, status, gil, used) => CheckProduction(status with { ClassProblem = classes[id].ClassProblem }, gil, used),
            0, Settings.MaxScripsPerRun, GilLimit);
        return route.Stages.FirstOrDefault()?.Job == job ? route : null;
    }

    private string Reason(RelicStatus status, RelicCatalogue data)
    {
        if (status.Complete) return L("All stages complete.");
        if (status.StoredTool is { } stored) return stored.Instruction(ItemName(stored.Item));
        if (status.QuestBlocker is RelicReason.StoryQuest story)
        {
            var (name, giver) = data.Quests[story.Quest];
            return story.Instruction(name, giver);
        }
        if (status.QuestBlocker is RelicReason.StageQuest other)
        {
            var (name, giver) = data.Quests[other.Quest];
            return other.Instruction(name, giver, JobNames.Of);
        }
        if (status.Missing.OfType<RelicReason.PreviousTool>().FirstOrDefault() is { } previous)
            return L($"You need {core.Plans.Catalog!.ItemName(previous.Item)} for this upgrade.");
        return status.ClassProblem ?? status.BaseProblem ?? status.Plan?.Problem ?? status.ProductionProblems.FirstOrDefault()
            ?? L("Check the missing items and quests above.");
    }

    private void Done(bool manualUpdate = false)
    {
        if (manualUpdate && run.Pending?.Decision == RelicDecision.UpdateGearset) run.Pending = null;
        var restore = run.Gearset >= 0 && run.NeedsRestore(GameState.CurrentGearset, RelicWindows.GearsetTool(run.Gearset, run.Job));
        if (stage.Previous != 0 && (manualUpdate || run.Gearset >= 0 && run.ManualGearsetUpdate))
        {
            Journey.Notes[run.Job] = RelicExchange.ManualUpdate(JobNames.Of(run.Job));
            run.ManualGearsetUpdate = true;
        }
        if (restore)
        {
            Enter(Phase.RestoreSet, L("Restoring the chosen gearset…"), RelicGuard.GearsetWait);
            core.Config.Save();
            return;
        }
        if (!Settings.Earned(run.Series).TryGetValue(Character, out var completed))
            Settings.Earned(run.Series)[Character] = completed = new();
        Journey.Record(run.Job, stage, completed);
        Settings.Last(run.Series)[Character] = run.Job;
        if (!RelicJourney.CanSkipClass(Settings.StagesPerRun))
        {
            CompleteRun(Journey.Notes.TryGetValue(run.Job, out var note)
                ? L($"Stage {stage.Number} complete.") + " " + note
                : L($"Stage {stage.Number} complete. Your new tool is equipped."));
            return;
        }
        BetweenStages();
    }

    public void SkipClass(RelicStatus shown)
    {
        if (!Active || Who != Character || !ReferenceEquals(PurchaseReview, shown)) return;
        purchaseReview = null;
        EndClass(L("You chose to skip this class."));
    }

    private void EndClass(string reason)
    {
        DebugLog.Write(Name, $"class {run.Job} ends in {phase}: {reason}");
        // A pending operation, unknown window or unverified hand-in is a run stop, never a class switch.
        if (!RelicJourney.CanSkipClass(Settings.StagesPerRun) || run.Pending != null || run.PendingVendor != null
            || GameState.Occupied || Scene.Busy || RelicWindows.Unexpected() != null)
        {
            Stop(reason);
            return;
        }
        Journey.FinishClass(reason);
        BetweenStages();
    }

    private void BetweenStages()
    {
        purchaseReview = null;
        run.BetweenStages = true;
        run.Items.Clear();
        core.Reservations.Release(Name);
        Enter(Phase.NextStage, L("Checking the next relic stage…"), 10000);
        core.Config.Save();
    }

    private void NextStage()
    {
        if (GameState.Occupied || GameState.InCraftingStance || RelicWindows.GearsetUiOpen()) return;
        if (run.Pending != null) { Stop(); return; }
        // A material worker may have switched classes or equipped the relic in place of the usual main hand.
        if (!run.Delivered && run.Gearset >= 0 && (GameState.CurrentJob != run.Job || GameState.CurrentGearset != run.Gearset
            || !GameState.Wearing(run.GearsetTool % 1_000_000)))
        {
            if (!run.MayRestore(RelicWindows.GearsetTool(run.Gearset, run.Job)))
            {
                Stop(L("The gearset changed. Check it before continuing."));
                return;
            }
            if (guard.CanPress("restore", Environment.TickCount64) && GameState.EquipGearset(run.Gearset)) Fired("restore");
            return;
        }
        // Verify the journal has closed before letting a different class use the same repeatable quest.
        if (run.Delivered && stage.Quest != 0 && Core.Game.Quests.QuestSteps.Accepted(stage.Quest)) return;
        var remaining = Journey.Jobs.Where(job => !Journey.Reasons.ContainsKey(job)).ToArray();
        if (remaining.Length == 0) { CompleteRun(); return; }
        var snapshot = Read(catalogue, remaining, out var stock, run, preview: true);
        if (snapshot == null || !stock.Loaded) return;
        if (remaining.Any(job => !snapshot.Classes.ContainsKey(job))) { Stop(); return; }
        var job = Journey.SelectNext(snapshot, Settings.StagesPerRun, s => Reason(s, catalogue),
            s => OtherPlugins.StartBlocker(s.ProductionWork, lookFirst: true));
        if (job == 0) { CompleteRun(); return; }
        var status = snapshot.Classes[job];
        var next = Journey.BeginStage(status, stock, run);
        core.Config.RelicRuns[Character] = next;
        Begin(catalogue, status.Next!.Stage, next, false);
    }

    private void CompleteRun(string? result = null)
    {
        var summary = result ?? Journey.Summary(JobNames.Of) + "\n" + L($"Spent this run: {run.GilSpent:N0} gil and {run.ScripSpent:N0} Purple Scrips.");
        if (run.SealsSpent > 0) summary += "\n" + L($"Company seals spent this run: {run.SealsSpent:N0}.");
        Active = false;
        OtherPlugins.HoldForHandIn(false);
        Forget();
        Status = summary;
        log.Add(summary);
        DebugLog.Write(Name, $"run complete: {summary.Replace('\n', ' ')}");
    }
}
