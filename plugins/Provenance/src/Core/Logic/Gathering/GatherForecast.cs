using System;
using System.Collections.Frozen;
using System.Threading;
using System.Threading.Tasks;
using Provenance.Core.Logic.Catalog;

namespace Provenance.Core.Logic.Gathering;

internal enum GatherForecastIssue { None, Unavailable, Unsupported, Collectable, WrongJob, MissingStats, Requirements }

/// <summary>One fresh node. The four attempts, single item per hit and guaranteed hit are editable assumptions.</summary>
internal sealed record GatherForecastInput
{
    public const int MaxIntegrity = 8;
    public const int MaxYield = 20;
    private const int PlanningGpLimit = 1500;
    public uint ItemId { get; init; }
    public string ItemName { get; init; } = "";
    public string Source { get; init; } = "";
    public uint Job { get; init; }
    public int Level { get; init; }
    public bool Timed { get; init; }
    public bool SavedGear { get; init; }
    public int MaxGp { get; init; }
    public int Gp { get; init; }
    public int Integrity { get; init; } = 4;
    public int Yield { get; init; } = 1;
    public int SuccessChance { get; init; } = 100;
    public int BoonChance { get; init; }
    public int BaseBoonChance { get; init; }
    public int BountifulYield { get; init; } = 1;
    public bool Wise { get; init; }
    internal int Regen => Level >= 80 ? 6 : 5;
    public required FrozenDictionary<GatherAction, int> Learned { get; init; }

    // The solver exhausts the available sequences. Guard its bounds, in particular a zero-cost
    // integrity recovery from a missing action row, which could otherwise repeat indefinitely.
    internal bool CanPlan()
    {
        if (ItemId == 0 || Items.IsCrystal(ItemId) || Job is not (16 or 17) || Level <= 0
            || MaxGp is < 1 or > PlanningGpLimit || Gp < 0 || Gp > MaxGp
            || Integrity is < 1 or > MaxIntegrity || Yield is < 1 or > MaxYield || SuccessChance is < 0 or > 100
            || BoonChance is < 0 or > 100 || BaseBoonChance is < 0 or > 100 || BountifulYield is < 1 or > 3)
            return false;
        foreach (var (action, cost) in Learned)
            if (cost < 50 || action == GatherAction.SolidAge && cost < 300 || action == GatherAction.Bountiful && cost < 100)
                return false;
        return true;
    }
}

/// <summary>Gross cost of the actions and GP left after any successful gathers, including the GP cap.</summary>
internal readonly record struct GatherForecastSample(int Quantity, int GpSpent, int EndGp);

/// <summary>Plan once for an untouched node, then replay those actions for each independent visit.</summary>
internal sealed class GatherForecast
{
    private readonly GatherForecastInput input;
    private readonly GatherAction[] plan;

    private GatherForecast(GatherForecastInput input, GatherAction[] plan)
        => (this.input, this.plan) = (input, plan);

    public static async Task<GatherForecast> Prepare(GatherForecastInput input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!input.CanPlan()) throw new ArgumentOutOfRangeException(nameof(input));
        var actions = await GatherSolver.SolveAsync(new GatherSolverInput
        {
            PlayerLevel = input.Level,
            MaxGp = input.MaxGp,
            Gp = input.Gp,
            MaxIntegrity = input.Integrity,
            Integrity = input.Integrity,
            Yield = input.Yield,
            BoonChance = input.BoonChance,
            BaseBoonChance = input.BaseBoonChance,
            BountifulYield = input.BountifulYield,
            RegularNode = !input.Timed,
            GpRegenPerHit = input.Regen,
            Learned = input.Learned,
        }, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return new(input, [.. actions]);
    }

    public GatherForecastSample Sample(Random rng)
    {
        var quantity = 0;
        var spent = 0;
        var gp = input.Gp;
        var perHit = input.Yield;
        var bountiful = 0;
        var boon = input.BoonChance;
        var boonYield = 1;
        var remaining = input.Integrity;
        // Wise can leave extra attempts. Spend those under the existing buffs after the plan ends.
        for (var i = 0; remaining > 0; i++)
        {
            var action = i < plan.Length ? plan[i] : GatherAction.Gather;
            if (action == GatherAction.Gather)
            {
                remaining--;
                if (rng.Next(100) < input.SuccessChance)
                {
                    quantity += perHit + bountiful + (rng.Next(100) < boon ? boonYield : 0);
                    gp = Math.Min(input.MaxGp, gp + input.Regen);
                }
                bountiful = 0;
                continue;
            }

            // The solver assumed every hit restored GP. A miss can leave the next action unaffordable.
            var cost = input.Learned[action];
            if (gp < cost || action == GatherAction.SolidAge && remaining == input.Integrity) continue;
            gp -= cost;
            spent += cost;
            switch (action)
            {
                case GatherAction.Bountiful: bountiful = input.BountifulYield; break;
                case GatherAction.Yield1: perHit++; break;
                case GatherAction.Yield2: perHit += 2; break;
                case GatherAction.Gift1: boon = Math.Min(100, boon + 10); break;
                case GatherAction.Gift2: boon = Math.Min(100, boon + 30); break;
                case GatherAction.Tidings: boonYield = 2; break;
                case GatherAction.SolidAge:
                    remaining++;
                    // Enhanced Solid Reason / Ageless Words can grant a free attempt with Wise to the World.
                    if (input.Wise && input.Level >= 90 && remaining < input.Integrity && rng.Next(100) < 50)
                        remaining++;
                    break;
                default: throw new InvalidOperationException($"Unexpected gathering action {action}.");
            }
        }
        return new(quantity, spent, gp);
    }
}
