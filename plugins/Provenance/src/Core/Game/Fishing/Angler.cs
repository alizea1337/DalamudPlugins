using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Provenance.Core.Data;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Gathering;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game.Fishing;

/// <summary>Why a fishing session ended (the rod is reeled in by then).</summary>
internal enum AnglerSignal
{
    /// <summary>Still fishing, or never started.</summary>
    None,
    /// <summary>Enough of the target caught (<see cref="AnglerJob.Left"/> reached 0).</summary>
    Done,
    /// <summary>"The fish have become wary of your presence": cast from a stand at least 10 yalms away.</summary>
    Wary,
    /// <summary>"The fish sense something amiss": this fishing hole is done for a while.</summary>
    Amiss,
    /// <summary>The bait ran out, or the game says no bait is selected.</summary>
    NoBait,
    /// <summary>The line can't be cast from here (no water in front, a bad stand).</summary>
    CantCast,
    /// <summary>The target's time or weather window closed before enough were caught.</summary>
    WindowClosed,
    /// <summary>Mission mode: no fish the mission names counts any more, yet it wants more (every kind of a variety mission caught).</summary>
    NoTargets,
    /// <summary>Stopped on request (<see cref="Angler.RequestStop"/> or <see cref="Angler.Stop"/>).</summary>
    Stopped,
}

/// <summary>One fish landed, as the game reports it after the catch.</summary>
/// <param name="ItemId">The fish's item id (collectables already mapped back from their +500,000 id).</param>
/// <param name="Amount">How many came in (Double and Triple Hook land several).</param>
/// <param name="Moochable">The game offers Mooch with it.</param>
/// <param name="Size">Its size as the catch window shows it (ilms; the game's raw value), 0 when the game gave none.</param>
/// <param name="Stars">The catch's stars as the game reports them (0 when none).</param>
internal readonly record struct FishCatch(uint ItemId, int Amount, bool Collectable, bool Large, bool Moochable, int Size = 0, int Stars = 0);

/// <summary>A fishing session at the stand the player is on: catch <see cref="Target"/> until <see cref="Left"/> is 0.</summary>
/// <param name="Target">The fish the run wants. Its mooch chain and the fish needed for Fisher's Intuition are caught along the way.</param>
/// <param name="Spot">The fishing hole the player stands at.</param>
/// <param name="WeatherTable">The spot zone's weather table, for the target's window.</param>
/// <param name="Bait">Tackle to cast with: the chain's own bait, or Versatile Lure when that's all there is.</param>
/// <param name="FishData">The fish database (for predators and chain fish).</param>
/// <param name="Left">How many more of the target the run wants; the session ends at 0.</param>
/// <param name="UseBuffs">Chum, Patience, Surface Slap, Identical Cast and lures when the catch plan calls for them.</param>
/// <param name="UseCordials">Drink cordials for GP between casts.</param>
internal sealed record AnglerJob(
    FishInfo Target,
    FishingSpotInfo Spot,
    IReadOnlyList<(uint Weather, int Rate)> WeatherTable,
    uint Bait,
    Func<uint, FishInfo?> FishData,
    Func<int> Left,
    bool UseBuffs,
    bool UseCordials)
{
    /// <summary>
    /// Every fish living at the spot (<c>GatherData.FishAt(Spot.Id)</c>). Optional: with it, predators are
    /// checked to bite at this hole, and a tug no other fish there has is hooked whenever it comes.
    /// </summary>
    public IReadOnlyList<FishInfo> SpotFish { get; init; } = Array.Empty<FishInfo>();

    /// <summary>
    /// Bait for a predator (a fish caught for Fisher's Intuition) whose own bait isn't in the bags; 0 for
    /// none. The target's own tackle is always <see cref="Bait"/>: running out of it ends the session as NoBait.
    /// </summary>
    public uint FallbackBait { get; init; } = FishAccess.VersatileLure;

    /// <summary>The lowest applicable threshold among possible collectables here.</summary>
    public int? MinimumCollectability { get; init; }

    /// <summary>The fish is wanted as a collectable (reduction, scrips): Collector's Glove stays on between casts.</summary>
    public bool KeepCollect { get; init; }

    /// <summary>A worker that protects manual casts records each accepted cast or buff before waiting for the game's stance.</summary>
    public FishingGearOwnership? Ownership { get; init; }

    public ICatchStrategy? Strategy { get; init; }

    /// <summary>
    /// Mission mode: a stellar mission's own fishing (a set of fish, how they count, what the mission lends), planned by
    /// <see cref="MissionPlanner"/>; <see cref="Target"/> and <see cref="Bait"/> are then only the first fish's, for the
    /// log. Null (the default): one fish, exactly as the order run fishes.
    /// </summary>
    public MissionCatch? Mission { get; init; }

    /// <summary>Mission mode: whether a fish still counts (the caller keeps what was caught across sessions); every fish when null.</summary>
    public Func<uint, bool>? Counts { get; init; }

    /// <summary>
    /// A mission-mode job: <paramref name="left"/> is how many more fish the mission counts, <paramref name="counts"/>
    /// whether a fish still counts. No fallback bait: the mission's own runs out or it doesn't.
    /// </summary>
    public static AnglerJob ForMission(MissionCatch mission, FishingSpotInfo spot, Func<uint, FishInfo?> fishData, Func<int> left,
        Func<uint, bool> counts, bool useBuffs, bool useCordials, IReadOnlyList<FishInfo>? spotFish = null)
    {
        var first = mission.Targets.Count > 0 ? mission.Targets[0] : new MissionTargetFish(MissionCatch.AnyFishInfo(mission.Bait), mission.Bait);
        return new AnglerJob(first.Fish, spot, Array.Empty<(uint, int)>(), first.Bait, fishData, left, useBuffs, useCordials)
        {
            Mission = mission,
            Counts = counts,
            SpotFish = spotFish ?? Array.Empty<FishInfo>(),
            FallbackBait = 0,
        };
    }
}

/// <summary>
/// Rod fishing at one stand, at AutoHook's level: selects the bait, casts, reads the bite (tug and time
/// since the cast), hooks only what the catch plan wants (the target, its mooch chain, the fish for
/// Fisher's Intuition) with the right hookset and Rests on everything else, mooches, keeps buffs up and
/// drinks cordials between casts, and watches the fishing hole's warnings. It never moves the player:
/// standing somewhere castable, on foot, as Fisher, with the bait in the bags is the caller's job.
/// The plan and every decision come from <see cref="CatchPlanner"/> and <see cref="CatchDecider"/>; this
/// class reads the game, applies AutoHook's delays (hook 100–200 ms after the bite, Rest 1.5–2 s after an
/// unwanted one, 0.6–1 s after a buff, decisions every 500 ms between casts) and sends one action per tick.
/// Ported from AutoHook (BSD-3, Puni.sh). Framework thread; <see cref="Tick"/> every frame.
/// </summary>
internal sealed unsafe class Angler : IDisposable
{
    // AutoHook's default delays (Configuration.cs: DelayBetweenHook, DelayBeforeCancel, DelayBetweenCasts).
    private const int HookDelayMin = 100, HookDelayMax = 200;
    private const int RestDelayMin = 1500, RestDelayMax = 2000;
    private const int LockMin = 600, LockMax = 1000;
    private static readonly TimeSpan ReadyThrottle = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan LineOutThrottle = TimeSpan.FromMilliseconds(200);
    /// <summary>At a bite, how long to wait for the tug animation before deciding without it.</summary>
    private static readonly TimeSpan TugWait = TimeSpan.FromMilliseconds(500);
    /// <summary>How long a hook (or Rest) keeps being tried while the fish bites.</summary>
    private static readonly TimeSpan BiteRetry = TimeSpan.FromSeconds(3);
    /// <summary>A cast or mooch sent; the line should be going out by then.</summary>
    private static readonly TimeSpan CastConfirm = TimeSpan.FromSeconds(4);
    /// <summary>Cast unusable this long between casts: this stand can't cast.</summary>
    private static readonly TimeSpan CastBlockedLimit = TimeSpan.FromSeconds(12);
    /// <summary>A mooch on offer but unusable this long is let go (the opportunity lasts about 15 s).</summary>
    private static readonly TimeSpan MoochWaitLimit = TimeSpan.FromSeconds(5);
    /// <summary>All predators caught by our count and no intuition this long after: count again.</summary>
    private static readonly TimeSpan IntuitionGrace = TimeSpan.FromSeconds(10);
    /// <summary>Reeling in and stowing the rod never takes longer; past it the session ends anyway.</summary>
    private static readonly TimeSpan EndingLimit = TimeSpan.FromSeconds(30);
    private const int MaxFailedCasts = 3, MaxUnknownTugs = 3, MaxBaitTries = 5, MaxSwimbaitTries = 2, MaxIntuitionMisses = 3;
    /// <summary>The Addon row of the question asked when a fish can be kept as a collectable ("Preserve the following item with a collectability of …?").</summary>
    private const uint CollectableQuestion = 3815;

    private static readonly uint[] FisherActions =
    {
        FishingIds.Mooch, FishingIds.MoochII, FishingIds.Patience, FishingIds.PatienceII, FishingIds.Chum, FishingIds.Snagging,
        FishingIds.Collect, FishingIds.PrecisionHookset, FishingIds.PowerfulHookset, FishingIds.SurfaceSlap, FishingIds.IdenticalCast,
        FishingIds.PrizeCatch, FishingIds.ThaliaksFavor, FishingIds.MakeshiftBait, FishingIds.AmbitiousLure, FishingIds.ModestLure,
        FishingIds.DoubleHook, FishingIds.TripleHook,
    };

    private readonly RodHooks hooks = new();

    /// <summary>
    /// For <c>/prov selfcheck</c>: the fishing hooks, the collectable question's text (without it no Yes/No is answered
    /// at the catch, so a collectable catch waits at the question and the session stops), and the spearfishing question.
    /// </summary>
    public IEnumerable<Logic.Diagnostics.CheckItem> SelfCheck()
    {
        foreach (var item in hooks.SelfCheck()) yield return item;
        const string what = "Addon 3815 (the collectable question and its rating)";
        yield return CollectableText.Value.Rated is { Readable: true } && CollectableText.Value.Fragment.Length >= 6
            ? Logic.Diagnostics.CheckItem.Ok("Fishing", Logic.Diagnostics.CheckKind.Data, what)
            : Logic.Diagnostics.CheckItem.Broken("Fishing", Logic.Diagnostics.CheckKind.Data, what,
                "the localised fishing question or its rating could not be read", "collectable fishing may stop at the question");
        foreach (var item in GameChecks.AddonTexts("Fishing", "the spearfishing leave question", "spearfishing answers no Yes/No: it doesn't leave a node or keep collectables",
                     SpearGame.AbandonQuestion))
            yield return item;
    }
    private readonly RodMessages messages = new();
    private readonly Random rng = new();
    private bool wired;
    private bool disposed;

    // The session.
    private AnglerJob? job;
    private CatchPlan? plan;
    private uint territory;
    private CatchEnd ending;
    private DateTime? endingSince;
    private bool letGo;
    private bool windowSeenOpen;
    private readonly Dictionary<uint, int> progress = new();
    private bool hadIntuition;
    private DateTime? predatorsDoneAt;
    private int intuitionMisses;
    private DateTime? castBlockedSince;
    private uint blockedAction;
    private DateTime? moochWaitSince;
    private int failedCasts;
    private int unknownTugs;
    private uint baitTried;
    private int baitTries;
    private int swimbaitTries;
    private DateTime lockUntil;
    private DateTime nextDecision;
    private readonly CollectablePromptWait promptWait = new();
    private (RodMove Move, DateTime At, DateTime Until)? scheduled;

    // The rod, followed across sessions (a cast and its catch are the game's, whoever started them).
    private FishingState state;
    private RodCast? cast;
    private bool castFromAction;
    private DateTime castAt;
    private DateTime? castSentUntil;
    private bool pressingCast;
    private uint moochedFish;
    private Tug tug;
    private DateTime? biteAt;
    private bool biteDecided;
    private uint lastCatch;
    private bool justCaught;
    private DateTime lureAt = DateTime.MinValue;
    private bool lureSuccess;

    public string Status { get; private set; } = "";
    /// <summary>Something that a retry won't fix (hooks unavailable, the job has no usable plan); the run stops on it.</summary>
    public string? Failure { get; private set; }
    /// <summary>The <see cref="Failure"/> is this fish's alone (its bait, its level, its predators): another can still be tried.</summary>
    public bool FishOnly { get; private set; }
    /// <summary>The <see cref="Failure"/> is a question after a catch that isn't one of the game's known ones: the player answers it.</summary>
    public bool UnknownQuestion { get; private set; }
    /// <summary>Why the last session ended; <see cref="AnglerSignal.None"/> while one runs.</summary>
    public AnglerSignal Signal { get; private set; }
    /// <summary>A session runs (including reeling in at its end).</summary>
    public bool Active { get; private set; }
    /// <summary>The fisher stance is up (the rod is out: <c>ConditionFlag.Fishing</c>).</summary>
    public bool RodOut => Services.Condition[ConditionFlag.Fishing];
    /// <summary>
    /// Waiting at the stand with the rod in for a window: the target's opens soon and nothing has to be caught
    /// first, or the fish Fisher's Intuition needs first are out of theirs. Not fishing time.
    /// </summary>
    public bool WaitingForWindow { get; private set; }
    /// <summary>Waiting at the stand for GP the catch plan can't do without.</summary>
    public bool WaitingForGp { get; private set; }
    /// <summary>Casts in the current session.</summary>
    public int Casts { get; private set; }
    /// <summary>Fisher's Intuition is up, and how long it lasts.</summary>
    public TimeSpan? IntuitionLeft
        => Services.Objects.LocalPlayer?.StatusList.FirstOrDefault(s => s.StatusId == FishingIds.IntuitionStatus) is { } s
            ? TimeSpan.FromSeconds(Math.Max(0, s.RemainingTime))
            : null;

    /// <summary>The bait that ran out when the session ended as <see cref="AnglerSignal.NoBait"/> (a predator's may differ from the job's); 0 otherwise.</summary>
    public uint MissingBait { get; private set; }

    /// <summary>The catch plan of the current (or last) session.</summary>
    public CatchPlan? Plan => plan;
    public bool BelongsTo(FishingGearOwnership owner) => ReferenceEquals(job?.Ownership, owner);

    /// <summary>Every fish landed (the target or anything else).</summary>
    public event Action<FishCatch>? Caught;
    /// <summary>A caught fish (item id) left the bags as bait: mooched, or banked as swimbait.</summary>
    public event Action<uint>? UsedAsBait;

    /// <summary>Starts a session (ends any running one). Signal goes back to None.</summary>
    public void Begin(AnglerJob job)
    {
        this.job = job;
        Signal = AnglerSignal.None;
        Failure = null;
        FishOnly = false;
        UnknownQuestion = false;
        Active = false;
        Casts = 0;
        MissingBait = 0;
        ResetSession();
        if (disposed) return;
        if (!Wire())
        {
            Failure = hooks.Failure ?? L("Rod fishing can't run: the fishing hooks aren't available.");
            Status = Failure;
            return;
        }

        var me = Services.Objects.LocalPlayer;
        var learned = LearnedActions(GameState.JobLevel(FishAccess.Fisher));
        if (job.Mission is { } mission)
            plan = MissionPlanner.Plan(new MissionRequest(mission, job.SpotFish, job.FishData, learned, (int)(me?.MaxGp ?? 0), job.UseBuffs, job.UseCordials));
        else
        {
            var request = new CatchRequest(job.Target, job.Bait, job.SpotFish, job.FishData, learned, (int)(me?.MaxGp ?? 0), job.WeatherTable,
                job.UseBuffs, job.UseCordials);
            plan = (job.Strategy?.Plan(request) ?? CatchPlanner.Plan(request)) with { KeepCollect = job.KeepCollect };
        }
        if (plan.Problem is { } problem)
        {
            Failure = Describe(problem, job);
            FishOnly = true;
            Status = Failure;
            Services.Log.Warning($"[Angler] No plan for {TargetName()}: {Failure}");
            return;
        }
        messages.WatchLureFish(plan.Routes.SelectMany(r => r.Chain.Append(r.Fish)).Where(f => CatchPlanner.LureOf(f) != LureKind.None).Select(f => f.ItemId));
        territory = Services.ClientState.TerritoryType;
        hadIntuition = HasStatus(FishingIds.IntuitionStatus);
        Active = true;
        Status = L($"Fishing for {TargetName()}");
        if (plan.Mission is { } m)
        {
            Services.Log.Information($"[Angler] Mission fishing at {job.Spot.Name} ({job.Spot.Id}): {m.Describe()}; routes "
                + $"[{string.Join(", ", plan.TargetRoutes.Select(r => $"{r.Fish.ItemId} on {r.Bait}{(r.Mooches ? $" via {string.Join(">", r.Chain.Select(c => c.ItemId))}" : "")}"))}], "
                + $"patience on tackle {plan.Buffs.PatienceOnTackle}, GP target {plan.Buffs.GpTarget}");
            return;
        }
        Services.Log.Information($"[Angler] Fishing for {Name(job.Target.ItemId)} at {job.Spot.Name} ({job.Spot.Id}) with {Name(plan.TargetRoute.Bait)}: "
            + $"chain [{string.Join(", ", plan.TargetRoute.Chain.Select(f => f.ItemId))}], predators [{string.Join(", ", plan.Predators.Select(p => $"{p.Fish.ItemId}x{p.Count}"))}], "
            + $"chain windows [{string.Join(", ", plan.Window.Links.Select(f => f.ItemId))}], predator windows [{string.Join(", ", plan.PredatorWindows.Keys)}], "
            + $"lead {plan.PrepLead.TotalSeconds:0} s (last catch {plan.LastCatchLead.TotalSeconds:0} s), GP target {plan.Buffs.GpTarget}");
    }

    /// <summary>Every frame.</summary>
    public void Tick()
    {
        if (!Active || plan == null || job == null) return;
        try
        {
            Step(DateTime.UtcNow);
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "[Angler] Tick");
            Fail(L("Rod fishing stopped on an unexpected error (see the Dalamud log)."));
        }
    }

    /// <summary>Lands the fish on the line if one is hooked, then reels in; the session ends as <see cref="AnglerSignal.Stopped"/>.</summary>
    public void RequestStop()
    {
        if (!Active) return;
        BeginEnding(CatchEnd.Stopped, true);
        nextDecision = DateTime.MinValue;
    }

    /// <summary>Reels in and ends the session. With <paramref name="now"/>, drops the session without further game input.</summary>
    public void Stop(bool now = false)
    {
        if (!Active) return;
        // The owner cannot give the session another tick after logout or an emergency stop.
        if (now)
        {
            End(CatchEnd.Stopped);
            job = null;
            ResetSession();
            return;
        }
        BeginEnding(CatchEnd.Stopped, true);
        letGo = true;
        // A hook about to go out is called off and the bite decided again (Rest now); a Rest waiting out its
        // delay goes out now.
        if (scheduled is { Move.Kind: RodMoveKind.Hook })
        {
            scheduled = null;
            biteDecided = false;
        }
        else if (scheduled is { Move.Kind: RodMoveKind.Rest } rest)
            scheduled = (rest.Move, DateTime.UtcNow, rest.Until);
        nextDecision = DateTime.MinValue;
    }

    /// <summary>The whole localised Addon question with its single numeric argument; formatting carries no text.</summary>
    private static readonly Lazy<(string Fragment, FishCollectability? Rated)> CollectableText = new(() =>
    {
        try
        {
            var row = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(CollectableQuestion);
            if (row == null) return ("", null);
            var text = new System.Text.StringBuilder();
            string? before = null;
            var fragment = "";
            var valid = true;
            foreach (var payload in row.Value.Text)
            {
                if (payload.Type == Lumina.Text.ReadOnly.ReadOnlySePayloadType.Text)
                {
                    var literal = System.Text.Encoding.UTF8.GetString(payload.Body.Span);
                    text.Append(literal);
                    if (fragment.Length == 0 && literal.Count(c => !char.IsWhiteSpace(c)) >= 6) fragment = literal;
                }
                else if (payload.MacroCode == Lumina.Text.Payloads.MacroCode.Num)
                {
                    if (before != null) valid = false;
                    before = text.ToString();
                    text.Clear();
                }
                else if (payload.MacroCode is not (Lumina.Text.Payloads.MacroCode.ColorType or Lumina.Text.Payloads.MacroCode.EdgeColorType
                    or Lumina.Text.Payloads.MacroCode.NewLine or Lumina.Text.Payloads.MacroCode.NonBreakingSpace)) valid = false;
            }
            return (fragment, valid && before != null ? new FishCollectability(before, text.ToString()) : null);
        }
        catch (Exception e)
        {
            Services.Log.Warning(e, "[Angler] Couldn't read the collectable question");
            return ("", null);
        }
    });

    internal static bool? CollectablePrompt() => CollectablePrompt(null, out _);

    /// <summary>Null while no prompt is ready, false when unrecognised. The fish in SelectYesno can be by-catch.</summary>
    internal static bool? CollectablePrompt(int? minimum, out bool keep)
    {
        keep = true;
        var window = Interact.Ready("SelectYesno");
        if (window == null) return null;
        string prompt;
        try { prompt = new AddonMaster.SelectYesno((nint)window).Text; }
        catch (Exception) { return false; }
        var (fragment, question) = CollectableText.Value;
        if (minimum == null) return FishCollectability.OrdinaryQuestion(fragment, prompt);
        if (question == null) return false;
        if (question.Keep(prompt, minimum.Value) is not { } answer) return false;
        keep = answer;
        return true;
    }

    /// <summary>The Cast action can be used where the player stands.</summary>
    public static bool CanCastHere() => RodGame.Status(FishingIds.Cast) == 0;

    /// <summary>Removes the hooks. Always called on plugin unload, whether or not a run is active.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Active = false;
        if (wired)
        {
            hooks.CastStarted -= OnCastStarted;
            hooks.Animation -= OnAnimation;
            hooks.Landed -= OnLanded;
            messages.Seen -= OnMessage;
        }
        messages.Dispose();
        hooks.Dispose();
    }

    private void Raise(FishCatch c) => Caught?.Invoke(c);
    private void RaiseBait(uint id) => UsedAsBait?.Invoke(id);

    // ------------------------------------------------------------------ the tick

    private void Step(DateTime now)
    {
        var me = Services.Objects.LocalPlayer;
        var c = Services.Condition;
        if (me == null || me.IsDead || c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51]
            || c[ConditionFlag.OccupiedInCutSceneEvent] || c[ConditionFlag.WatchingCutscene] || c[ConditionFlag.WatchingCutscene78])
            return;
        if (Services.ClientState.TerritoryType != territory)
        {
            // Teleported or carried off: no rod can be out any more.
            End(ending != CatchEnd.None ? ending : CatchEnd.CantCast);
            return;
        }
        if (ending != CatchEnd.None && endingSince is { } since && now - since > EndingLimit)
        {
            Services.Log.Warning($"[Angler] Reeling in took over {EndingLimit.TotalSeconds:0} s; ending the session anyway");
            End(ending);
            return;
        }

        var read = RodGame.Read();
        var phase = RodGame.Phase(read.State);
        Observe(read, now);
        FollowIntuition(now);

        // Should the collectable prompt come up (the order run keeps Collect off unless it wants the fish as a collectable; a
        // collectable mission turns it on), keep the fish: only when the yes/no up is the game's own collectable question.
        if (read.State == FishingState.ConfirmingCollectable)
        {
            if (now < lockUntil) return;
            var known = CollectablePrompt(job?.MinimumCollectability, out var keep);
            if (known == true && keep && Questions.YesHeld()) return;
            if (known == true && (keep ? Interact.Yes() : Interact.No()))
            {
                promptWait.Reset();
                DebugLog.Write("fish", keep ? "kept the collectable catch" : "declined a catch below the appraiser's minimum");
                Lock(now);
                return;
            }
            var wait = promptWait.Observe(now, known);
            if (wait.Warn) Services.Log.Warning("[Angler] Unrecognised yes/no after a catch, left alone");
            if (wait.Expired)
            {
                promptWait.Reset();
                UnknownQuestion = true;
                Fail(L("A yes/no Provenance doesn't know is up after a catch; answer it, then start again."));
            }
            return;
        }
        promptWait.Reset();

        if (scheduled is { } plannedMove)
        {
            if (now >= plannedMove.At) RunScheduled(plannedMove, phase, now);
            return;
        }

        if (phase == RodPhase.Bite)
        {
            // The bite is decided at once (the hook itself still waits out an action lock).
            if (biteDecided || tug == Tug.Unknown && biteAt is { } bite && now - bite < TugWait) return;
            biteDecided = true;
            CountTug();
            if (!Active) return;
        }
        else
        {
            if (now < lockUntil) return;
            // Entering battle cancels fishing (LogMessage 1113) and no line goes out until the fight is over:
            // wait it out between casts instead of counting it against this stand. Ending (a pause or a stop)
            // still goes on.
            if (ending == CatchEnd.None && phase is (RodPhase.Ready or RodPhase.Idle) && c[ConditionFlag.InCombat])
            {
                ForgetPendingCast();
                castBlockedSince = null;
                failedCasts = 0;
                // A window that opens (and closes) during the fight still counts as seen.
                if (plan!.Window.IsOpen(GameState.ScheduleNow)) windowSeenOpen = true;
                Status = L("In combat; fishing after the fight");
                return;
            }
            if (castSentUntil is { } until)
            {
                if (phase is RodPhase.Ready or RodPhase.Idle && now < until) return;
                castSentUntil = null;
                if (phase is RodPhase.Ready or RodPhase.Idle) CastDidntGoOut(L("the line didn't go out"));
            }
            if (phase is not (RodPhase.LineOut or RodPhase.Ready or RodPhase.Idle) || now < nextDecision) return;
            nextDecision = now + (phase == RodPhase.LineOut ? LineOutThrottle : ReadyThrottle);
        }

        var snapshot = Snapshot(read, phase, me, now);
        Apply(job!.Strategy?.Next(plan!, snapshot) ?? CatchDecider.Next(plan!, snapshot), phase, snapshot, now);
    }

    /// <summary>Follows the fishing state: a new cast, a bite, the end of a cast.</summary>
    private void Observe(RodRead read, DateTime now)
    {
        if (read.State == state) return;
        var previous = RodGame.Phase(state);
        state = read.State;
        switch (RodGame.Phase(read.State))
        {
            case RodPhase.CastingOut:
            case RodPhase.LineOut when previous is RodPhase.Ready or RodPhase.Idle:
                LineWentOut(read, now);
                break;
            case RodPhase.Bite:
                biteAt = now;
                biteDecided = false;
                break;
            case RodPhase.Ready or RodPhase.Idle:
                biteAt = null;
                break;
        }
    }

    private void LineWentOut(RodRead read, DateTime now)
    {
        castSentUntil = null;
        failedCasts = 0;
        castBlockedSince = null;
        // Normally the cast was seen going out at UseAction (the bite timer's start); otherwise start it now.
        if (!castFromAction)
        {
            var mooched = read.MoochCast ? lastCatch : 0;
            StartCast(mooched, mooched, now);
        }
        castFromAction = false;
        if (moochedFish != 0)
        {
            var fish = moochedFish;
            moochedFish = 0;
            if (Active) RaiseBait(fish);
        }
        if (Active) Casts++;
    }

    /// <summary>A cast goes out: with tackle (<paramref name="withFish"/> 0) or a fish; <paramref name="usedUp"/> leaves the bags with it.</summary>
    private void StartCast(uint withFish, uint usedUp, DateTime now)
    {
        cast = new RodCast(new CastContext(withFish, HasStatus(FishingIds.IntuitionStatus)), HasStatus(FishingIds.ChumStatus),
            HasStatus(FishingIds.IdenticalCastStatus) ? lastCatch : 0);
        castAt = now;
        tug = Tug.Unknown;
        biteAt = null;
        biteDecided = false;
        lureAt = DateTime.MinValue;
        lureSuccess = false;
        justCaught = false;
        moochedFish = usedUp;
        moochWaitSince = null;
    }

    /// <summary>
    /// Fisher's Intuition coming or going starts a new count of the predators (catches made under it don't
    /// count). All predators caught by our count but no intuition after a grace: the game counted
    /// differently (an earlier zone change), so count again.
    /// </summary>
    private void FollowIntuition(DateTime now)
    {
        var has = HasStatus(FishingIds.IntuitionStatus);
        if (has != hadIntuition)
        {
            hadIntuition = has;
            progress.Clear();
            predatorsDoneAt = null;
            if (has) intuitionMisses = 0;
            Services.Log.Debug($"[Angler] Fisher's Intuition {(has ? "gained" : "lost")}");
        }
        if (plan is { NeedsIntuition: true } p && !has && p.Predators.All(r => progress.GetValueOrDefault(r.Fish.ItemId) >= r.Count))
        {
            predatorsDoneAt ??= now;
            if (now - predatorsDoneAt > IntuitionGrace)
            {
                progress.Clear();
                predatorsDoneAt = null;
                if (++intuitionMisses >= MaxIntuitionMisses)
                    Fail(L($"Fisher's Intuition for {Name(p.Target.ItemId)} didn't come after catching its fish {MaxIntuitionMisses} times over."), fishOnly: true);
                else Services.Log.Information("[Angler] Every predator caught but no Fisher's Intuition; counting them again");
            }
        }
        else predatorsDoneAt = null;
    }

    private RodSnapshot Snapshot(RodRead read, RodPhase phase, IPlayerCharacter me, DateTime now)
    {
        var at = GameState.ScheduleNow;
        var window = plan!.Window.At(at);
        if (window.Open) windowSeenOpen = true;
        var predatorWindows = plan.PredatorWindows.ToDictionary(kv => kv.Key, kv => kv.Value.At(at));
        if (read.Bait == baitTried) baitTries = 0;
        var useCordials = job!.UseCordials && plan.Buffs.Cordials;
        var moochGone = moochWaitSince is { } waited && now - waited > MoochWaitLimit;
        return new RodSnapshot
        {
            Phase = phase,
            RodOut = RodOut,
            Bait = read.Bait,
            Swimbait = read.Swimbait != 0 && swimbaitTries < MaxSwimbaitTries,
            FallbackBait = job.FallbackBait,
            BaitCount = GameState.BagCount,
            LastCatch = lastCatch,
            JustCaught = justCaught,
            CanMooch = read.CanMooch && !moochGone,
            CanMoochII = read.CanMoochII && !moochGone,
            CanIdenticalCast = read.CanIdenticalCast,
            CanSurfaceSlap = read.CanSurfaceSlap,
            Statuses = RodGame.Statuses(),
            Gp = (int)me.CurrentGp,
            MaxGp = (int)me.MaxGp,
            Ready = ActionReady,
            Cooldown = RodGame.Cooldown,
            Left = Math.Max(0, job.Left()),
            Counts = job.Counts ?? (_ => true),
            Progress = new Dictionary<uint, int>(progress),
            Window = window,
            WindowSeenOpen = windowSeenOpen,
            PredatorWindow = id => predatorWindows.TryGetValue(id, out var w) ? w : CatchWindowState.Always,
            Cast = cast,
            // At a bite, the time of the bite itself (the decision can wait up to TugWait for a readable tug). Intended for every
            // fishing activity: the bite windows (fish.json, oceanfish.json, mission Earliest) are all measured from cast to bite.
            SinceCast = (phase == RodPhase.Bite && biteAt is { } bit && bit >= castAt ? bit - castAt : now - castAt).TotalSeconds,
            Tug = tug,
            LureSuccess = lureSuccess,
            SinceLure = lureAt == DateTime.MinValue ? double.MaxValue : (now - lureAt).TotalSeconds,
            Cordials = useCordials ? Cordials.Ready().ToList() : Array.Empty<Cordial>(),
            Ending = ending,
            LetGo = letGo,
        };
    }

    // ------------------------------------------------------------------ carrying out a move

    private void Apply(RodMove move, RodPhase phase, RodSnapshot s, DateTime now)
    {
        // Seated before the first cast (sitting with the rod out isn't a seat): the character stands up first, then casts.
        if (move is { Kind: RodMoveKind.Cast } or { Kind: RodMoveKind.Wait, Wait: RodWait.Action, Id: FishingIds.Cast } && Seat.StandFirst("casting"))
        {
            Status = L("Standing up first");
            nextDecision = now + TimeSpan.FromSeconds(1);
            return;
        }
        if (move.End != CatchEnd.None) BeginEnding(move.End);
        if (move.End == CatchEnd.NoBait && move.Fish != 0) MissingBait = move.Fish;
        WaitingForWindow = move.Kind == RodMoveKind.Wait && move.Wait is RodWait.Window or RodWait.Predator;
        WaitingForGp = move.Kind == RodMoveKind.Wait && move.Wait == RodWait.Gp;
        if (move is not { Kind: RodMoveKind.Wait, Wait: RodWait.Action }) castBlockedSince = null;
        if (move is not { Kind: RodMoveKind.Wait, Wait: RodWait.Action, Id: FishingIds.Mooch or FishingIds.MoochII }) moochWaitSince = null;

        switch (move.Kind)
        {
            case RodMoveKind.Wait:
                Waiting(move, phase, s, now);
                return;
            case RodMoveKind.Use:
                if (!RodGame.Use(move.Id))
                {
                    nextDecision = now + LineOutThrottle;
                    return;
                }
                ClaimRod(move, now);
                Status = L($"Using {FishAccess.ActionName(move.Id)}");
                Services.Log.Debug($"[Angler] {FishAccess.ActionName(move.Id)} (GP {s.Gp})");
                if (move.Id is FishingIds.AmbitiousLure or FishingIds.ModestLure) lureAt = now;
                else Lock(now);
                return;
            case RodMoveKind.Drink:
                if (move.Cordial is { } cordial && Cordials.Drink(cordial))
                {
                    Status = L($"Drinking {Cordials.Name(cordial)}");
                    Services.Log.Debug($"[Angler] Drank {Cordials.Name(cordial)} at {s.Gp} GP");
                }
                Lock(now);
                return;
            case RodMoveKind.ChangeBait:
                if (s.Bait == move.Id)
                {
                    // Only a selected swimbait is in the way; should the bait command not clear it, the next
                    // cast simply uses the swimbait up (see Snapshot).
                    swimbaitTries++;
                }
                else
                {
                    if (baitTried != move.Id)
                    {
                        baitTried = move.Id;
                        baitTries = 0;
                    }
                    if (++baitTries > MaxBaitTries)
                    {
                        Fail(L($"Couldn't put {Name(move.Id)} on the line."), fishOnly: true);
                        return;
                    }
                }
                RodGame.ChangeBait(move.Id);
                Status = L($"Putting {Name(move.Id)} on the line");
                Lock(now);
                return;
            case RodMoveKind.Cast or RodMoveKind.Mooch:
                var failedBefore = failedCasts;
                if (!Cast(move.Id))
                {
                    // Once, also when the game already said so while the action was pressed.
                    if (failedCasts == failedBefore) CastDidntGoOut(L("the game refused it"));
                    nextDecision = now + TimeSpan.FromSeconds(1);
                    return;
                }
                castSentUntil ??= now + CastConfirm;
                ClaimRod(move, now);
                Status = move.Kind == RodMoveKind.Mooch ? L($"Mooching for {Name(move.Fish)}") : CastStatus(move.Fish, s);
                return;
            case RodMoveKind.Hook:
                var hookAt = now + TimeSpan.FromMilliseconds(rng.Next(HookDelayMin, HookDelayMax));
                scheduled = (move, hookAt > lockUntil ? hookAt : lockUntil, now + BiteRetry);
                Status = move.Fish != 0 ? L($"Hooking {Name(move.Fish)}") : L("Hooking");
                Services.Log.Debug($"[Angler] {s.Tug} bite at {s.SinceCast:0.0} s: {FishAccess.ActionName(move.Id)} for {Name(move.Fish)}");
                return;
            case RodMoveKind.Rest when move.AfterBite:
                scheduled = (move, now + TimeSpan.FromMilliseconds(rng.Next(RestDelayMin, RestDelayMax)), now + BiteRetry);
                Status = L("Letting the bite go");
                Services.Log.Debug($"[Angler] {s.Tug} bite at {s.SinceCast:0.0} s: not wanted, Rest");
                return;
            case RodMoveKind.Rest:
                if (!RodGame.Use(FishingIds.Rest)) return;
                Status = ending != CatchEnd.None ? L("Reeling in") : L("Reeling in to cast again");
                Services.Log.Debug($"[Angler] Rest at {s.SinceCast:0.0} s{(ending != CatchEnd.None ? $" ({ending})" : "")}");
                return;
            case RodMoveKind.Quit:
                if (RodGame.Use(FishingIds.Quit)) Status = L("Stowing the rod");
                Lock(now);
                return;
            case RodMoveKind.End:
                End(move.End);
                return;
        }
    }

    private void Waiting(RodMove move, RodPhase phase, RodSnapshot s, DateTime now)
    {
        // A mooch that doesn't become usable is let go after a while (the snapshot stops offering it).
        if (move is { Wait: RodWait.Action, Id: FishingIds.Mooch or FishingIds.MoochII })
            moochWaitSince ??= now;
        // Cast (or another action the next cast needs) unusable for long: this stand can't fish.
        else if (move is { Wait: RodWait.Action } && move.Id != FishingIds.Quit && ending == CatchEnd.None)
        {
            if (blockedAction != move.Id) castBlockedSince = null;
            blockedAction = move.Id;
            castBlockedSince ??= now;
            if (now - castBlockedSince > CastBlockedLimit)
            {
                Services.Log.Information($"[Angler] {FishAccess.ActionName(move.Id)} unusable for {CastBlockedLimit.TotalSeconds:0} s (status {RodGame.Status(move.Id)})");
                BeginEnding(CatchEnd.CantCast);
                return;
            }
        }
        var target = TargetName();
        Status = move.Wait switch
        {
            RodWait.Window when s.Intuition => L($"Holding Fisher's Intuition until {target} bites ({Until(s.Window.OpensIn)})"),
            // The last catch for Fisher's Intuition waits until the intuition would last into the window.
            RodWait.Window when move.Fish != 0 && move.Fish != plan!.Target.ItemId => L($"Holding back the last {Name(move.Fish)} for Fisher's Intuition: {target} bites {Until(s.Window.OpensIn)}"),
            RodWait.Window => L($"Waiting for {target} to bite ({Until(s.Window.OpensIn)})"),
            RodWait.Predator => L($"Waiting for {Name(move.Fish)} to bite ({Until(s.PredatorWindow(move.Fish).OpensIn)}), caught first for Fisher's Intuition"),
            RodWait.Intuition => L("Waiting for Fisher's Intuition"),
            RodWait.Gp => L($"Waiting for GP for the lure ({s.Gp} GP)"),
            RodWait.Action when move.Id == FishingIds.Quit => L("Stowing the rod"),
            RodWait.Action when move.Id == FishingIds.Cast => L("Waiting until a cast is possible"),
            RodWait.Action when move.Id is FishingIds.Mooch or FishingIds.MoochII => L("Mooching"),
            _ when phase == RodPhase.LineOut => L($"Waiting for a bite ({s.SinceCast:0} s)"),
            _ => Status,
        };
    }

    /// <summary>"in 8 min", "in under a minute", "in 2 h 05 min" (a mooch chain's or a predator's window can be hours away).</summary>
    private static string Until(TimeSpan? opensIn)
    {
        if (opensIn is not { } t) return L("not soon");
        if (t < TimeSpan.FromMinutes(1)) return L("in under a minute");
        var minutes = (int)Math.Ceiling(t.TotalMinutes);
        return minutes < 60 ? L($"in {minutes} min") : L($"in {minutes / 60} h {minutes % 60:00} min");
    }

    private string CastStatus(uint fish, RodSnapshot s)
    {
        if (plan is { NeedsIntuition: true } p && !s.Intuition)
        {
            var have = p.Predators.Sum(r => Math.Min(r.Count, s.Caught(r.Fish.ItemId)));
            return L($"Casting for {Name(fish)}: Fisher's Intuition {have} of {p.Predators.Sum(r => r.Count)}");
        }
        return L($"Casting for {Name(fish)}");
    }

    /// <summary>A hook or Rest that waited out its delay: sent while the fish still bites (a Rest also while the line is out).</summary>
    private void RunScheduled((RodMove Move, DateTime At, DateTime Until) planned, RodPhase phase, DateTime now)
    {
        scheduled = null;
        var move = planned.Move;
        if (move.Kind == RodMoveKind.Hook)
        {
            if (phase != RodPhase.Bite) return;
            if (job?.Strategy?.CanHook(plan!, move.Fish) == false)
            {
                Status = L("Letting the bite go");
                return;
            }
            // The hookset (or the mission's action) may have become unusable meanwhile (GP, Patience ran out): plain Hook then.
            var id = ActionReady(move.Id) ? move.Id : FishingIds.Hook;
            if (ActionReady(id) && UseAction(id))
            {
                if (FishingIds.IsDutyAction(id)) Services.Log.Debug($"[Angler] Hooked with {FishAccess.ActionName(id)} ({DutyActions.Describe()})");
                return;
            }
        }
        else
        {
            if (phase is not (RodPhase.Bite or RodPhase.LineOut)) return;
            if (RodGame.Use(FishingIds.Rest)) return;
        }
        if (now < planned.Until) scheduled = (move, now + TimeSpan.FromMilliseconds(100), planned.Until);
    }

    /// <summary>Three bites in a row without a readable tug: the bite hook doesn't work with this game version.</summary>
    private void CountTug()
    {
        if (tug != Tug.Unknown)
        {
            unknownTugs = 0;
            return;
        }
        Services.Log.Warning($"[Angler] A bite without a readable tug at {(DateTime.UtcNow - castAt).TotalSeconds:0.0} s");
        if (++unknownTugs >= MaxUnknownTugs)
            Fail(L("Rod fishing can't read the bites (the bite animation hook isn't working; the game may have been updated)."));
    }

    /// <summary>A cast that didn't go out counts once toward <see cref="MaxFailedCasts"/> (the 4-second check doesn't count it again).</summary>
    private void CastDidntGoOut(string why)
    {
        Services.Log.Debug($"[Angler] Cast failed: {why}");
        ForgetPendingCast();
        // A fight stops every cast (LogMessage 1113); that says nothing about this stand.
        if (Services.Condition[ConditionFlag.InCombat]) return;
        if (++failedCasts >= MaxFailedCasts && ending == CatchEnd.None) BeginEnding(CatchEnd.CantCast);
    }

    /// <summary>A cast sent but not seen going out is dropped: its bite timer and the fish it would have mooched.</summary>
    private void ForgetPendingCast()
    {
        castSentUntil = null;
        castFromAction = false;
        moochedFish = 0;
    }

    /// <summary>Tells a worker that protects the player's own rod that this one is the session's, before the stance shows.</summary>
    private void ClaimRod(RodMove move, DateTime now)
    {
        if (move.TakesRodOut) job?.Ownership?.Issued(FishingGear.Rod, now);
    }

    private void Lock(DateTime now) => lockUntil = now + TimeSpan.FromMilliseconds(rng.Next(LockMin, LockMax + 1));

    private bool Cast(uint action)
    {
        pressingCast = true;
        try { return RodGame.Use(action); }
        finally { pressingCast = false; }
    }

    // ------------------------------------------------------------------ game events

    private void OnCastStarted(uint actionId)
    {
        // A queued repeat of the same press while the line is already going out doesn't start a new cast.
        var read = RodGame.Read();
        if (RodGame.Phase(read.State) is not (RodPhase.Ready or RodPhase.Idle)) return;
        var now = DateTime.UtcNow;
        if (Active && !pressingCast && job?.Ownership is { } owned)
        {
            owned.ManualCast(now);
            Stop(now: true);
        }
        // A mooch casts with the fish just landed, which leaves the bags. A cast with a swimbait selected goes
        // out with that fish (banked earlier: nothing more leaves the bags).
        if (actionId == FishingIds.Cast) StartCast(read.Swimbait, 0, now);
        else StartCast(lastCatch, lastCatch, now);
        castFromAction = true;
        castSentUntil = now + CastConfirm;
    }

    private void OnAnimation(Tug seen)
    {
        // Other animations reset the game's tug; the bite's own stays known until the next cast.
        if (seen != Tug.Unknown) tug = seen;
    }

    private void OnLanded(uint itemId, int amount, bool collectable, bool large, bool moochable, int size, int stars)
    {
        lastCatch = itemId;
        justCaught = true;
        if (!Active || plan == null || amount <= 0) return;
        if (!HasStatus(FishingIds.IntuitionStatus) && plan.Predators.Any(p => p.Fish.ItemId == itemId))
            progress[itemId] = progress.GetValueOrDefault(itemId) + amount;
        Services.Log.Debug($"[Angler] Landed {Name(itemId)} ({itemId}) x{amount}, size {size}, stars {stars}{(large ? " (large)" : "")}{(collectable ? " (collectable)" : "")}");
        Raise(new FishCatch(itemId, amount, collectable, large, moochable, size, stars));
    }

    private void OnMessage(RodMessage message)
    {
        if (!Active) return;
        switch (message)
        {
            case RodMessage.Wary:
                Services.Log.Information("[Angler] The fish became wary");
                BeginEnding(CatchEnd.Wary);
                break;
            case RodMessage.Amiss:
                Services.Log.Information("[Angler] The fish sense something amiss");
                BeginEnding(CatchEnd.Amiss);
                break;
            case RodMessage.NoBait:
                if (ending == CatchEnd.None) MissingBait = RodGame.Read().Bait is var bait and not 0 ? bait : job?.Bait ?? 0;
                BeginEnding(CatchEnd.NoBait);
                break;
            case RodMessage.NoFishHere:
                BeginEnding(CatchEnd.CantCast);
                break;
            case RodMessage.CastFailed:
                // Only for a cast still waiting to go out: one already counted (refused, or timed out) isn't counted again.
                if (castSentUntil != null) CastDidntGoOut(L("unable to fish at this time"));
                break;
            case RodMessage.BaitTooHigh:
                // The refused change leaves the old bait on the line: name the one that was being put on.
                var equipped = RodGame.Read().Bait;
                var tooHigh = baitTried != 0 && baitTried != equipped ? baitTried : equipped != 0 ? equipped : job?.Bait ?? 0;
                Fail(L($"Your Fisher level is too low for {Name(tooHigh)}."), fishOnly: true);
                break;
            case RodMessage.LureHit:
                // The lure's general success counts only when the lure fish's own line is unknown.
                if (!messages.KnowsLureFish) lureSuccess = true;
                break;
            case RodMessage.LureFish:
                lureSuccess = true;
                break;
        }
    }

    // ------------------------------------------------------------------ session state

    private bool Wire()
    {
        if (!wired)
        {
            wired = true;
            hooks.CastStarted += OnCastStarted;
            hooks.Animation += OnAnimation;
            hooks.Landed += OnLanded;
            messages.Seen += OnMessage;
            messages.Attach();
        }
        return hooks.Ensure();
    }

    private void ResetSession()
    {
        plan = null;
        ending = CatchEnd.None;
        endingSince = null;
        letGo = false;
        windowSeenOpen = false;
        progress.Clear();
        predatorsDoneAt = null;
        intuitionMisses = 0;
        castBlockedSince = null;
        blockedAction = 0;
        moochWaitSince = null;
        failedCasts = 0;
        unknownTugs = 0;
        baitTried = 0;
        baitTries = 0;
        swimbaitTries = 0;
        scheduled = null;
        lockUntil = DateTime.MinValue;
        nextDecision = DateTime.MinValue;
        promptWait.Reset();
        WaitingForWindow = false;
        WaitingForGp = false;
    }

    /// <summary>The session ends for this reason once the rod is in (the first reason wins unless forced).</summary>
    private void BeginEnding(CatchEnd reason, bool force = false)
    {
        if (reason == CatchEnd.None || ending != CatchEnd.None && !force) return;
        if (ending == CatchEnd.None) endingSince = DateTime.UtcNow;
        ending = reason;
        nextDecision = DateTime.MinValue;
    }

    /// <summary>A failure the run stops on; the rod is still reeled in and stowed first.</summary>
    private void Fail(string message, bool fishOnly = false)
    {
        if (Failure == null) FishOnly = fishOnly;
        Failure ??= message;
        Status = message;
        Services.Log.Warning($"[Angler] {message}");
        BeginEnding(CatchEnd.Stopped, true);
        letGo = true;
        scheduled = null;
    }

    private void End(CatchEnd reason)
    {
        Active = false;
        Signal = reason switch
        {
            CatchEnd.Done => AnglerSignal.Done,
            CatchEnd.Wary => AnglerSignal.Wary,
            CatchEnd.Amiss => AnglerSignal.Amiss,
            CatchEnd.NoBait => AnglerSignal.NoBait,
            CatchEnd.CantCast => AnglerSignal.CantCast,
            CatchEnd.WindowClosed => AnglerSignal.WindowClosed,
            CatchEnd.NoTargets => AnglerSignal.NoTargets,
            _ => AnglerSignal.Stopped,
        };
        WaitingForWindow = false;
        WaitingForGp = false;
        scheduled = null;
        if (Failure == null)
            Status = Signal switch
            {
                AnglerSignal.Done => L("Caught enough"),
                AnglerSignal.Wary => L("The fish became wary"),
                AnglerSignal.Amiss => L("The fish sense something amiss"),
                AnglerSignal.NoBait => L("Out of bait"),
                AnglerSignal.CantCast => L("Can't cast from here"),
                AnglerSignal.WindowClosed => L("The fish stopped biting"),
                AnglerSignal.NoTargets => L("Nothing left here counts for the mission"),
                _ => L("Stopped"),
            };
        Services.Log.Information($"[Angler] Session over: {Signal} after {Casts} casts");
    }

    // ------------------------------------------------------------------ helpers

    private static bool HasStatus(uint status)
        => Services.Objects.LocalPlayer?.StatusList.Any(s => s.StatusId == status) == true;

    private static HashSet<uint> LearnedActions(int level) => FisherActions.Where(id => FishAccess.Learned(id, level)).ToHashSet();

    /// <summary>The action can be used now: a mission's lent action through its duty action slot, a fisher action as such.</summary>
    private static bool ActionReady(uint id) => FishingIds.IsDutyAction(id) ? DutyActions.Ready(id) : RodGame.Ready(id);

    /// <summary>Uses a fisher action, or a mission's lent action through its duty action slot. True when it went off.</summary>
    private static bool UseAction(uint id) => FishingIds.IsDutyAction(id) ? DutyActions.Use(id) : RodGame.Use(id);

    /// <summary>What the session fishes for, for the status line and the log: the target's name, or the mission's fish.</summary>
    private string TargetName() => job?.Mission != null ? L("the mission's fish") : Name(job?.Target.ItemId ?? 0);

    private static string Name(uint item)
    {
        if (item == 0) return L("no bait");
        var name = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(item)?.Name.ExtractText();
        return string.IsNullOrEmpty(name) ? L($"item {item}") : name;
    }

    private static string Describe(CatchProblem problem, AnglerJob job)
    {
        var target = Name(job.Target.ItemId);
        var spot = job.Spot.Name.Length > 0 ? job.Spot.Name : L("this fishing hole");
        if (job.Mission != null)
            return problem.Kind switch
            {
                CatchProblemKind.NoBait => L("The mission hands out no bait, and none is known for its fish."),
                CatchProblemKind.MissingAction => L($"The mission needs {FishAccess.ActionName(problem.Action)}, which this Fisher hasn't learned yet."),
                _ => L("None of the mission's fish can be fished for here."),
            };
        return problem.Kind switch
        {
            CatchProblemKind.Spear => L($"{Name(problem.Item)} is caught by spearfishing, not with a rod."),
            CatchProblemKind.Ocean => L($"{Name(problem.Item)} is only caught on ocean fishing voyages."),
            CatchProblemKind.NoBait => L($"No bait is known for {Name(problem.Item)}."),
            CatchProblemKind.UnknownFish => L($"{Name(problem.Item)} is missing from the fish data, so {target} can't be fished for."),
            CatchProblemKind.MissingAction => L($"Catching {Name(problem.Item)} needs {FishAccess.ActionName(problem.Action)}, which this Fisher hasn't learned yet."),
            CatchProblemKind.NestedIntuition => L($"{Name(problem.Item)} needs Fisher's Intuition of its own, so {target} can't be fished for."),
            CatchProblemKind.NotAtSpot => L($"{Name(problem.Item)} doesn't bite at {spot}, so Fisher's Intuition for {target} can't be built there."),
            _ => L($"{target} can't be fished for."),
        };
    }
}
