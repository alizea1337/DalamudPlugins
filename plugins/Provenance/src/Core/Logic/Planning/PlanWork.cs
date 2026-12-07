using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Logic.Planning;

/// <summary>What a plan makes a run do that a plugin acting on its own could get in the way of (<see cref="RunWork"/>).</summary>
public static class PlanWork
{
    /// <summary>
    /// Fishing when a line still to do is fished, or is reduced from a collectable the run may fish (fishing for
    /// reductions on); none otherwise.
    /// </summary>
    /// <param name="open">The plan's lines with something left to do: the item and how it's supplied.</param>
    public static RunWork Of(IEnumerable<(uint ItemId, Supply Supply)> open, IGameCatalog catalog, bool fishForReduction)
        => open.Any(l => l.Supply == Supply.Fish
                         || l.Supply == Supply.Reduce && Reduction.Sources(catalog, l.ItemId, fishForReduction).Any(s => Reduction.IsFished(catalog, s)))
            ? RunWork.Fishing
            : RunWork.None;
}
