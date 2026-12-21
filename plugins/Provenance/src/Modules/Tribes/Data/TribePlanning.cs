using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Game.Quests;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Quests;
using Provenance.Modules.Tribes.Game;
using Provenance.Modules.Tribes.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Tribes.Data;

/// <summary>Where the crystals for the day's plan come from: how many it may use, how many are on hand, how many the retainers hold.</summary>
/// <param name="OnHand">In the bags and the crystal bag.</param>
/// <param name="Retainers">With the retainers, as last seen (0 when retainers aren't counted, Settings).</param>
public readonly record struct CrystalNeed(uint ItemId, int Needed, int OnHand, int Retainers)
{
    public int Short => Math.Max(0, Needed - OnHand);
    /// <summary>Still short after what the retainers hold: the run gathers it, or leaves quests out.</summary>
    public int ToGather => Math.Max(0, Needed - OnHand - Retainers);
}

/// <summary>
/// The day's allied society plan from the game's state and the Tribes settings (<see cref="TribePlanner"/>), and where
/// its crystals come from. Rebuilt at most once a second for the pages; the run builds its own with what it gave up on.
/// </summary>
internal sealed class TribePlanning
{
    private readonly CoreContext core;
    private readonly TribesModule module;
    private TribePlan cached = TribePlan.Empty;
    private DateTime builtAt;

    public TribePlanning(CoreContext core, TribesModule module)
    {
        this.core = core;
        this.module = module;
    }

    private TribeSettings Settings => core.Config.Tribes;

    /// <summary>The plan, rebuilt at most once a second.</summary>
    public TribePlan Current
    {
        get
        {
            if (DateTime.UtcNow - builtAt < TimeSpan.FromSeconds(1)) return cached;
            builtAt = DateTime.UtcNow;
            cached = Build();
            return cached;
        }
    }

    /// <summary>
    /// Builds the plan from the current journal. The running expedition passes the quests and givers it has
    /// skipped, records the current class and checks live objectives. Other callers get a preview.
    /// </summary>
    public TribePlan Build(IReadOnlyDictionary<uint, string>? excluded = null, IReadOnlyDictionary<uint, string>? excludedGivers = null,
        IReadOnlyDictionary<uint, string>? excludedCarryovers = null, IReadOnlySet<uint>? goOnWithout = null)
    {
        // A plan made while no run goes (the pages', and the one a run starts from) ends the last run's history.
        if (!Running) history.RunOver();
        if (core.Plans.Catalog is not { } catalog || catalog.Tribes() is not { Tribes.Count: > 0 } data || !Game.Tribes.Ready) return TribePlan.Empty;
        try
        {
            var accepted = Game.Tribes.Accepted(data);
            var slots = Game.Tribes.DailySlots();
            var who = excluded != null && Running ? Record() : Who();
            return TribePlanner.Plan(new TribePlanInput
            {
                Days = data.Tribes.Select(t => Game.Tribes.Today(data, t, accepted, slots)).ToList(),
                Accepted = accepted,
                Allowances = Game.Tribes.AllowancesLeft,
                Goal = Settings.Goal,
                LeftOut = Settings.LeftOut,
                LeaveOutSay = Settings.LeaveOutSay,
                Classes = who.All,
                CurrentJob = who.Current,
                CombatJob = who.CombatJob,
                ClassHistory = who.History,
                Territory = Services.ClientState.TerritoryType,
                Owns = Game.Tribes.Owns,
                ItemName = catalog.ItemName,
                ItemNamePlural = catalog.ItemNamePlural,
                ClassName = ClassJobs.Abbreviation,
                CraftsLeft = a => CraftsLeft(a, forRun: excluded != null),
                Excluded = excluded ?? new Dictionary<uint, string>(),
                ExcludedCarryovers = excludedCarryovers ?? new Dictionary<uint, string>(),
                ExcludedGivers = excludedGivers ?? new Dictionary<uint, string>(),
                GoOnWithout = goOnWithout ?? new HashSet<uint>(),
            });
        }
        // The run's own planning throws: an empty plan would end the run as done, so its tick stops it with the reason.
        catch (Exception e) when (excluded == null)
        {
            Services.Log.Warning(e, "Planning the allied society dailies failed");
            return TribePlan.Empty with { Blocked = L($"Something went wrong: {e.Message}") };
        }
    }

    /// <summary>
    /// The classes that were on when the run planned, since it started. A plan made while no run goes ends it, and a
    /// run's start always makes one (<c>TribeRun.Start</c>), so the next run's first planning starts the list anew.
    /// </summary>
    private readonly ClassHistory history = new();

    private bool Running => module.Loop is { Active: true };

    /// <summary>
    /// The player's classes as the choice of one for a quest sees them (<see cref="Game.Tribes.Who"/>), with the classes the
    /// run that's going has planned on (none outside a run). Only a look: nothing is noted here, so the page, which
    /// asks twice a second, doesn't put whatever class is on into the run's history.
    /// </summary>
    public PlayerClasses Who() => Game.Tribes.Who(core.Config) with { History = history.Seen(Running) };

    /// <summary>
    /// <see cref="Who"/> for the run's planning, which also notes the class that's on. The run changes class from visit
    /// to visit and plans again after each; without the classes it planned on before, a crafter's dailies would move
    /// to the best-geared crafter once a battle society's visit put the combat job on (and the crystals fetched before
    /// the tour would be another recipe's), and a combat job that was on at the start would no longer take the battle
    /// dailies after a crafter's visit.
    /// </summary>
    private PlayerClasses Record()
    {
        var who = Game.Tribes.Who(core.Config);
        who = who with { History = history.Note(who.Current) };
        Note(who);
        return who;
    }

    private string noted = "";

    /// <summary>
    /// While the run goes: what the class choice went by, to the debug log whenever it changes (the class on, the
    /// classes it has been on, the Monster drops job, and the combat jobs it could fight on).
    /// </summary>
    private void Note(PlayerClasses who)
    {
        static string Yes(bool b) => b ? "yes" : "no";
        var picked = who.CombatJob == 0 ? "none"
            : who.Of(who.CombatJob) is { } c ? $"{ClassJobs.Abbreviation(c.ClassJob)} (level {c.Level}, gearset {Yes(c.HasGearset)}, combo {Yes(c.Fights)})"
            : $"{who.CombatJob} (not a combat job of this character)";
        var text = $"classes: on {ClassJobs.Abbreviation(who.Current)}, been on [{string.Join(", ", who.History.Select(ClassJobs.Abbreviation))}], Monster drops job {picked}, "
                   + $"combat jobs with a combo [{string.Join(", ", who.All.Where(x => x.Fights && x.Level > 0).Select(x => $"{ClassJobs.Abbreviation(x.ClassJob)} {x.Level}{(x.HasGearset ? "" : " no gearset")}"))}]";
        if (text == noted) return;
        noted = text;
        DebugLog.Write("tribes", text);
    }

    /// <summary>
    /// An accepted daily ready to hand in needs no more crafts. Some dailies still craft at their report sequence:
    /// the run checks their live objectives and waits if an older daily's objectives haven't loaded.
    /// Otherwise each material in the bags covers one craft, up to the usual estimate when none are held yet.
    /// </summary>
    private static int? CraftsLeft(AcceptedTribeQuest a, bool forRun)
    {
        if (a.Sequence == 255)
        {
            var script = QuestSteps.Script(a.Quest.RowId);
            if (script != null && StepRules.ReportOnly(script, a.Sequence, a.AcceptClassJob)) return 0;
            if (forRun)
            {
                var left = script == null ? null : TribePlanner.CraftsAtReport(script, QuestSteps.Snapshot(script));
                if (left.HasValue || a.Leftover) return left;
            }
        }
        return a.Quest.Craft is { Materials: not 0 } c && QuestSteps.ItemCount(c.Materials) is > 0 and var n ? n : QuestCraft.MostCrafts;
    }

    private (TribePlan Plan, DateTime At, List<CrystalNeed> Needs)? shown;

    /// <summary>
    /// <see cref="Crystals"/> for the pages, which draw every frame: worked out again at most once a second, or when the
    /// plan changes (the retainer totals and the bag counts aren't free).
    /// </summary>
    public List<CrystalNeed> CrystalsShown(TribePlan plan)
    {
        if (shown is { } c && ReferenceEquals(c.Plan, plan) && DateTime.UtcNow - c.At < TimeSpan.FromSeconds(1)) return c.Needs;
        var needs = Crystals(plan);
        shown = (plan, DateTime.UtcNow, needs);
        return needs;
    }

    /// <summary>The crystals a plan may use, with what's on hand and what the retainers hold, read now.</summary>
    public List<CrystalNeed> Crystals(TribePlan plan)
    {
        var retainers = core.Config.Stock.Retainers ? RetainerCache.Totals(core.Config) : new Dictionary<uint, int>();
        return plan.Crystals().OrderBy(kv => kv.Key)
            .Select(kv => new CrystalNeed(kv.Key, kv.Value, Game.Tribes.OnHand(kv.Key), retainers.GetValueOrDefault(kv.Key)))
            .ToList();
    }
}
