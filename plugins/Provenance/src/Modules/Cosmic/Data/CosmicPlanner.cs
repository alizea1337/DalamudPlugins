using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Provenance.Core;
using Provenance.Core.Game;
using Provenance.Core.Logic.Crafting;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Cosmic.Game;
using Provenance.Modules.Cosmic.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Cosmic.Data;

/// <param name="ToGoal">Time left to the goal at the best class's pace; null when the goal has no end or nothing can be done.</param>
/// <param name="Settled">The rotations are worked out (or the time for it is up): the ranking holds until something changes.</param>
/// <param name="SecondsLeft">While working out: how long until the best found so far is taken.</param>
/// <param name="Order">For the tool and class score goals: every ticked class with its weight, progress and why it waits.</param>
/// <param name="Focus">For those goals: the class worked on next (its plan is the only one in <paramref name="Classes"/>), or null.</param>
internal sealed record CosmicPlan(Planet? Planet, IReadOnlyList<CosmicClassPlan> Classes, double CreditsPerHour, TimeSpan? ToGoal,
    int CreditsNeeded, string? Problem, bool RanksKnown, bool Settled = true, double SecondsLeft = 0,
    IReadOnlyList<WeightedClass>? Order = null, uint? Focus = null)
{
    public int Judged => Classes.Sum(c => c.Judged);
    public int Total => Classes.Sum(c => c.Total);

    public CosmicClassPlan? Best => Classes.Where(c => c.Ranking.Best != null).MaxBy(c => c.Ranking.Best!.ValuePerHour);

    /// <summary>Every ticked class reached the tool or score target.</summary>
    public bool AllDone => Order is { Count: > 0 } o && o.All(c => c.Done);
}

/// <summary>
/// Works out the Cosmic Exploration plan: per ticked crafter, the missions it can open on the planet, judged with
/// Raphael on its gearset's stats (no lucky procs), ranked by Cosmocredits per hour. Rotations are cached, so asking
/// again is cheap; the plan is rebuilt at most once a second.
/// </summary>
internal sealed class CosmicPlanner
{
    /// <summary>Missions judged per class at first (the best-paying ones); more when none of them reaches silver, up to <see cref="JudgeMost"/>.</summary>
    private const int JudgeFirst = 8;
    private const int JudgeMost = 24;

    private readonly CoreContext core;
    private readonly CosmicToolJournal toolJournal;
    private CosmicPlan? last;
    /// <summary>What the kept ranking was worked out for (planet, crafters, their levels and stats, food), when it started, and the ranking itself.</summary>
    private string? frozenKey;
    private DateTime planningSince;
    private List<CosmicClassPlan>? frozen;

    /// <summary>The loading screen shows at least until then after "Work it out again", so the click is seen even when every rotation is known.</summary>
    private DateTime showPlanningUntil;

    /// <summary>When the plan shown was worked out (it settled).</summary>
    public DateTime WorkedOutAt { get; private set; }

    /// <summary>Works the plan out again (the "Work it out again" link).</summary>
    public void Replan()
    {
        frozenKey = null;
        judgeLimit.Clear();
        // A solver that failed (a timeout, an internal error) is asked again; "no rotation" verdicts stay as they are.
        foreach (var request in solverFailed.Values) core.Raphael.ForgetFailure(request);
        solverFailed.Clear();
        last = null;
        showPlanningUntil = DateTime.UtcNow.AddSeconds(1.2);
    }
    private DateTime builtAt;
    private readonly Dictionary<uint, int> judgeLimit = new();
    /// <summary>Judgements the solver failed on for its own reasons (not "no rotation"), forgotten by <see cref="Replan"/>.</summary>
    private readonly Dictionary<string, RaphaelRequest> solverFailed = new();

    public CosmicPlanner(CoreContext core, CosmicToolJournal toolJournal)
        => (this.core, this.toolJournal) = (core, toolJournal);

    public int? ToolStage(uint job) => Services.Framework.IsInFrameworkUpdateThread
        ? CosmicResearch.Tool(job)?.Held : toolJournal.Reading(job).Record?.Tool?.Held;

    private static readonly uint[] Currencies = Planets.All.SelectMany(p => new[] { p.CreditItem(), p.Dronebit(), p.ExplorationToken() })
        .Append(Planets.Cosmocredit).Where(id => id != 0).Distinct().ToArray();
    private sealed record CharacterStats(int[] Levels, Dictionary<uint, int> Balances);
    private CharacterStats? characterStats;
    private ulong character;
    public ulong CurrentCharacter => character;
    public ArtifactModule? LaunchToCheck { get; private set; }
    private DateTime nextRead;
    private const int PreviewRequested = 1, HintsRequested = 2;
    private int previewRequests;
    private sealed record Preview(CosmicGoal Goal, CosmicPlan Plan);
    private volatile Preview? classPreview;
    private volatile MissionSelectionSnapshot? selectionSnapshot;
    private int selectionRequested;
    private DateTime nextSelectionRead;

    public MissionSelectionSnapshot? RequestSelection()
    {
        Interlocked.Exchange(ref selectionRequested, 1);
        var snapshot = selectionSnapshot;
        return snapshot?.PlanetSetting == core.Config.Cosmic.Planet ? snapshot : null;
    }

    public void ObserveSelection()
    {
        var requested = Interlocked.Exchange(ref selectionRequested, 0) != 0;
        var prior = selectionSnapshot;
        if (!requested && prior == null) return;
        if (character == 0 || StellarPlayer.LoggedOut || !StellarPlayer.PlayerLoaded) { selectionSnapshot = null; return; }
        var territory = Services.ClientState.TerritoryType;
        var planetSetting = core.Config.Cosmic.Planet;
        var known = Game.Cosmic.CurrentPlanet.HasValue && Game.Cosmic.MissionReadable;
        if (prior != null && !prior.Matches(character, territory, planetSetting, known))
        {
            selectionSnapshot = null;
            nextSelectionRead = default;
        }
        var now = DateTime.UtcNow;
        if (!requested || now < nextSelectionRead) return;
        nextSelectionRead = now.AddSeconds(1);
        selectionSnapshot = core.Plans.Catalog is { } catalog && TargetPlanet(planetSetting) is { } planet
            ? MissionSelectionSnapshot.Capture(character, territory, planetSetting, planet, known, catalog.Cosmic().Missions,
                id => (Game.Cosmic.Completed(id), Game.Cosmic.Golded(id)), core.Config.Cosmic.Selection.MasteryHistory)
            : null;
    }

    // Drawing only asks for a preview. Plan() may read live research and must run on the framework thread.
    public CosmicPlan? RequestClassPreview(bool hints = false)
    {
        Interlocked.Or(ref previewRequests, hints ? HintsRequested : PreviewRequested);
        var preview = classPreview;
        return preview?.Goal == core.Config.Cosmic.Goal ? preview.Plan : null;
    }

    public void ObserveClassPreview(bool liveTools)
    {
        var requests = Interlocked.Exchange(ref previewRequests, 0);
        if (requests == 0 && classPreview == null) return;
        var goal = core.Config.Cosmic.Goal;
        if (character == 0 || goal == CosmicGoal.Tools && !liveTools || !StellarPlayer.PlayerLoaded || StellarPlayer.LoggedOut)
        {
            classPreview = null;
            return;
        }
        if (classPreview?.Goal != goal) classPreview = null;
        if (requests != 0)
            classPreview = new(goal, Plan(fresh: classPreview == null, hints: (requests & HintsRequested) != 0));
    }

    public void ObserveCharacter()
    {
        var who = Services.ClientState.IsLoggedIn && Services.PlayerState.IsLoaded ? Services.PlayerState.ContentId : 0;
        if (who != character)
        {
            characterStats = null;
            classPreview = null;
            selectionSnapshot = null;
            nextSelectionRead = default;
            LaunchToCheck = null;
            character = who;
            frozenKey = null;
            last = null;
            nextRead = default;
        }
        var now = DateTime.UtcNow;
        if (who == 0 || now < nextRead) return;
        var levels = new int[19];
        for (uint job = 8; job <= 18; job++) levels[job] = GameState.JobLevel(job);
        characterStats = new(levels, Currencies.ToDictionary(id => id, GameState.CurrencyCount));
        LaunchToCheck = core.Config.Cosmic.ArtifactModules?.Find(m => m.Owner == who && m.NeedsReview &&
            core.Plans.Catalog?.Cosmic().Shop.Any(i => i.ItemId == m.Item && i.Dronebits && i.Planet == Game.Cosmic.CurrentPlanet) == true);
        nextRead = now.AddSeconds(1);
    }

    public int LevelOf(uint job) => job is < 8 or > 18 ? 0 : Services.Framework.IsInFrameworkUpdateThread
        ? GameState.JobLevel(job) : characterStats?.Levels[job] ?? 0;

    public int Currency(uint item) => Services.Framework.IsInFrameworkUpdateThread
        ? GameState.CurrencyCount(item) : characterStats?.Balances.GetValueOrDefault(item) ?? 0;

    /// <summary>
    /// Classes the run rests for a while, with why: their board offered nothing the goal needs a few times running, or
    /// nothing they reliably reach silver on. They get another look once another class has done a mission.
    /// </summary>
    public Dictionary<uint, string> Resting { get; } = new();

    /// <summary>Classes set aside for the rest of the run, with why (their tool upgrade didn't go through, or went wrong after it).</summary>
    public Dictionary<uint, string> Barred { get; } = new();

    /// <summary>Planets a class reached nothing on with its gear this run: the tool goal looks elsewhere for it.</summary>
    public HashSet<(uint ClassJob, Planet Planet)> Avoid { get; } = new();

    /// <summary>What a run noted about its classes, cleared when it starts and ends.</summary>
    public void ClearRunState()
    {
        Resting.Clear();
        Barred.Clear();
        Avoid.Clear();
    }

    /// <summary>The tool and class score goals: one class at a time, by weight and progress.</summary>
    public static bool ByClass(CosmicGoal goal) => goal is CosmicGoal.Tools or CosmicGoal.ClassScore or CosmicGoal.ClassLevel;

    /// <summary>The planet the loop works on: the one picked, else the one you're on, else the newest unlocked.</summary>
    public static Planet? TargetPlanet(CosmicSettings s) => TargetPlanet(s.Planet);

    private static Planet? TargetPlanet(int chosen)
    {
        if (chosen is >= 0 and <= 3) return (Planet)chosen;
        return Game.Cosmic.CurrentPlanet ?? Game.Cosmic.Newest;
    }

    private bool lastWithHints;
    private CosmicGoal lastGoal;

    /// <param name="fresh">Rebuild now rather than within the second.</param>
    /// <param name="hints">Also work out the food and medicine suggestions (the Plan page; they cost rotations of their own).</param>
    public CosmicPlan Plan(bool fresh = false, bool hints = false)
    {
        if (!fresh && lastGoal == core.Config.Cosmic.Goal && last != null && DateTime.UtcNow - builtAt < TimeSpan.FromSeconds(1) && (lastWithHints || !hints)) return last;
        builtAt = DateTime.UtcNow;
        lastGoal = core.Config.Cosmic.Goal;
        lastWithHints = hints;
        last = Build(hints);
        return last;
    }

    /// <summary>Missions of a rank a class has done (or golded), counted once per plan.</summary>
    private readonly Dictionary<(uint, MissionRank, bool), int> counts = new();

    private CosmicPlan Build(bool withHints)
    {
        counts.Clear();
        var s = core.Config.Cosmic;
        var catalog = core.Plans.Catalog;
        var planet = TargetPlanet(s);
        if (s.Goal == CosmicGoal.ShoppingList && Game.Cosmic.CurrentPlanet is { } shoppingHere) planet = shoppingHere;
        var ranksKnown = Game.Cosmic.Loaded;
        if (catalog == null) return new CosmicPlan(planet, Array.Empty<CosmicClassPlan>(), 0, null, 0, L("Reading the game data…"), ranksKnown);
        if (planet == null)
            return new CosmicPlan(null, Array.Empty<CosmicClassPlan>(), 0, null, 0,
                L($"Cosmic Exploration isn't open yet: it starts with the quest \"{Game.Cosmic.UnlockQuestName(Planet.SinusArdorum)}\" in Old Sharlayan."), ranksKnown);
        // Raphael judges the crafting missions (two-class ones too); miners' and botanists' own missions do without it.
        if (Raphael.ExecutablePath() == null && s.Classes.Any(c => c is >= 8 and <= 15))
            return new CosmicPlan(planet, Array.Empty<CosmicClassPlan>(), 0, null, 0, L("Provenance's crafting solver (raphael-cli.exe) is missing next to it, so missions can't be worked out. Reinstalling Provenance brings it back."), ranksKnown);

        // The tool and class score goals: the class and planet first, then that class's missions by what they bring.
        IReadOnlyList<WeightedClass>? order = null;
        uint? focus = null;
        if (ByClass(s.Goal))
        {
            var pick = PickClass(s, catalog.Cosmic());
            order = pick.Order;
            if (pick.Next is not { } next || pick.Planet is not { } where)
            {
                var problem = order.Count == 0 ? L("Tick at least one class.") : order.All(c => c.Done) ? null
                    : string.Join(" ", order.Where(c => !c.Done && c.Blocked != null).Select(c => L($"{JobName(c.ClassJob)}: {c.Blocked}.")));
                return new CosmicPlan(planet, Array.Empty<CosmicClassPlan>(), 0, null, 0, problem, ranksKnown, Order: order);
            }
            focus = next.ClassJob;
            planet = where;
        }

        // The ranking is worked out once (up to Raphael.ThinkSeconds) and then kept until what it depends on changes, so it doesn't
        // jump around while late rotations come in.
        var key = Key(s, planet.Value, focus);
        if (key != frozenKey)
        {
            frozenKey = key;
            frozen = null;
            planningSince = DateTime.UtcNow;
        }
        List<CosmicClassPlan> classes;
        var settled = true;
        if (frozen != null)
        {
            classes = frozen;
            // A crafter frozen without a mission, still being worked out (or just widened): keep at it.
            for (var i = 0; i < classes.Count; i++)
                if (classes[i] is { Pending: true, Ranking.Best: null } stuck)
                    classes[i] = PlanFor(catalog.Cosmic(), planet.Value, stuck.ClassJob, ranksKnown,
                        focus != null || stuck.ClassJob < 16 ? Worth(s, catalog.Cosmic(), stuck.ClassJob) : null, focus != null);
        }
        else
        {
            classes = focus is { } only
                ? new List<CosmicClassPlan> { PlanFor(catalog.Cosmic(), planet.Value, only, ranksKnown, Worth(s, catalog.Cosmic(), only), true) }
                : s.Classes.Where(c => c is >= 8 and <= 18).Distinct().Select(c => PlanFor(catalog.Cosmic(), planet.Value, c, ranksKnown, null, false)).ToList();
            var elapsed = (DateTime.UtcNow - planningSince).TotalSeconds;
            settled = !classes.Any(c => c.Pending) && DateTime.UtcNow >= showPlanningUntil || elapsed >= Raphael.ThinkSeconds;
            if (settled)
            {
                frozen = classes;
                WorkedOutAt = DateTime.Now;
            }
        }
        var secondsLeft = settled ? 0 : Math.Max(0, Raphael.ThinkSeconds - (DateTime.UtcNow - planningSince).TotalSeconds);
        var best = classes.Where(c => c.Ranking.Best != null).Select(c => c.Ranking.Best!.ValuePerHour).DefaultIfEmpty(0).Max();
        var needed = CreditsNeeded(s, catalog.Cosmic());
        var localCurrency = ShoppingNeedsLocalCurrency(catalog.Cosmic(), planet.Value);
        if (localCurrency)
        {
            var currency = ShoppingCurrency(s, catalog.Cosmic(), planet.Value);
            needed = Math.Max(0, CostIn(s, catalog.Cosmic(), currency) - Currency(currency));
        }
        if (s.Goal == CosmicGoal.ClassScore && focus is { } scored && CosmicResearch.Score(scored) is >= 0 and var have)
            needed = (int)Math.Max(0, s.ScoreTarget - have);
        TimeSpan? toGoal = null;
        if (best > 0)
        {
            if (needed > 0) toGoal = TimeSpan.FromHours(needed / best);
            else if (s.Goal == CosmicGoal.UntilStopped && s.TimeLimitMinutes > 0) toGoal = TimeSpan.FromMinutes(s.TimeLimitMinutes);
            if (toGoal is { } t && s.TimeLimitMinutes > 0 && t.TotalMinutes > s.TimeLimitMinutes) toGoal = TimeSpan.FromMinutes(s.TimeLimitMinutes);
        }
        // The food suggestion is worked out in Cosmocredits: not for the tool and score goals.
        var ranked = CosmicClassPlan.Ranked(classes, withHints && !ByClass(s.Goal) && !localCurrency ? c => HintFor(c, needed, s) : null);
        return new CosmicPlan(planet, ranked, best, toGoal, needed, null, ranksKnown,
            settled, secondsLeft, order, focus);
    }

    /// <summary>Everything the ranking depends on: planet, crafters, their levels and stats, the food in use, and for the tool goal the class's research.</summary>
    private string Key(CosmicSettings s, Planet planet, uint? focus)
    {
        var profile = core.Plans.Profile;
        var jobs = string.Join(";", s.Classes.OrderBy(c => c).Select(c => profile?.Job(c) is { } j ? $"{c}:{j.Level}:{string.Join(",", j.Stats)}" : c.ToString()));
        var goal = s.Goal == CosmicGoal.ShoppingList && core.Plans.Catalog is { } catalog
            ? $"shopping:{ShoppingCurrency(s, catalog.Cosmic(), planet)}" : "";
        if (s.Goal == CosmicGoal.SelectedMissions && core.Plans.Catalog is { } selected)
            goal = $"selected:{string.Join(",", s.Classes.OrderBy(c => c).SelectMany(c => SelectedMasters(s, selected.Cosmic(), planet, c)))}";
        if (focus is { } f)
        {
            var research = s.Goal == CosmicGoal.Tools && CosmicResearch.Tool(f) is { } t ? $"{t.Held}:{string.Join(",", t.Current)}:{s.ToolTarget}" : "";
            goal = $"{s.Goal}:{f}:{research}:{s.LevelTarget}:{LevelOf(f)}";
        }
        return $"{planet}|{jobs}|{InUse(core)}|{s.Extras}|{s.NoExMissions}|{Game.Cosmic.Loaded}|{s.Records.Values.Sum(r => r.Total + r.GoldMisses)}|{goal}|{Game.Cosmic.GoldStreak}|{s.BoonSeen.Values.Sum()}|{s.GatherAttempts.Values.Sum()}";
    }

    /// <summary>
    /// What a run of a mission at a tier is worth to the goal, for a class: useful research, class score, or Cosmocredits
    /// with the gold count in mind (<paramref name="among"/>: the missions in the running, for what the next class A gold
    /// would earn). Null: plain Cosmocredits.
    /// </summary>
    public Func<CosmicMission, Tier, MissionRecord?, double>? Worth(CosmicSettings s, CosmicData data, uint classJob, IReadOnlyCollection<CosmicMission>? among = null)
    {
        if (s.Goal == CosmicGoal.ClassLevel)
        {
            var level = LevelOf(classJob);
            return (m, tier, _) => CosmicGoals.ExperienceWeight(m.Reward.ExperienceModifiers, level, tier);
        }
        if (s.Goal == CosmicGoal.ShoppingList && (Game.Cosmic.CurrentPlanet ?? TargetPlanet(s)) is { } planet)
        {
            var currency = ShoppingCurrency(s, data, planet);
            if (currency != 0 && currency == planet.ExplorationToken()) return (m, tier, _) => CosmicGoals.TokenYield(m.Reward, currency, tier);
            if (currency != 0 && currency == planet.Dronebit())
                return (m, tier, _) => tier == Tier.Gold && CosmicPicker.KeepsStreak(m.Rank) ? Math.Max(1, m.Reward.Dronebits) : 0;
        }
        if (!ByClass(s.Goal))
        {
            var streak = Game.Cosmic.GoldStreak;
            if (streak < 0 || among == null) return null;
            var bestA = among.Where(m => CosmicPicker.KeepsStreak(m.Rank)).Select(m => CosmicPicker.Credits(m, Tier.Gold, Record(m.Id))).DefaultIfEmpty(0).Max();
            return (m, tier, record) => CosmicPicker.CreditsWithStreak(m, tier, record, streak, bestA);
        }
        // A mission not in the score table counts for a token amount: taken only when nothing measured is there, so it gets measured.
        if (s.Goal == CosmicGoal.ClassScore) return (m, tier, record) => Math.Max(CosmicPicker.Score(m, tier, record), 0.01);
        if (s.Goal == CosmicGoal.Tools && data.Tools is { } table && CosmicResearch.Tool(classJob) is { } tool)
        {
            var target = Math.Clamp(s.ToolTarget, 0, CosmicTools.FinalStage);
            return (m, tier, _) => CosmicTools.Useful(tool, table, target, m.Reward.Research, CosmicPicker.Multiplier(tier));
        }
        return null;
    }

    /// <summary>
    /// The tool and class score goals' choice: every ticked class with its weight, progress and why it waits, the one
    /// to work on next (highest weight, furthest behind), and the open planet whose missions pay it the most.
    /// </summary>
    public (IReadOnlyList<WeightedClass> Order, WeightedClass? Next, Planet? Planet) PickClass(CosmicSettings s, CosmicData data)
    {
        var tools = s.Goal == CosmicGoal.Tools;
        var target = Math.Clamp(s.ToolTarget, 0, CosmicTools.FinalStage);
        var open = Planets.All.Where(Game.Cosmic.Unlocked).ToList();
        var here = Game.Cosmic.CurrentPlanet;
        var planets = new Dictionary<uint, Planet>();
        var order = new List<WeightedClass>();
        foreach (var c in s.Classes.Where(c => c is >= 8 and <= 18).Distinct().OrderBy(c => c))
        {
            string? blocked = null;
            long progress;
            bool done;
            if (tools)
            {
                var tool = CosmicResearch.Tool(c);
                progress = tool?.Held ?? -1;
                done = tool != null && tool.Held >= target;
                if (tool == null) blocked = CosmicResearch.Loaded ? L("has no cosmic tool yet") : L("its tool shows once you're on a Cosmic Exploration planet");
                else if (!done && data.Tools is { } table)
                {
                    var complete = Enumerable.Range(0, CosmicTools.Types).All(i => tool.Have(i) >= table.Required(tool.Held + 1, i));
                    if (complete && tool.Held >= tool.Unlocked) blocked = L("has the research for its next tool, which a later planet opens");
                    else if (complete && !s.UpgradeTools) blocked = L("has the research for its next tool: upgrade it at Researchingway");
                }
            }
            else if (s.Goal == CosmicGoal.ClassLevel)
            {
                var entry = CosmicGoals.Level(c, s.Weight(c), LevelOf(c), s.LevelTarget);
                (progress, done, blocked) = (entry.Progress, entry.Done, entry.Blocked);
            }
            else
            {
                progress = CosmicResearch.Score(c);
                done = progress >= s.ScoreTarget;
                if (progress < 0) blocked = L("its score shows once you're on a Cosmic Exploration planet");
            }
            if (!done && blocked == null && Barred.TryGetValue(c, out var barred)) blocked = barred;
            if (!done && blocked == null && Resting.TryGetValue(c, out var resting)) blocked = resting;
            if (!done && blocked == null)
            {
                if (tools)
                {
                    blocked = BestPlanetFor(data, c, open, here, target, out var p);
                    if (blocked == null) planets[c] = p;
                }
                else if (TargetPlanet(s) is { } p) planets[c] = p;
                else blocked = L("no planet is open");
            }
            order.Add(new WeightedClass(c, s.Weight(c), progress, done, blocked));
        }
        var next = CosmicTools.Next(order);
        return (order, next, next != null && planets.TryGetValue(next.ClassJob, out var planet) ? planet : null);
    }

    /// <summary>
    /// The open planet whose missions pay a class the most useful research (staying put unless another pays clearly
    /// more): null when there is one, else why none does.
    /// </summary>
    private string? BestPlanetFor(CosmicData data, uint classJob, List<Planet> open, Planet? here, int target, out Planet planet)
    {
        planet = here ?? Planet.SinusArdorum;
        if (data.Tools is null) return L("the cosmic tools couldn't be read from the game data");
        if (CosmicResearch.Tool(classJob) is not { } tool) return L("its tool isn't known yet");
        var table = data.Tools;
        var level = core.Plans.Profile?.Job(classJob)?.Level ?? 0;
        var value = new Dictionary<Planet, double>();
        var avoided = false;
        foreach (var p in open)
        {
            // Nothing reached silver there with this gear earlier in the run: another planet for this class.
            if (Avoid.Contains((classJob, p))) { avoided = true; continue; }
            value[p] = Candidates(data, p, classJob, level, Game.Cosmic.Loaded, out _)
                .Select(m => CosmicTools.Useful(tool, table, target, m.Reward.Research, CosmicPicker.Multiplier(Tier.Gold)))
                .DefaultIfEmpty(0).Max();
        }
        if (CosmicTools.BestPlanet(here, value) is { } best) { planet = best; return null; }
        if (avoided) return L("where missions pay the research it still needs, none reaches silver with its gear");
        var missing = Enumerable.Range(0, CosmicTools.Types).Where(i => CosmicTools.Missing(tool, table, i) > 0).Select(i => CosmicTools.Numeral(i + 1)).ToList();
        var types = string.Join(", ", missing);
        return missing.Count == 0 ? L("none of the missions it can open pay research it still needs")
            : L($"none of the missions it can open pay the research it still needs (type {types})");
    }

    /// <summary>Cosmocredits still to earn for the goal (0 when it has no amount, or it's reached).</summary>
    private int CreditsNeeded(CosmicSettings s, CosmicData data)
    {
        var have = Currency(Planets.Cosmocredit);
        return s.Goal switch
        {
            CosmicGoal.Cosmocredits => Math.Max(0, Math.Min(s.CreditsTarget, Planets.CosmocreditCap) - have),
            CosmicGoal.ShoppingList => Math.Max(0, ShoppingCost(s, data) - have),
            _ => 0,
        };
    }

    /// <summary>What the shopping list costs in Cosmocredits: each item as many times as it's on the list (Drone Modules cost dronebits).</summary>
    public static int ShoppingCost(CosmicSettings s, CosmicData data)
        => CostIn(s, data, Planets.Cosmocredit);

    /// <summary>What the shopping list costs in a planet's dronebits.</summary>
    public static int DronebitCost(CosmicSettings s, CosmicData data, Planet planet)
        => CostIn(s, data, planet.Dronebit());

    public static int CostIn(CosmicSettings s, CosmicData data, uint currency)
        => (int)Math.Min(int.MaxValue, s.Shopping.Sum(w => data.Shop.FirstOrDefault(x => x.ItemId == w.ItemId && x.Currency == currency) is { } item
            ? ExchangeBalance.CostFor(w.Count, item.Count, item.Cost) : 0));

    public uint ShoppingCurrency(CosmicSettings s, CosmicData data, Planet planet)
    {
        foreach (var currency in new[] { planet.ExplorationToken(), planet.Dronebit() })
            if (currency != 0 && CostIn(s, data, currency) > Currency(currency)) return currency;
        return Planets.Cosmocredit;
    }

    private CosmicClassPlan PlanClass(CosmicData data, Planet planet, uint classJob, bool ranksKnown,
        Func<CosmicMission, Tier, MissionRecord?, double>? worth = null)
    {
        var name = JobName(classJob);
        var job = core.Plans.Profile?.Job(classJob);
        var empty = new MissionRanking(Array.Empty<MissionChoice>(), Array.Empty<SkippedMission>(), false);
        if (GameState.BestGearset(classJob) < 0) return new CosmicClassPlan(classJob, 0, empty, L($"No gearset saved for {name}. Save one, then check your character on the Character page."), null);
        if (job is not { Level: > 0 } || job.Stats.Length < 3 || job.Stats[0] <= 0)
            return new CosmicClassPlan(classJob, 0, empty, L($"{name}'s stats aren't known yet. Check your character on the Character page."), null);
        var level = core.Config.Cosmic.Goal == CosmicGoal.ClassLevel ? Math.Max(job.Level, LevelOf(classJob)) : job.Level;
        if (level < MissionRank.D.Level()) return new CosmicClassPlan(classJob, level, empty, L($"{name} is level {level}; stellar missions start at level 10."), null);

        var candidates = Candidates(data, planet, classJob, level, ranksKnown, out var closed);
        var byClass = worth != null || ShoppingNeedsLocalCurrency(data, planet);
        // The Cosmocredits goals: credits with the gold count in mind.
        worth ??= Worth(core.Config.Cosmic, data, classJob, candidates);
        // For the tool and score goals: the missions that bring the most first, and only those that bring anything.
        if (byClass && worth is { } brings)
            candidates = candidates.Select(m => (Mission: m, Value: brings(m, Tier.Gold, Record(m.Id)))).Where(x => x.Value > 0)
                .OrderByDescending(x => x.Value).ThenByDescending(x => x.Mission.Rank).Select(x => x.Mission).ToList();
        var limit = judgeLimit.GetValueOrDefault(classJob, JudgeFirst);
        var judged = candidates.Take(limit).ToList();
        var consumables = InUse(core);
        var ranking = CosmicPicker.Rank(judged, m => Judge(m, level, job.Stats, job.Manipulation, consumables), Record, worth, anyTier: byClass);
        var solving = ranking.Skipped.Any(x => x.Reason == StillWorking);
        // Nothing worth taking among the best-paying ones, and every one of them settled: look further down (to a point).
        var widened = false;
        if (ranking.Best == null && !solving && candidates.Count > limit && limit < JudgeMost)
        {
            judgeLimit[classJob] = limit + JudgeFirst;
            widened = true;
        }
        var skipped = ranking.Skipped.Concat(closed).ToList();
        var stillWorking = ranking.Skipped.Count(x => x.Reason == StillWorking);
        return new CosmicClassPlan(classJob, level, ranking with { Skipped = skipped },
            ranking.Best == null && candidates.Count == 0 ? L($"{name} has no crafting missions open on {planet.Name()}.") : null, null, solving || widened,
            judged.Count - stillWorking, judged.Count);
    }

    /// <summary>A class's plan: a crafter's missions, or a miner's, botanist's or fisher's own (and their two-class ones).</summary>
    /// <param name="byClass">The tool and score goals' class (its missions by what they bring); <paramref name="worth"/> says what.</param>
    private CosmicClassPlan PlanFor(CosmicData data, Planet planet, uint classJob, bool ranksKnown, Func<CosmicMission, Tier, MissionRecord?, double>? worth, bool byClass)
        => classJob switch
        {
            >= 16 => PlanGatherer(data, planet, classJob, ranksKnown, byClass ? worth : null),
            _ => PlanClass(data, planet, classJob, ranksKnown, worth),
        };

    /// <summary>
    /// A miner's, botanist's or fisher's plan: its own missions on the planet (chains and boons judged by the score
    /// estimate from its GP and Perception, the other kinds, every fisher kind among them, by what runs of them scored),
    /// and its two-class missions when they're on (not for the tool and score goals). The kinds the loop doesn't do are
    /// listed as skipped, with why. A fisher needs only its level known (nothing of its own missions or its two-class ones
    /// goes by its stats), takes its two-class missions whatever the goal, and says why it can't take them (the crafter
    /// it pairs with not ticked, all of them EX).
    /// </summary>
    private CosmicClassPlan PlanGatherer(CosmicData data, Planet planet, uint classJob, bool ranksKnown, Func<CosmicMission, Tier, MissionRecord?, double>? worth)
    {
        var name = JobName(classJob);
        var job = core.Plans.Profile?.Job(classJob);
        var fisher = classJob == 18;
        var empty = new MissionRanking(Array.Empty<MissionChoice>(), Array.Empty<SkippedMission>(), false);
        if (GameState.BestGearset(classJob) < 0) return new CosmicClassPlan(classJob, 0, empty, L($"No gearset saved for {name}. Save one, then check your character on the Character page."), null);
        if (fisher && job is not { Level: > 0 })
            return new CosmicClassPlan(classJob, 0, empty, L($"{name}'s level isn't known yet. Check your character on the Character page."), null);
        if (job is not { Level: > 0 } || !fisher && (job.Stats.Length < 3 || job.Stats[2] <= 0))
            return new CosmicClassPlan(classJob, 0, empty, L($"{name}'s stats aren't known yet. Check your character on the Character page."), null);
        var level = core.Config.Cosmic.Goal == CosmicGoal.ClassLevel ? Math.Max(job.Level, LevelOf(classJob)) : job.Level;
        if (level < MissionRank.D.Level()) return new CosmicClassPlan(classJob, level, empty, L($"{name} is level {level}; stellar missions start at level 10."), null);

        var candidates = Candidates(data, planet, classJob, level, ranksKnown, out var closed);
        var byClass = worth != null || ShoppingNeedsLocalCurrency(data, planet);
        worth ??= Worth(core.Config.Cosmic, data, classJob, candidates);
        if (byClass && worth is { } brings)
            candidates = candidates.Where(m => brings(m, Tier.Gold, Record(m.Id)) > 0).ToList();
        string? twoClassWhy = null;
        var twoClass = byClass && !fisher ? new List<CosmicMission>() : TwoClassCandidates(data, planet, classJob, level, ranksKnown, closed, out twoClassWhy);
        // A fisher's two-class missions it can't take say why (as they did before Fisher had missions of its own).
        if (!fisher) twoClassWhy = null;
        if (twoClassWhy != null)
            closed.AddRange(data.For(planet, classJob).Where(m => m.Kinds == MissionKind.TwoClass && m.ClassJob == classJob && m.IsCraft)
                .Select(m => new SkippedMission(m, twoClassWhy.TrimEnd('.'))));
        var ranking = CosmicPicker.Rank(candidates.Concat(twoClass), m => m.Is(MissionKind.TwoClass) ? JudgeTwoClass(m) : JudgeGatherer(m), Record, worth, anyTier: byClass);
        // The kinds the loop doesn't do yet (or ever), so the plan says why they're never taken.
        var unsupported = data.For(planet, classJob)
            .Where(m => m.ClassJob == classJob && m.SecondClassJob == 0 && !m.IsCraft && !m.IsOwnMission && m.Goal.SkipReason() is not null && m.Kinds == MissionKind.None)
            .Select(m => new SkippedMission(m, m.Goal.SkipReason()!));
        var stillWorking = ranking.Skipped.Count(x => x.Reason == StillWorking);
        var total = candidates.Count + twoClass.Count;
        return new CosmicClassPlan(classJob, level, ranking with { Skipped = ranking.Skipped.Concat(closed).Concat(unsupported).ToList() },
            ranking.Best == null && total == 0 ? twoClassWhy ?? L($"{name} has no missions it can take on {planet.Name()}.") : null, null, stillWorking > 0, total - stillWorking, total);
    }

    /// <summary>
    /// A gatherer's or fisher's own mission judged: chains and boons by the score estimate (<see cref="Estimate"/>), the
    /// other kinds by what runs of them scored (tried once until then). A fisher's mission whose fish, fishing hole or
    /// places to stand Provenance doesn't know is skipped with the reason (<see cref="FisherSkip"/>).
    /// </summary>
    public Judgement JudgeGatherer(CosmicMission m)
    {
        if (m.IsFisherMission && FisherSkip(m) is { } why) return new Judgement(Tier.None, Basis.Estimated, why, 0);
        return CosmicPicker.JudgeGatherer(m, Record(m.Id), m.Goal.Estimable() ? Estimate(m) : null);
    }

    private readonly Dictionary<uint, string?> fisherSkips = new();

    public bool ShoppingNeedsLocalCurrency(CosmicData data, Planet planet) =>
        core.Config.Cosmic.Goal == CosmicGoal.ShoppingList && ShoppingCurrency(core.Config.Cosmic, data, planet) != Planets.Cosmocredit;

    /// <summary>
    /// Why the loop can't fish a fisher's mission (its fish not in the fish data, no bait known, its hole unknown, no place
    /// to stand known for its area), or null when it can. Worked out once per mission: the data doesn't change.
    /// </summary>
    public string? FisherSkip(CosmicMission m)
    {
        if (fisherSkips.TryGetValue(m.Id, out var known)) return known;
        if (core.Plans.Catalog?.Gather is not { } gather) return L("The fish data isn't read yet");
        if (m.FishingSpot == 0) return fisherSkips[m.Id] = L("Its fishing hole couldn't be told from the game data");
        var why = FisherMissions.SkipReason(FisherMissions.Plan(m, gather.Fish), gather.Spot(m.FishingSpot) != null,
            m.MapMarker != 0 && CosmicRoutes.Table.FishingAt(m.MapMarker) != null);
        fisherSkips[m.Id] = why;
        return why;
    }

    /// <summary>
    /// The score estimate for a chain or boon mission, from the class's GP (live when it's the class worn, else its
    /// gearset's), its Perception against the mission items' base (or the boon chance a run of it showed), the actions
    /// it has learned, the attempts its points open with, and the hops between the area's points. Null when the GP isn't known.
    /// </summary>
    public ScoreEstimate? Estimate(CosmicMission m) => EstimateInput(m) is { } input ? MissionScore.Estimate(input) : null;

    public ScoreEstimateInput? EstimateInput(CosmicMission m)
    {
        var job = core.Plans.Profile?.Job(m.ClassJob);
        if (job is not { Level: > 0 } || job.Stats.Length < 3) return null;
        int maxGp = job.Stats[2], perception = job.Stats[1];
        if (GameState.CurrentJob == m.ClassJob && Services.Objects.LocalPlayer is { } p)
        {
            maxGp = (int)p.MaxGp;
            perception = GameState.LiveStats(Core.Logic.Character.Discipline.Land)[1];
        }
        if (maxGp <= 0) return null;
        var s = core.Config.Cosmic;
        var boon = s.BoonSeen.TryGetValue(m.Id, out var seen) ? seen
            : Core.Workers.Gathering.GatherActions.BaseBoonChance(perception, core.Plans.Catalog?.Gather.BaseStats(StellarGathering.GatheringItemLevel(m.Rank)).Perception ?? 0);
        return new ScoreEstimateInput
        {
            Goal = m.Goal,
            TimeLimitSeconds = m.TimeLimitSeconds > 0 ? m.TimeLimitSeconds : 600,
            StartGp = maxGp,
            MaxGp = maxGp,
            GpPerSecond = Core.Logic.Gathering.GpBudget.RegenPerSecondAt(job.Level),
            Attempts = s.GatherAttempts.TryGetValue(m.ClassJob, out var attempts) && attempts > 0 ? attempts : 4,
            BoonChance = boon,
            Learned = LearnedForScore(job.Level, m.ClassJob),
            GreaterReach = m.Action == StellarAction.GreaterReach,
            TravelSeconds = HopSeconds(m),
            MaxVisits = StellarGathering.MaxVisits(m.Goal),
        };
    }

    private readonly Dictionary<(int Level, uint Job), (DateTime At, Dictionary<Core.Logic.Gathering.GatherAction, int> Actions)> learnedCache = new();

    /// <summary>The planner's actions learned at a level on a job (read from the game at most every ten seconds).</summary>
    private IReadOnlyDictionary<Core.Logic.Gathering.GatherAction, int> LearnedForScore(int level, uint job)
    {
        if (learnedCache.TryGetValue((level, job), out var c) && DateTime.UtcNow - c.At < TimeSpan.FromSeconds(10)) return c.Actions;
        var actions = Core.Workers.Gathering.GatherActions.LearnedForScore(level, job);
        learnedCache[(level, job)] = (DateTime.UtcNow, actions);
        return actions;
    }

    private readonly Dictionary<uint, double> hops = new();

    /// <summary>Seconds from one of the mission area's points to the next (the shipped route; 15 without one).</summary>
    private double HopSeconds(CosmicMission m)
    {
        if (hops.TryGetValue(m.MapMarker, out var known)) return known;
        var seconds = CosmicRoutes.For(m) is { Nodes.Count: > 1 } r ? Core.Logic.Gathering.NodeTour.HopSeconds(r.Nodes.Select(n => n.Position).ToList()) : 15;
        hops[m.MapMarker] = seconds;
        return seconds;
    }

    /// <summary>Rounds of gathering and crafting a two-class mission is reckoned to take for gold, until runs of it say otherwise.</summary>
    public const int TwoClassRounds = 3;

    /// <summary>
    /// A gatherer's two-class missions it can take on the planet (the extra on, on Sinus Ardorum, the crafter it pairs
    /// with ticked); the ones of a class not open yet go to <paramref name="closed"/>. <paramref name="why"/>: why none
    /// can be taken at all, or null.
    /// </summary>
    private List<CosmicMission> TwoClassCandidates(CosmicData data, Planet planet, uint classJob, int level, bool ranksKnown, List<SkippedMission> closed, out string? why)
    {
        why = null;
        var name = JobName(classJob);
        var s = core.Config.Cosmic;
        var open = new List<CosmicMission>();
        if (!s.Has(CosmicExtra.TwoClassMissions) || planet != Planet.SinusArdorum) return open;
        var gather = core.Plans.Catalog?.Gather;
        var all = data.For(planet, classJob).Where(m => m.Kinds == MissionKind.TwoClass && m.ClassJob == classJob && m.IsCraft
            && (classJob == 18
                ? gather?.Fish(m.Steps[0].IngredientId)?.Spots.Any(id => gather.Spot(id) is { Stands.Count: > 0 }) == true
                : m.Marker != null)).ToList();
        if (s.NoExMissions && all.Count > 0 && all.All(m => m.Rank > MissionRank.A))
        {
            why = L($"{name}'s two-class missions are all EX or EX+, which are left out (\"Leave out EX and EX+ missions\").");
            return open;
        }
        if (s.NoExMissions) all = all.Where(m => m.Rank <= MissionRank.A).ToList();
        var paired = all.Where(m => s.Classes.Contains(m.SecondClassJob)).ToList();
        if (paired.Count == 0)
        {
            var partners = string.Join(", ", all.Select(m => JobName(m.SecondClassJob)).Distinct());
            why = L($"{name}'s two-class missions pair it with {partners}; tick one of those crafters too.");
            return open;
        }
        foreach (var m in paired)
        {
            var isOpen = ranksKnown
                ? CosmicPicker.RankOpen(m.Rank, level, r => Count(data, classJob, r, false), r => Count(data, classJob, r, true))
                : level >= m.Rank.Level();
            if (isOpen) open.Add(m);
            else closed.Add(new SkippedMission(m, CosmicPicker.RankRequirement(m.Rank) + L($" (for {name})")));
        }
        return open;
    }

    /// <summary>A two-class mission judged by its crafter's rotation; its length counts the gathering rounds too.</summary>
    public Judgement? JudgeTwoClass(CosmicMission m)
    {
        var partner = core.Plans.Profile?.Job(m.SecondClassJob);
        if (partner is not { Level: > 0 } || partner.Stats.Length < 3 || partner.Stats[0] <= 0)
            return new Judgement(Tier.None, Basis.Estimated, L($"{JobName(m.SecondClassJob)}'s stats aren't known; check your character on the Character page"), 0);
        var j = Judge(m, partner.Level, partner.Stats, partner.Manipulation, InUse(core));
        if (j == null || j.Tier == Tier.None) return j;
        var amount = m.Steps.Count > 0 ? m.Steps[0].IngredientAmount : 1;
        var gather = m.ClassJob == 18 ? amount * 60.0 : 90.0;
        return j with
        {
            Reason = L($"{JobName(m.SecondClassJob)}'s {j.Reason}"),
            Seconds = (j.Seconds - 20) * TwoClassRounds + gather * TwoClassRounds + 40,
        };
    }

    /// <summary>
    /// The basic crafting missions a class can take on the planet, best-paying first; the ones it can't open yet
    /// come back in <paramref name="closed"/> with the reason (one per rank).
    /// </summary>
    public List<CosmicMission> Candidates(CosmicData data, Planet planet, uint classJob, int level, bool ranksKnown, out List<SkippedMission> closed)
    {
        closed = new List<SkippedMission>();
        var open = new Dictionary<MissionRank, bool>();
        var list = new List<CosmicMission>();
        var settings = core.Config.Cosmic;
        var currency = settings.Goal == CosmicGoal.ShoppingList ? ShoppingCurrency(settings, data, planet) : 0;
        var selectedMasters = settings.Goal == CosmicGoal.SelectedMissions ? SelectedMasters(settings, data, planet, classJob).ToHashSet() : null;
        foreach (var m in data.For(planet, classJob))
        {
            if (m.ClassJob != classJob || CosmicBoard.WorkProblem(m) != null) continue;
            // Some currencies are earned on special boards. An enabled source can guide the choice of class;
            // the live board still determines which missions can actually be accepted.
            if (selectedMasters?.Contains(m.Id) != true && m.Kinds != MissionKind.None && (currency == 0 || currency == Planets.Cosmocredit ||
                m.Is(MissionKind.TwoClass) || !settings.Allows(m) ||
                !(m.Reward.TokenItem == currency || currency == planet.Dronebit() && m.Reward.Dronebits > 0) ||
                m.Is(MissionKind.Master) && ranksKnown && ToolStage(classJob) != CosmicTools.FinalStage)) continue;
            if (core.Config.Cosmic.NoExMissions && m.Rank > MissionRank.A)
            {
                if (!closed.Any(c => c.Mission.Rank == m.Rank)) closed.Add(new SkippedMission(m, ExLeftOut));
                continue;
            }
            if (!open.TryGetValue(m.Rank, out var isOpen))
            {
                isOpen = ranksKnown
                    ? CosmicPicker.RankOpen(m.Rank, level, r => Count(data, classJob, r, false), r => Count(data, classJob, r, true))
                    : level >= m.Rank.Level();
                open[m.Rank] = isOpen;
                if (!isOpen) closed.Add(new SkippedMission(m, CosmicPicker.RankRequirement(m.Rank)));
            }
            if (isOpen) list.Add(m);
        }
        return list.OrderByDescending(m => settings.Goal == CosmicGoal.SelectedMissions && m.Mastery)
            .ThenByDescending(m => m.Reward.Cosmocredits).ThenByDescending(m => m.Rank).ToList();
    }

    private IEnumerable<uint> SelectedMasters(CosmicSettings settings, CosmicData data, Planet planet, uint job)
        => planet == Planet.Auxesia && !settings.NoExMissions
            ? settings.Selection.AvailableMasters(data.For(planet, job), ToolStage(job), DoneInFull, character)
            : Enumerable.Empty<uint>();

    /// <summary>Different missions of a rank a class has done (or golded), on any planet.</summary>
    private int Count(CosmicData data, uint classJob, MissionRank rank, bool gold)
    {
        if (counts.TryGetValue((classJob, rank, gold), out var n)) return n;
        n = data.Missions.Count(m => m.ClassJob == classJob && m.Rank == rank && !m.Is(MissionKind.Critical)
                                     && (gold ? Game.Cosmic.Golded(m.Id) : Game.Cosmic.Completed(m.Id)));
        counts[(classJob, rank, gold)] = n;
        return n;
    }

    public MissionRecord? Record(uint mission) => core.Config.Cosmic.Records.GetValueOrDefault(mission);

    /// <summary>Done in full, for the "Selected missions" ticks (gold, or both mastery score targets); false for a mission the data lacks.</summary>
    public bool DoneInFull(CosmicMission m)
    {
        if (!m.Mastery) return Game.Cosmic.Golded(m.Id);
        return core.Config.Cosmic.Selection.MasteryHistory.For(character, m.Id).Standing(m) == MissionStanding.DoneInFull;
    }

    /// <inheritdoc cref="DoneInFull(CosmicMission)"/>
    public bool DoneInFull(uint mission) => core.Plans.Catalog?.Cosmic().Mission(mission) is { } m ? DoneInFull(m) : Game.Cosmic.Golded(mission);

    /// <summary>Why an EX or EX+ mission isn't taken while they're left out.</summary>
    public static string ExLeftOut => CosmicBoard.ExLeftOut;

    /// <summary>What <see cref="CosmicPicker.Rank"/> says of a mission whose rotation isn't worked out yet.</summary>
    public static string StillWorking => CosmicPicker.StillWorking;

    /// <summary>
    /// The crafting food and medicine the loop uses, when the plan's suggestion was taken and some are still in the
    /// bags; null otherwise (and once they run out, so the lower missions are judged again).
    /// </summary>
    public static (uint Food, bool FoodHq, uint Potion, bool PotionHq)? InUse(CoreContext core)
        => core.Config.Cosmic.EatsConsumables ? Held(core) : null;

    /// <summary>The crafting food and medicine picked under Settings, Crafting that are in the bags; null when neither is.</summary>
    public static (uint Food, bool FoodHq, uint Potion, bool PotionHq)? Held(CoreContext core)
    {
        var (food, medicine) = core.Config.Consumables.For(Core.Logic.Character.Discipline.Hand);
        // Copies reserved for another activity (a levequest) are never eaten or drunk.
        var f = food.ItemId != 0 && Reservations.Free(core.Config, food.ItemId) > 0 ? food.ItemId : 0;
        var p = medicine.ItemId != 0 && Reservations.Free(core.Config, medicine.ItemId) > 0 ? medicine.ItemId : 0;
        if (f == 0 && p == 0) return null;
        return (f, food.Hq && Reservations.Free(core.Config, food.ItemId, true) > 0, p, medicine.Hq && Reservations.Free(core.Config, medicine.ItemId, true) > 0);
    }

    /// <summary>
    /// A craft mission judged with a class's stats: every recipe must finish; the final one's quality decides the tier.
    /// Null while a rotation is still being worked out (it's started here).
    /// </summary>
    public Judgement? Judge(CosmicMission m, int level, int[] stats, bool manipulation, (uint Food, bool FoodHq, uint Potion, bool PotionHq)? consumables)
    {
        var steps = new List<int>(m.Steps.Count);
        RaphaelSolution? final = null;
        // The mission lends Stellar Steady Hand for all its crafts together: parts made first get none, the final item's
        // crafts share them out, so each is judged with only its own share (reliably, as always). A Tool Mastery craft
        // is judged with none: its later crafts get only what the earlier ones left.
        var steadyHand = CosmicPicker.SteadyHandPerCraft(m, CosmicPicker.JudgedSteadyHand(m));
        for (var i = 0; i < m.Steps.Count; i++)
        {
            var step = m.Steps[i];
            // The steps before the last only need to finish for the judgement (it goes by the last one's quality), so
            // those are worked out for progress only, much faster. The craft itself still aims every step at full quality.
            var request = Request(m, step, level, stats, manipulation, consumables) with { SteadyHand = steadyHand[i] };
            if (i < m.Steps.Count - 1 && m.Targets.All(t => t.ItemId != step.ItemId)) request = request with { TargetQuality = 0 };
            var task = core.Raphael.Solve(request);
            if (!task.IsCompleted) return null;
            if (!task.IsCompletedSuccessfully)
            {
                var error = task.Exception?.GetBaseException();
                if (!task.IsCanceled && error is null or InvalidOperationException)
                    return new Judgement(Tier.None, Basis.Estimated, L($"Can't be finished with this gear: {error?.Message ?? L("no rotation")}"), 0);
                // A timeout, a cancel or the solver's own error says nothing about the gear.
                solverFailed[request.CacheKey] = request;
                var why = error?.Message ?? L("it was cancelled");
                return new Judgement(Tier.None, Basis.Estimated, L($"The rotation solver failed ({why}); choose \"Work it out again\" to try once more."), 0);
            }
            steps.Add(task.Result.Actions.Count);
            final = task.Result;
        }
        if (final == null) return new Judgement(Tier.None, Basis.Estimated, L("Not a crafting mission"), 0);
        if (m.Mastery) return CosmicPicker.JudgeMastery(m, Record(m.Id));
        var (tier, basis) = CosmicPicker.PredictCraft(final.FinalQuality, final.MaxQuality, Record(m.Id), m.Action == StellarAction.MaterialMiracle);
        var reason = final.MaxQuality <= 0 ? L("finishing is all it takes")
            : (final.FinalQuality >= final.MaxQuality
                ? L($"best rotation reaches full quality ({final.MaxQuality:N0})")
                : L($"best rotation reaches {final.FinalQuality:N0} of {final.MaxQuality:N0} quality"))
              + (basis == Basis.Learned && tier == Tier.Gold && final.FinalQuality < final.MaxQuality && m.Action == StellarAction.MaterialMiracle
                  ? L(", gold with Material Miracle in earlier runs")
                  : basis == Basis.Learned ? L(", judged from earlier runs") : "");
        return new Judgement(tier, basis, reason, CosmicPicker.CraftSeconds(m, steps));
    }

    public static RaphaelRequest Request(CosmicMission m, MissionStep step, int level, int[] stats, bool manipulation,
        (uint Food, bool FoodHq, uint Potion, bool PotionHq)? consumables)
        => new(step.RecipeId, level, stats[0], stats[1], stats[2], manipulation, false, null, null,
            m.Action == StellarAction.SteadyHand ? m.ActionCharges : 0,
            consumables?.Food ?? 0, consumables?.FoodHq ?? false, consumables?.Potion ?? 0, consumables?.PotionHq ?? false);

    /// <summary>
    /// The suggestion for a class: judged again with the crafting food and medicine picked under Settings, Crafting
    /// (those in the bags), does a better mission reliably gold? Only while the suggestion isn't taken yet.
    /// </summary>
    private ConsumableHint? HintFor(CosmicClassPlan plan, int needed, CosmicSettings s)
    {
        if (s.UseConsumables || plan.Ranking.Best is not { } without || plan.Problem != null) return null;
        var (food, medicine) = core.Config.Consumables.For(Core.Logic.Character.Discipline.Hand);
        var foodId = food.ItemId != 0 && Reservations.Free(core.Config, food.ItemId) > 0 ? food.ItemId : 0;
        var potionId = medicine.ItemId != 0 && Reservations.Free(core.Config, medicine.ItemId) > 0 ? medicine.ItemId : 0;
        if (foodId == 0 && potionId == 0) return null;
        var foodHq = food.Hq && Reservations.Free(core.Config, food.ItemId, true) > 0;
        var potionHq = medicine.Hq && Reservations.Free(core.Config, medicine.ItemId, true) > 0;
        var job = core.Plans.Profile?.Job(plan.ClassJob);
        if (job == null || core.Plans.Catalog is not { } catalog || TargetPlanet(s) is not { } planet) return null;
        var candidates = Candidates(catalog.Cosmic(), planet, plan.ClassJob, job.Level, Game.Cosmic.Loaded, out _)
            .Take(judgeLimit.GetValueOrDefault(plan.ClassJob, JudgeFirst)).ToList();
        var with = CosmicPicker.Rank(candidates, m => Judge(m, job.Level, job.Stats, job.Manipulation, (foodId, foodHq, potionId, potionHq)), Record).Best;
        if (with == null || with.CreditsPerHour <= without.CreditsPerHour * 1.05) return null;

        var minutesWith = needed > 0 ? needed / with.CreditsPerHour * 60 : s.TimeLimitMinutes;
        var minutesWithout = needed > 0 ? needed / without.CreditsPerHour * 60 : (double?)null;
        var lasting = minutesWith > 0 ? minutesWith : 60;
        return new ConsumableHint(plan.ClassJob, foodId, foodHq, foodId == 0 ? 0 : (int)Math.Ceiling(lasting / 30.0),
            potionId, potionHq, potionId == 0 ? 0 : (int)Math.Ceiling(lasting / 15.0), without, with,
            minutesWithout is { } mw ? mw - minutesWith : null, with.CreditsPerHour - without.CreditsPerHour);
    }

    public static string JobName(uint classJob) => Core.Game.JobNames.Of(classJob);
}
