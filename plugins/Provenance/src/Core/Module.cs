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
}
