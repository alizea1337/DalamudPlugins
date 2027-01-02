using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Combat;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Workers;
using Provenance.Core.Workers.Combat;
using Provenance.Modules.Logbook.Data;
using Provenance.Modules.Logbook.Game;
using Provenance.Modules.Logbook.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Logbook.Run;

internal sealed record HuntingView(HuntingBook Book, int? Rank, IReadOnlyList<HuntingMark> Open, uint Job, int Level);

/// <summary>One explicit destination or target per trip. Survey and execution both read the selected log slot.</summary>
internal sealed class HuntingLog(CoreContext core) : ILogDiscipline, ITourLogWorker, ISelfCheckPart
{
    private readonly Lazy<HuntingCatalog> catalog = new(() => new());
    private IReadOnlyList<HuntingBook> books = [];
    private DateTime nextRead;
    private uint company;
    private HuntingView? picked;
    /// <summary>The whole book's current rank, target after target, instead of one picked target.</summary>
    private bool whole;
    private readonly Dictionary<uint, (HuntingTarget Target, HuntingArea Area)> wholeTargets = new();
    private HuntingTarget? target;
    private HuntingArea? area;
    private bool hunt;
    private Hunter? hunter;
    private Travel? travel;
    private HuntingCredit? credit;
    private DateTimeOffset deadline;
    private DateTime? interruptedSince;
    private DateTimeOffset? stunnedSince;

    public IReadOnlyList<HuntingView> Views { get; private set; } = [];
    public int CurrentSlot { get; private set; }
    public bool SingleTarget => !whole;
    public bool TrackKillCredit => true;
    public bool NeedsReview => Failure != null && hunter != null &&
        HuntingPlan.HoldAfterFailure(whole, hunter.UnsafeToContinue || hunter.PausedUnderAttack, Services.Condition[ConditionFlag.InCombat] || hunter.Defending);
    public string? DoneText => whole ? L("Every target Provenance can hunt in this log is done. Dungeon and FATE targets stay with you.") : null;
    public bool Finished { get; private set; }
    public string? Failure { get; private set; }
    public string Status { get; private set; } = "";

    private uint Job(HuntingBook book)
    {
        var current = GameState.CurrentJob;
        return book.Job(current, core.Config.Combat.ClassJob, id => id != 0 && BasicCombo.For(id) != null &&
            GameState.JobLevel(id) > 0 && (current == id || GameState.BestGearset(id) >= 0));
    }

    public void Observe(DateTime now)
    {
        if (now < nextRead) return;
        nextRead = now.AddSeconds(1);
        if (books.Count == 0 || company != Services.PlayerState.GrandCompany.RowId)
        {
            company = Services.PlayerState.GrandCompany.RowId;
            books = HuntingCatalog.Books(company);
        }
        var views = new List<HuntingView>(books.Count);
        CurrentSlot = -1;
        foreach (var book in books)
        {
            var job = Job(book);
            if (!book.Company && job != 0 && job == GameState.CurrentJob) CurrentSlot = book.Slot;
            var slot = HuntingReader.Read(book);
            var targets = slot == null ? [] : catalog.Value.Targets(slot);
            if (slot != null && slot.Rank < book.Ranks &&
                (targets.Count == 0 || targets.Any(t => slot.Credit(t) == null))) slot = null;
            views.Add(new(book, slot?.Rank, slot?.Open(targets) ?? [], job, job == 0 ? 0 : GameState.JobLevel(job)));
        }
        Views = views;
    }

    public string? Pick(HuntingView view, HuntingTarget selected, HuntingArea destination, bool fight)
    {
        if (!LogbookCharacter.Ready || !books.Any(b => ReferenceEquals(b, view.Book)) || view.Rank == null ||
            !view.Open.Any(m => m.Target == selected) || !selected.Areas.Contains(destination) || !destination.CanVisit)
            return L("Check the Hunting Log before setting out.");
        picked = view;
        target = selected;
        area = destination;
        hunt = fight;
        whole = false;
        return Blocker(out _);
    }

    /// <summary>Every target of the book's current rank that the job can hunt, one after another (the log moves on by itself).</summary>
    public string? PickAll(HuntingView view)
    {
        if (Services.Condition[ConditionFlag.InCombat] || Scene.Busy) return L("Wait until you are free to act.");
        if (!LogbookCharacter.Ready || !books.Any(b => ReferenceEquals(b, view.Book)) || view.Rank == null)
            return L("Check the Hunting Log before setting out.");
        if (view.Job == 0) return L("Equip a suitable combat job or save a gearset for it.");
        if (HuntingPlan.Huntable(view.Open, view.Rank, view.Job, view.Level).Count == 0)
            return L("No target in this log can be hunted now.");
        picked = view;
        target = null;
        area = null;
        hunt = true;
        whole = true;
        wholeTargets.Clear();
        return null;
    }

    /// <summary>In a whole-book hunt, the run's entry names the target: take it and its area.</summary>
    private bool Choose(LogEntry entry)
    {
        if (!whole) return true;
        if (!wholeTargets.TryGetValue(entry.Id, out var chosen)) return false;
        target = chosen.Target;
        area = chosen.Area;
        return true;
    }

    private int? ReadCount()
    {
        if (picked == null || target == null || !LogbookCharacter.Ready ||
            picked.Book.Company && Services.PlayerState.GrandCompany.RowId + 7 != picked.Book.Slot) return null;
        return HuntingReader.Read(picked.Book)?.Credit(target);
    }

    private string? Blocker(out int kills)
    {
        kills = ReadCount() ?? -1;
        if (picked?.Rank is not { } rank || target == null || area == null ||
            kills < 0 || kills >= target.Needed || !area.CanVisit)
            return L("Check the Hunting Log before setting out.");
        if (Scene.Busy || Services.Condition[ConditionFlag.InCombat] &&
            !HuntingPlan.CanDefendBetweenEntries(whole, picked.Job, GameState.CurrentJob)) return L("Wait until you are free to act.");
        if (hunt && (picked.Job == 0 || Job(picked.Book) != picked.Job ||
            !area.CanHunt(rank, GameState.JobLevel(picked.Job)))) return L("Check the combat job, level and gearset for this target.");
        return null;
    }

    public IReadOnlyList<LogEntry> Entries(GameCatalog _)
    {
        if (whole && picked != null)
        {
            // The log may have moved to the next rank: read the book as it is now.
            picked = Views.FirstOrDefault(v => v.Book.Slot == picked.Book.Slot) ?? picked;
            var list = new List<LogEntry>();
            foreach (var (mark, place) in HuntingPlan.Huntable(picked.Open, picked.Rank, picked.Job, picked.Level, CanReach, Services.ClientState.TerritoryType))
            {
                var id = HuntingPlan.EntryId(mark.Target);
                wholeTargets[id] = (mark.Target, place);
                list.Add(new(id, 0, picked.Job, place.Level, mark.Target.Name));
            }
            return list;
        }
        return target == null || picked == null || area == null ? [] :
            [new(HuntingPlan.EntryId(target), 0, hunt ? picked.Job : 0, area.Level, target.Name)];
    }

    public bool? Recorded(LogEntry entry)
    {
        if (!Choose(entry)) return null;
        return ReadCount() is { } kills ? kills >= target!.Needed : null;
    }

    public LogOpportunity Inspect(LogEntry entry, DateTimeOffset now)
    {
        if (!Choose(entry)) return new(Blocked: L("Check the Hunting Log before setting out."));
        var here = Services.ClientState.TerritoryType;
        // The run has moved on since the list was made: hunt the target where the character is now, when it lives there too.
        var from = Services.Objects.LocalPlayer is { } player ? new Vector2(player.Position.X, player.Position.Z) : (Vector2?)null;
        if (whole && picked?.Rank is { } rank && HuntingPlan.Area(target!, rank, picked.Level, CanReach, here, from) is { } nearer)
        {
            area = nearer;
            wholeTargets[entry.Id] = (target!, nearer);
        }
        return new(whole && area != null ? HuntingPlan.TripCost(area, here) : 0, Blocked: Blocker(out _));
    }

    // Never hold up self-defence for a tour comparison or change a player's explicit choice.
    public Vector3? Position => whole && !Services.Condition[ConditionFlag.InCombat] && !Scene.Busy
        ? Services.Objects.LocalPlayer?.Position : null;

    public VisitTour? Compare(IReadOnlyList<LogEntry> entries, Vector3 start, DateTime now)
    {
        var here = Services.ClientState.TerritoryType;
        var stops = new List<TourStop>(entries.Count);
        foreach (var entry in entries)
        {
            if (!wholeTargets.TryGetValue(entry.Id, out var mark)) return null;
            var pin = mark.Area;
            var at = new Vector3(pin.Position.X, pin.Height ?? start.Y, pin.Position.Y);
            var known = pin.Height != null;
            if (!known && pin.Territory == here
                && Navigator.CoveredFloor(at, false, Travel.MayFlyIn(here), default) is { } floor)
            {
                at = floor;
                known = true;
            }
            stops.Add(new(pin.Territory, at, HuntingPlan.PinRadius, known));
        }
        return TourPlanner.Compare(stops, here, start, now);
    }

    private readonly Dictionary<uint, bool> reach = [];
    private DateTime reachUntil;

    /// <summary>Kept for a moment: a survey asks for every target's areas.</summary>
    private bool CanReach(uint zone)
    {
        if (DateTime.UtcNow >= reachUntil)
        {
            reach.Clear();
            reachUntil = DateTime.UtcNow.AddSeconds(5);
        }
        return reach.TryGetValue(zone, out var can) ? can : reach[zone] = Teleporter.CanReach(zone);
    }

    public bool OwnsOutput(LogOutputAction action, uint itemId) => false;
    public void StartSession(int startingGil) { } // Keep the player's selection through session start and pause.

    public void Begin(LogEntry entry, int startingGil)
    {
        Failure = null;
        Finished = false;
        if (!Choose(entry)) { Fail(L("Check the Hunting Log before setting out.")); return; }
        if (Blocker(out var count) is { } reason) { Fail(reason); return; }
        var mark = target!;
        var place = area!;
        var rank = picked!.Rank!.Value;
        var now = DateTimeOffset.UtcNow;
        if (!hunt)
        {
            credit = new(count, mark.Needed);
            deadline = credit.Deadline(now);
            travel = new Travel { GiveUpOnMapAnswer = true, AllowRecoveryTeleport = false };
            // A nearby quest NPC's saved landing can be on a different floor from this spawn.
            travel.GoTo(mark.Name, place.Territory, place.Position, 12, null, place.Height, useSavedLanding: false);
            Status = travel.Status;
            return;
        }
        MobSpot spawn = new(mark.Npc, mark.Name, place.Territory, place.Position, HuntingPlan.PinRadius, place.Level, place.Height);
        // The log's pin first. Where none stands there, the monster's other areas in the zone, whose ground height isn't known.
        var known = core.Plans.Catalog?.Mobs.AreasOf(mark.Npc) ?? [];
        MobSpot[] spots = [spawn, .. HuntingPlan.Further(place, known.Select(a => new HuntingSpawn(a.TerritoryId, a.Position, a.Radius, a.Level)))
            .Select(a => spawn with { Position = a.Position, Radius = a.Radius, Level = a.Level, Height = null })];
        credit = new(count, mark.Needed, further: spots.Length - 1);
        deadline = credit.Deadline(now);
        hunter = new Hunter(core, (line, _) => DebugLog.Write(LogbookRun.Key, line), _ => credit.Count,
            npc => HuntingReader.Classify(npc, place, rank, mark.Npc, entry.JobId));
        hunter.Begin([new(mark.Npc, new(count, mark.Needed - count), spots, HuntingPlan.Rounds(spots.Length))], entry.JobId);
        Status = L("Getting ready to fight");
    }

    public void Tick()
    {
        if (Finished) return;
        var now = DateTimeOffset.UtcNow;
        if (now >= deadline) { Fail(L("The Hunting Log trip took too long.")); return; }
        // Both a hunt and a map-pin trip can be stunned. Keep the destination and the outer time limit.
        if (Services.Objects.LocalPlayer is { } player && HuntingReader.Control(player) == HuntControl.Wait)
        {
            if (stunnedSince == null)
            {
                if (hunter != null) hunter.SuspendMovement();
                else Navigator.Stop();
            }
            stunnedSince ??= now;
            interruptedSince ??= now.UtcDateTime;
            Status = L("Waiting for the stun to wear off");
            return;
        }
        if (stunnedSince is { } stun)
        {
            credit!.ResumeAfterStun(now - stun);
            hunter?.ResumeAfterStun(now - stun);
            stunnedSince = null;
        }
        var credited = credit!.Count;
        var state = credit.Check(ReadCount(), hunter?.SettledFights, now, hunter?.EngagedLogTarget == true);
        deadline = credit.Deadline(deadline, credited, now);
        if (state == HuntingState.Unavailable) { Fail(L("Could not read the Hunting Log. Check it in game.")); return; }
        if (Scene.Busy) interruptedSince ??= now.UtcDateTime;
        else if (interruptedSince is { } start)
        {
            travel?.ResumeAfterScene(start, now.UtcDateTime);
            hunter?.ResumeAfterInterruption(start, now.UtcDateTime);
            interruptedSince = null;
        }
        if (state == HuntingState.Unread || interruptedSince.HasValue)
        {
            if (hunter?.CheckDeadline(CalmInterruption.Unobserved) == true && hunter.Failure is { } blocked) Fail(blocked);
            return;
        }
        if (travel != null)
        {
            travel.Tick();
            Status = travel.Status;
            if (travel.Current == Travel.State.Arrived) { Finished = true; Status = L("You reached the hunting area."); }
            if (travel.Current == Travel.State.Failed) Fail(travel.Failure ?? L("Could not reach the hunting area."));
            return;
        }
        // An attacker is fought off first, whatever it is: the hunter bounds that fight.
        if (state == HuntingState.Stalled && !hunter!.Defending)
        {
            Fail(L("The kill count stopped changing. Check your Hunting Log."));
            return;
        }
        hunter!.Tick();
        Status = hunter.Status;
        if (hunter.Failure is { } why) Fail(why);
        // A stop after the credit pauses the hunter; still under attack at its fight limit is a failed defence, not a finish.
        else if (hunter.PausedUnderAttack) Fail(L("Could not fight off the monsters attacking you in time."));
        else if (hunter.Finished || hunter.IsPaused)
        {
            Finished = true;
            if (credit.Count >= target!.Needed) Status = L("This target is complete.");
        }
    }

    public void RequestStop()
    {
        if (hunter != null) hunter.RequestPause();
        else Finished = true; // Cancelling the worker releases the trip.
    }

    private void Fail(string reason)
    {
        Finished = true;
        Status = Failure = reason;
    }

    public void Cancel()
    {
        travel?.Cancel();
        hunter?.Cancel();
        travel = null;
        hunter = null;
        credit = null;
        interruptedSince = null;
        stunnedSince = null;
        nextRead = default;
    }

    public void Reset()
    {
        Cancel();
        books = [];
        Views = [];
        picked = null;
        target = null;
        area = null;
        whole = false;
        wholeTargets.Clear();
    }

    public string Feature => "Hunting Log";
    public IEnumerable<CheckItem> Check()
    {
        const string slot = "current rank and kill counts";
        const string table = "monster locations";
        var booksNow = HuntingCatalog.Books(Services.PlayerState.GrandCompany.RowId);
        yield return booksNow.Count >= 9 && booksNow.Any(book => HuntingReader.Read(book) != null)
            ? CheckItem.Ok(Feature, CheckKind.Structure, slot)
            : CheckItem.Broken(Feature, CheckKind.Structure, slot, "The log is unavailable or inconsistent.", "Hunting is left to you.");
        yield return catalog.Value.HasLocations ? CheckItem.Ok(Feature, CheckKind.Table, table)
            : CheckItem.Broken(Feature, CheckKind.Table, table, "The location table is unavailable.", "Hunting trips cannot start.");
    }
}
