using System;
using Provenance.Core.Logic.Crafting;

namespace Provenance.Core.Logic.Gathering;

/// <summary>When gear is repaired between gathering points or fishing holes. A repair that failed never stops the run: it is tried again later.</summary>
internal sealed class FieldRepair
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);
    private DateTime notBefore;

    public bool Due(int threshold, float condition, DateTime now) => now >= notBefore && CraftRepair.Due(threshold, condition);

    public void Failed(DateTime now) => notBefore = now + RetryAfter;
}
