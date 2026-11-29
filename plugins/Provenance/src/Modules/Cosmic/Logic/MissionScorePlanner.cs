using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Gathering;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>A gathering point of a stellar mission as the planner sees it, live from the window or assumed by the estimate.</summary>
public sealed record ScoreNodeState
{
    public GatherGoal Goal { get; init; }
    /// <summary>Attempts left (integrity) and the most the point can have.</summary>
    public int Integrity { get; init; }
    public int MaxIntegrity { get; init; }
    public int Gp { get; init; }
    public int MaxGp { get; init; }
    /// <summary>The window's boon chance now, in percent (Gifts already on included).</summary>
    public int BoonChance { get; init; }
    /// <summary>Gathers in the chain so far (0 before the first). Read live where the game shows it.</summary>
    public int Chain { get; init; }
    /// <summary>Eureka Moment is on: Wise to the World (no GP) gives an attempt back.</summary>
    public bool Eureka { get; init; }
    /// <summary>The mission lends Greater Reach; <see cref="GreaterReachReady"/>: the game shows it usable now.</summary>
    public bool GreaterReachOnMission { get; init; }
    public bool GreaterReachReady { get; init; }
    /// <summary>A quick gathering is running (Greater Reach can't be used then).</summary>
    public bool QuickGathering { get; init; }
    /// <summary>Buffs already on, by the action that gives them (the Gifts).</summary>
    public IReadOnlySet<GatherAction> Active { get; init; } = new HashSet<GatherAction>();
    /// <summary>Learned actions with their GP cost: <see cref="GatherAction.SolidAge"/>, <see cref="GatherAction.Wise"/>, the Gifts.</summary>
    public IReadOnlyDictionary<GatherAction, int> Learned { get; init; } = new Dictionary<GatherAction, int>();
    /// <summary>GP to leave unspent on this point.</summary>
    public int KeepGp { get; init; }
}

/// <summary>
/// The planner's choice for the rest of one gathering point, in expected values.
/// </summary>
/// <param name="Points">Expected mission score from the point.</param>
/// <param name="Hits">Expected gathers (Solid Reason's procs and Greater Reach included).</param>
/// <param name="Actions">Expected actions besides gathering (Gifts, Solid Reason, Wise to the World, Greater Reach).</param>
/// <param name="GpCost">GP the planned actions cost.</param>
/// <param name="GpBack">Expected GP Greater Reach gives back.</param>
/// <param name="SolidReasons">Solid Reason / Ageless Words to use, each just before the last attempt.</param>
/// <param name="Uses">The GP actions in the order they're used (gathers between them aren't listed).</param>
public sealed record ScoreNodePlan(double Points, double Hits, double Actions, int GpCost, double GpBack, int SolidReasons, bool Gift1, bool Gift2,
    IReadOnlyList<GatherAction> Uses)
{
    public static readonly ScoreNodePlan Nothing = new(0, 0, 0, 0, 0, 0, false, false, Array.Empty<GatherAction>());
}

/// <summary>
/// The gathering planner's mission-score mode: which actions to use at a stellar mission's gathering point for the most
/// score. Chains: Solid Reason / Ageless Words (more attempts, more chain), Wise to the World on its proc, Greater Reach
/// when it lights up. Boons: Mountaineer's / Pioneer's Gift I and II. Both on chain-and-boon missions. Item counts go to
/// <see cref="GatherSolver"/> instead (<see cref="ForItems"/>). Pure; searches every combination (they're few).
/// </summary>
/// <remarks>
/// GP spent now is never worth less than GP spent at a later point here (the gains are the same per GP, and GP left
/// unspent only caps at the maximum), so each point takes the best plan it can afford.
/// </remarks>
public static class MissionScorePlanner
{
    /// <summary>Chance of Eureka Moment after Solid Reason (level 90 trait).</summary>
    public const double EurekaChance = 0.5;
    /// <summary>Greater Reach: GP it gives back, the most attempts it restores, the chain counts it lights up on.</summary>
    public const int GreaterReachGp = 200;
    public const int GreaterReachAttempts = 4;
    public const int GreaterReachLastChain = 16;
    private const int MaxSolidReasons = 6;

    /// <summary>Greater Reach can be used: the chain is at 4, 8, 12 or 16, attempts are left, no quick gathering.</summary>
    public static bool GreaterReachUsable(int chain, int integrity, bool quickGathering)
        => !quickGathering && integrity > 0 && chain > 0 && chain % 4 == 0 && chain <= GreaterReachLastChain;

    /// <summary>Greater Reach is worth using now: it gives back an attempt, or GP that doesn't go over the maximum.</summary>
    public static bool GreaterReachWorthIt(int integrity, int maxIntegrity, int gp, int maxGp)
        => integrity < maxIntegrity || gp + GreaterReachGp / 2 <= maxGp;

    /// <summary>The item-count kinds (and time attack): the yield planner's input, spending GP freely as on a timed point.</summary>
    public static GatherSolverInput ForItems(GatherSolverInput input) => input with { RegularNode = false, SpendGpOnBestNodesOnly = false };

    /// <summary>The best plan for the rest of the point from <paramref name="s"/>.</summary>
    public static ScoreNodePlan Plan(ScoreNodeState s)
    {
        if (s.Integrity <= 0 || !s.Goal.Estimable()) return ScoreNodePlan.Nothing;
        var chains = s.Goal.ScoresChains();
        var boons = s.Goal.ScoresBoons();
        var solid = s.Learned.TryGetValue(GatherAction.SolidAge, out var solidCost) && s.MaxIntegrity > 1;
        var wise = s.Learned.ContainsKey(GatherAction.Wise);
        var g1 = boons && s.Learned.TryGetValue(GatherAction.Gift1, out var g1Cost) && !s.Active.Contains(GatherAction.Gift1) && s.BoonChance < 100 ? g1Cost : -1;
        var g2 = boons && s.Learned.TryGetValue(GatherAction.Gift2, out var g2Cost) && !s.Active.Contains(GatherAction.Gift2) && s.BoonChance < 100 ? g2Cost : -1;
        var budget = Math.Max(0, s.Gp - Math.Max(0, s.KeepGp));
        var maxSolid = solid ? Math.Min(MaxSolidReasons, solidCost <= 0 ? MaxSolidReasons : budget / solidCost) : 0;

        ScoreNodePlan? best = null;
        for (var k = 0; k <= maxSolid; k++)
            for (var a = 0; a <= (g1 >= 0 ? 1 : 0); a++)
                for (var b = 0; b <= (g2 >= 0 ? 1 : 0); b++)
                {
                    var cost = k * solidCost + a * Math.Max(0, g1) + b * Math.Max(0, g2);
                    if (cost > budget) continue;
                    var boon = Math.Min(100, s.BoonChance + a * 10 + b * 30) / 100.0;
                    var plan = Expected(s, k, wise, chains, boons ? boon : 0, a == 1, b == 1, cost);
                    if (best == null || plan.Points > best.Points + 1e-9 || Math.Abs(plan.Points - best.Points) <= 1e-9 && plan.GpCost < best.GpCost) best = plan;
                }
        return best ?? ScoreNodePlan.Nothing;
    }

    /// <summary>
    /// The action to use now for the most score at the point (stateless: worked out again from the live state after
    /// every action). <see cref="GatherAction.Gather"/> to gather the scored slot.
    /// </summary>
    public static GatherAction Next(ScoreNodeState s)
    {
        if (s.GreaterReachOnMission && s.GreaterReachReady && GreaterReachUsable(s.Chain, s.Integrity, s.QuickGathering)
            && GreaterReachWorthIt(s.Integrity, s.MaxIntegrity, s.Gp, s.MaxGp))
            return GatherAction.GreaterReach;
        if (s.Eureka && s.Integrity < s.MaxIntegrity && s.Learned.ContainsKey(GatherAction.Wise)) return GatherAction.Wise;
        var plan = Plan(s);
        if (plan.Gift2) return GatherAction.Gift2;
        if (plan.Gift1) return GatherAction.Gift1;
        if (plan.SolidReasons > 0 && s.Integrity == 1 && s.Integrity < s.MaxIntegrity) return GatherAction.SolidAge;
        return GatherAction.Gather;
    }

    /// <summary>Expected score of a plan, over how many of its Solid Reasons proc Wise to the World.</summary>
    private static ScoreNodePlan Expected(ScoreNodeState s, int solid, bool wise, bool chains, double boon, bool gift1, bool gift2, int cost)
    {
        double points = 0, hits = 0, actions = 0, gpBack = 0;
        var procs = wise ? solid : 0;
        for (var w = 0; w <= procs; w++)
        {
            var p = Binomial(procs, w, EurekaChance);
            // A proc already on counts as one more Wise to the World.
            var extra = solid + w + (wise && s.Eureka ? 1 : 0);
            var (pt, h, reaches) = Run(s, extra, chains, boon);
            points += p * pt;
            hits += p * h;
            actions += p * (solid + w + reaches + (gift1 ? 1 : 0) + (gift2 ? 1 : 0));
            gpBack += p * reaches * GreaterReachGp;
        }
        var uses = new List<GatherAction>(solid + 2);
        if (gift2) uses.Add(GatherAction.Gift2);
        if (gift1) uses.Add(GatherAction.Gift1);
        for (var i = 0; i < solid; i++) uses.Add(GatherAction.SolidAge);
        return new ScoreNodePlan(points, hits, actions, cost, gpBack, solid, gift1, gift2, uses);
    }

    /// <summary>
    /// Plays the point out: extra attempts are used just before the last one (they can't go over the maximum), Greater
    /// Reach whenever it lights up.
    /// </summary>
    private static (double Points, int Hits, int Reaches) Run(ScoreNodeState s, int extra, bool chains, double boon)
    {
        var attempts = s.Integrity;
        var chain = s.Chain;
        double points = 0;
        int hits = 0, reaches = 0;
        while (attempts > 0)
        {
            if (attempts == 1 && extra > 0 && attempts < s.MaxIntegrity)
            {
                attempts++;
                extra--;
            }
            attempts--;
            chain++;
            hits++;
            if (chains) points += MissionScore.ChainHitPoints(chain);
            points += boon * MissionScore.BoonPoints;
            if (s.GreaterReachOnMission && GreaterReachUsable(chain, attempts, s.QuickGathering) && attempts < s.MaxIntegrity)
            {
                attempts = Math.Min(s.MaxIntegrity, attempts + GreaterReachAttempts);
                reaches++;
            }
        }
        return (points, hits, reaches);
    }

    private static double Binomial(int n, int k, double p)
    {
        double c = 1;
        for (var i = 1; i <= k; i++) c = c * (n - k + i) / i;
        return c * Math.Pow(p, k) * Math.Pow(1 - p, n - k);
    }
}
