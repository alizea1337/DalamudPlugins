using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Run;

/// <summary>A batch ended to wait elsewhere for a timed node.</summary>
/// <param name="Opens">When the next one opens.</param>
/// <param name="Items">The items still to get.</param>
/// <param name="Lead">How long before the opening the run sets off for it.</param>
internal readonly record struct WindowHandBack(DateTimeOffset Opens, IReadOnlyCollection<uint> Items, TimeSpan Lead)
{
    /// <summary>The wait beyond the lead that makes going elsewhere worth it.</summary>
    public static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);
}
