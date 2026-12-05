using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Cosmic.Logic;

/// <summary>Food and medicine that let a class reliably gold a better mission.</summary>
internal sealed record ConsumableHint(uint ClassJob, uint Food, bool FoodHq, int FoodCount, uint Medicine, bool MedicineHq, int MedicineCount,
    MissionChoice Without, MissionChoice With, double? MinutesSaved, double ExtraPerHour);

/// <summary>A class's mission ranking, progress judging rotations and optional consumable suggestion.</summary>
internal sealed record CosmicClassPlan(uint ClassJob, int Level, MissionRanking Ranking, string? Problem, ConsumableHint? Hint, bool Pending = false,
    int Judged = 0, int Total = 0)
{
    public static IReadOnlyList<CosmicClassPlan> Ranked(IEnumerable<CosmicClassPlan> classes, Func<CosmicClassPlan, ConsumableHint?>? hint)
        => classes.OrderByDescending(c => c.Ranking.Best?.ValuePerHour ?? -1)
            .Select(c => hint == null ? c : c with { Hint = hint(c) }).ToArray();
}
