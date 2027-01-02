using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Run;

internal sealed class LogbookRun(CoreContext core, IReadOnlyDictionary<LogKind, ILogDiscipline> disciplines) : IActivity
{
    private LogSession? session;
    /// <summary>What the runs made and haven't sold yet; it outlives a stop.</summary>
    private readonly LogbookOutputs outputs = new();
    private LogbookSales? sales;
    private ulong character;
    private DateTimeOffset started, loadingBy;

    public const string Key = "logbook";
    public string Name => Key;
    public string BusyMessage => L("The Logbook expedition is running.");
    public LogKind Kind { get; private set; }
    public GatheringLogJobs GatheringJobs { get; private set; }
    public bool Active => session?.Active == true;
    public bool Paused => session?.Paused == true;
    public bool Pausing => session?.Pausing == true;
    public bool Working => Active && !Paused;
    public bool Problem => session?.Problem == true;
    public int Added => session?.Added ?? 0;
    public string Status => session?.Status ?? "";
    /// <summary>The entry being worked on now, if any.</summary>
    public LogEntry? Current => session?.Current;
    /// <summary>The crafting-log entries the run is working on together now (empty between batches).</summary>
    public IReadOnlyList<LogEntry> Planned => session?.Batch ?? [];
    /// <summary>What the run works on after <see cref="Current"/>, in its order (crafting log only; empty when the order isn't known yet).</summary>
    public IReadOnlyList<LogEntry> Upcoming => session?.Upcoming ?? [];
    public string? StatusLine => Active ? $"{KindName(Kind)} · {Status}" : null;
    /// <summary>The Fishing log fishes (AutoHook is paused for it), and so does the Crafting log while it catches a fish it needs.</summary>
    public RunWork Work => !Active ? RunWork.None : Kind == LogKind.Crafting && core.RecipeProduction.FishingNow ? RunWork.Fishing : WorkOf(Kind);
    private static RunWork WorkOf(LogKind kind) => kind == LogKind.Fishing ? RunWork.Fishing : RunWork.None;

    private static string KindName(LogKind kind) => kind switch { LogKind.Crafting => L("Crafting"), LogKind.Gathering => L("Gathering"), LogKind.Hunting => L("Hunting"), _ => L("Fishing") };

    public string? Start(LogKind kind)
    {
        if (Active) return BusyMessage;
        if (core.Activities.Blocker(this, usesJournal: kind is LogKind.Fishing or LogKind.Crafting) is { } busy) return busy;
        if (OtherPlugins.StartBlocker(WorkOf(kind), lookFirst: true) is { } conflict) return conflict;
        if (core.PlaceTest.Running) return L("Finish the trip on the Places page first.");
        if (!LogbookCharacter.Ready || Services.Objects.LocalPlayer is not { } player) return L("Wait for your character to finish loading.");
        if (InDuty || player.IsDead) return L("Start Logbook outside a duty, with your character ready to act.");
        if (core.Plans.Catalog is not { } catalog) return L("The game data is still loading.");
        if (kind != LogKind.Crafting && Navigator.CantMove is { } cantMove) return cantMove;
        var discipline = disciplines[kind];
        if (InventoryBlocker() is { } inventory) return inventory;
        if (GearBlocker() is { } occupied) return occupied;
        var entries = discipline.Entries(catalog);
        if (entries.Count == 0) return L("The game has supplied no entries for this log.");
        if (kind == LogKind.Crafting)
        {
            entries = LogJobs.Pick(entries, core.Config.LogbookCraftJobs);
            if (entries.Count == 0) return L("The picked jobs have no crafting log entries.");
        }
        core.Plans.CheckCharacter();
        character = Services.PlayerState.ContentId;
        started = DateTimeOffset.UtcNow;
        loadingBy = default;
        Kind = kind;
        GatheringJobs = core.Config.LogbookGatheringJobs;
        var gil = GameState.BagCount(1);
        discipline.StartSession(gil);
        outputs.Start(discipline);
        if (discipline is CraftingLog crafting) crafting.GearGoesToArmoury = () => outputs.GearGoesToArmoury;
        sales = new LogbookSales(core, outputs, disciplines[LogKind.Crafting].Recorded, GearBlocker);
        session = new LogSession(discipline, entries, gil, kind != LogKind.Crafting, GearBlocker, sales);
        Travel.AdvancedUnstuck = core.Config.Security.AdvancedUnstuck;
        Travel.StuckAfter = TimeSpan.FromSeconds(Math.Clamp(core.Config.Security.StuckSeconds, 3, 30));
        core.Config.LastLoop = Key;
        core.Config.Save();
        DebugLog.BeginSession(Key);
        log.Clear();
        Note(kind switch { LogKind.Crafting => L("Started the Crafting log."), LogKind.Gathering => L("Started the Gathering log."), LogKind.Hunting => L("Started a Hunting Log trip."), _ => L("Started the Fishing log.") });
        return null;
    }

    private static bool InDuty => Services.Condition[ConditionFlag.BoundByDuty] ||
        Services.Condition[ConditionFlag.BoundByDuty56] || Services.Condition[ConditionFlag.BoundByDuty95];

    private string? InventoryBlocker() => LogSession.InventoryBlocker(Stock.FreeSlots(), core.Config.Security.MinFreeSlots);

    internal string? GearBlocker()
    {
        foreach (var discipline in disciplines.Values)
            if (discipline.StartBlocker() is { } reason) return reason;
        // Nothing can be bought or handed in before it is looked at: no entry is to blame for that.
        if (core.Recovery.Blocker is { } review) return review;
        if (Services.Condition[ConditionFlag.Gathering]) return L("Leave the gathering point before starting an entry.");
        if (Services.Condition[ConditionFlag.ExecutingCraftingAction] || Interact.IsOpen("Synthesis"))
            return L("Finish your current synthesis before starting an entry.");
        return null;
    }

    public void Tick()
    {
        if (session is not { Active: true } run) { outputs.WindDown(); return; }
        var now = DateTimeOffset.UtcNow;
        var who = Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (!Services.ClientState.IsLoggedIn || Services.Condition[ConditionFlag.LoggingOut] || who != 0 && who != character)
        {
            Stop(L("The character changed or logged out."), true, true);
            return;
        }
        if (who == 0 || Services.Objects.LocalPlayer is not { } player ||
            Services.Condition[ConditionFlag.BetweenAreas] || Services.Condition[ConditionFlag.BetweenAreas51])
        {
            outputs.Tick();
            if (Kind == LogKind.Crafting) core.RecipeProduction.InterruptHuntCheck();
            if (loadingBy == default) loadingBy = now.AddMinutes(2);
            if (now >= loadingBy) Stop(L("The area did not finish loading."), true, true);
            return;
        }
        var knockedOut = player.IsDead;
        if (Kind == LogKind.Hunting && (knockedOut || player.CurrentHp == 0))
            knockedOut = HuntingReader.Control(player) == HuntControl.KnockedOut;
        if (InDuty || knockedOut)
        {
            Stop(L("Your character can no longer work on this log."), true, true);
            return;
        }
        if (run.Paused) { outputs.Hold(); loadingBy = default; return; }
        outputs.Tick();
        if (!outputs.InventoryReady)
        {
            if (Kind == LogKind.Crafting) core.RecipeProduction.InterruptHuntCheck();
            if (loadingBy == default) loadingBy = now.AddMinutes(2);
            if (now >= loadingBy) Stop(L("Your bags did not finish loading."), true, true);
            return;
        }
        loadingBy = default;
        var sellOutputs = Kind != LogKind.Hunting && core.Config.LogbookSellWhenLow;
        var free = Stock.FreeSlots();
        if (sellOutputs) sales!.ScanRecipes(free);
        var minutes = core.Config.Security.MaxRunMinutes;
        DateTimeOffset? limit = minutes > 0 ? started.AddMinutes(minutes) : null;
        var previous = run.Current;
        run.Tick(now, Services.ClientState.TerritoryType, limit, LogSession.InventoryBlocker(free, core.Config.Security.MinFreeSlots), sellOutputs, free);
        if (disciplines[Kind].TakePurchase() is { } bought) outputs.Bought(bought.Item, bought.Amount);
        var recordedNow = run.TakeRecorded();
        if (Kind == LogKind.Crafting)
            foreach (var entry in recordedNow) sales!.RecipeCompleted(entry.Id);
        foreach (var note in run.TakeNotes()) Note(note);
        if (disciplines[Kind].TakeRepairProblem() is { } repair) Note(repair);
        if (run.Current != previous && run.Current is { } next) Note(L($"Working on {next.Name} (log entry {next.Id})."));
        if (!run.Active || run.Paused) Note(run.Status);
        if (!run.Active) DropSales();
        // The Run page can only show what has to be checked once nothing runs any more, a paused Logbook included.
        else if (run.Paused && core.Recovery.Blocker is { } review) Stop(review, true, true);
    }

    /// <summary>Paused from outside (the character didn't stand up): as the Pause button, with the reason in the log.</summary>
    public bool PauseFor(string reason)
    {
        if (!Working || session!.Stopping) return false;
        Pause();
        if (!Paused && !Pausing) return false;
        Note(reason);
        return true;
    }

    public bool Pausable => true;

    /// <summary>Resumed from outside (another plugin over IPC): as the Resume button, with the reason in the log.</summary>
    public bool ResumeFor(string reason)
    {
        if (!Paused) return false;
        Resume();
        if (Paused) return false;
        Note(reason);
        return true;
    }

    public void Pause()
    {
        session?.Pause(DateTimeOffset.UtcNow);
        if (Paused) Note(Status);
    }

    public void Resume()
    {
        if (!Paused) return;
        outputs.Tick();
        if (!outputs.InventoryReady) { Services.Chat.PrintError("[Provenance] " + L("Wait for your bags to finish loading.")); return; }
        if (sales?.ResumeBlocker() is { } saleProblem) { Services.Chat.PrintError("[Provenance] " + saleProblem); return; }
        if (OtherPlugins.StartBlocker(WorkOf(Kind), lookFirst: true) is { } conflict) { Note(conflict); Services.Chat.PrintError("[Provenance] " + conflict); return; }
        var free = Stock.FreeSlots();
        if (LogSession.InventoryBlocker(free, core.Config.Security.MinFreeSlots) is { } inventory &&
            !(core.Config.LogbookSellWhenLow && free < LogSession.SellBelowFreeSlots && (outputs.HasOutputs || outputs.HasPendingOutputs)))
        { Services.Chat.PrintError("[Provenance] " + inventory); return; }
        disciplines[Kind].Resumed();
        session!.Resume(DateTimeOffset.UtcNow);
    }

    public void Stop(string? reason = null, bool problem = false, bool now = false)
    {
        if (!Active) return;
        DebugLog.Write(Key, $"stop requested ({reason ?? "stop command"}, problem {problem}, immediate {now})");
        session!.Stop(reason ?? L("Stopped."), problem, now, DateTimeOffset.UtcNow);
        if (!Active) { DropSales(); Note(Status); }
    }

    /// <summary>For the bug report: the session's state and what is still to sell.</summary>
    public IEnumerable<string> Describe()
    {
        if (session is not { } run) { yield return "not run since the plugin loaded"; yield break; }
        yield return $"{Kind}, {(Paused ? "paused" : Active ? "running" : "ended")}, started {started.LocalDateTime:yyyy-MM-dd HH:mm:ss}";
        var (bags, armoury) = outputs.OwnedStacks;
        yield return $"the run's stacks: {bags} in the bags, {armoury} in the Armoury Chest; new gear goes to the {(outputs.GearGoesToArmoury ? "Armoury Chest" : "bags, or not seen yet")}; sale: {sales?.Status ?? "none"}";
        yield return $"free bag slots {Stock.FreeSlots()}, kept free {core.Config.Security.MinFreeSlots}";
        foreach (var line in run.Describe()) yield return line;
        foreach (var line in disciplines[Kind].Describe()) yield return "  " + line;
    }

    private void DropSales()
    {
        sales?.GiveUpUnconfirmed();
        sales = null;
    }

    private readonly RunLog log = new();

    /// <summary>What the run did, oldest first (the last 50 lines), for the page and the compact card.</summary>
    public IReadOnlyList<CompactLine> Lines => log.Lines;

    public void Note(string text)
    {
        DebugLog.Write(Key, text);
        log.Add(text, Problem);
    }

    public void Unload()
    {
        Stop(L("Provenance was unloaded."), true, true);
        outputs.Clear();
        foreach (var discipline in disciplines.Values) discipline.Reset();
    }
}
