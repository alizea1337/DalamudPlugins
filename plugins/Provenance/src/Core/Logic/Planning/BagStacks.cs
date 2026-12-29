using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Planning;

/// <summary>The bag slots a plan takes: what it fills before the first craft, what is left at the end, and how full the bags get in between.</summary>
/// <param name="Start">Items that take a new slot before the first craft.</param>
/// <param name="End">Items in a new slot once all is crafted.</param>
/// <param name="Emptied">Items whose stack from before the run is used up: their slot is free at the end.</param>
/// <param name="Rise">How many slots more than <paramref name="Start"/> are in use at the fullest moment.</param>
internal sealed record BagStacks(IReadOnlySet<uint> Start, IReadOnlySet<uint> End, IReadOnlySet<uint> Emptied, int Rise)
{
    private static readonly IReadOnlySet<uint> None = new HashSet<uint>();

    /// <summary>Everything that takes a new slot at some moment of the run.</summary>
    public IReadOnlySet<uint> All { get; init; } = Start;

    /// <summary>Counted as if all were in the bags at the same time: the order, or what stays of a stack, isn't known beforehand.</summary>
    private bool AtOnce { get; init; }

    /// <summary>All of these in the bags at the same time.</summary>
    public static BagStacks AllAtOnce(IReadOnlySet<uint> items) => new(items, None, None, 0) { AtOnce = true };

    /// <summary>The most new slots in use at any one moment.</summary>
    public int Peak => Start.Count + Rise;

    /// <summary>
    /// What plans made one by one take together, without planning them as one: shared items count once. One plan for all of them can still
    /// need a slot or two more, so that one is checked before the run starts. That one counts all at once when any part of it does, so
    /// this does too.
    /// </summary>
    public static int Together(IReadOnlyCollection<BagStacks> plans)
        => plans.Any(p => p.AtOnce) ? plans.SelectMany(p => p.All).Distinct().Count()
            : System.Math.Max(plans.SelectMany(p => p.Start).Distinct().Count() + plans.Max(p => p.Rise),
                plans.SelectMany(p => p.End).Distinct().Count() - plans.SelectMany(p => p.Emptied).Distinct().Count());
}
