using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Run;

namespace Provenance.Core;

/// <summary>
/// One of Provenance's activity modules as the core sees it: the order run, Cosmic Exploration, the custom
/// deliveries, the allied societies. The core knows no module by name; a module plugs into the core's connection
/// points through this, and only <c>Plugin.cs</c> lists the modules (<see cref="CoreContext.Add"/>, in the order
/// their activities tick).
/// </summary>
internal interface IModule
{
    /// <summary>"Orders", "Cosmic", "Deliveries", "Tribes": the name of its folder.</summary>
    string Name { get; }

    /// <summary>What it does with the character on its own.</summary>
    IActivity Activity { get; }

    /// <summary>Its look at the game every frame, whether or not its activity is under way. Null: it has none.</summary>
    IFrameObserver? Observer => null;

    /// <summary>Its own part of the bug report. Null: it has none.</summary>
    IReportSection? ReportSection => null;
}

/// <summary>
/// A module's look at the game every frame, outside its activity (comparing what a window of the game shows with
/// what was worked out, watching quests done by hand). Framework thread, after the activities and the security
/// checks, in the order the modules were added; one that throws ends the frame's tick like anything else in it.
/// </summary>
internal interface IFrameObserver
{
    void Observe();
}
