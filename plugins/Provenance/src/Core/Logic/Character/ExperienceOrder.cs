using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Character;

/// <summary>The Character page's experience sources for a class: every one, the daily ones first, each group in its own order.</summary>
public static class ExperienceOrder
{
    public static List<T> DailyFirst<T>(IEnumerable<T> sources, Func<T, bool> daily)
        => sources.OrderByDescending(daily).ToList();
}
