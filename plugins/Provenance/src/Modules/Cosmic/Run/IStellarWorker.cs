using System;
using System.Collections.Generic;
using Provenance.Modules.Cosmic.Logic;

namespace Provenance.Modules.Cosmic.Run;

/// <summary>How an own mission's worker ended: report it, give it up, or a problem of the run's own.</summary>
internal enum StellarResult { None, Report, Abandon, Failed, Interrupted }

/// <summary>
/// A worker for a gatherer's or fisher's own mission (<see cref="StellarGatherer"/>, <see cref="StellarFisher"/>): it works
/// the mission from the moment it's taken until the stop rules say to report or abandon it, which <see cref="CosmicRun"/>
/// then does. Ticked on the framework thread.
/// </summary>
internal interface IStellarWorker
{
    string Status { get; }
    /// <summary>The run's own problem when it ended as <see cref="StellarResult.Failed"/>.</summary>
    string? Failure { get; }
    StellarResult Outcome { get; }
    /// <summary>Why it stopped (for the loop's log).</summary>
    string Reason { get; }
    bool Finished { get; }
    /// <summary>What it did, in a few words, for the loop's debug log ("visits 7", "12 of 18 fish").</summary>
    string Progress { get; }

    /// <param name="taken">When the mission was taken, or (<paramref name="exact"/> false) when the run took it up, already under way.</param>
    void Begin(CosmicMission m, DateTime taken, bool exact);

    /// <summary>Carries on after a pause, keeping what the same mission counted; another mission starts over.</summary>
    void Resume(CosmicMission m, DateTime taken, bool exact);

    /// <summary>Stops where it is (a rod still out is reeled in through <see cref="WindDown"/>).</summary>
    void Cancel();

    /// <summary>While the loop is paused or over: finishes putting away what <see cref="Cancel"/> left out (the rod).</summary>
    void WindDown();

    void Tick();

    /// <summary>What it's doing, for a bug report (no names).</summary>
    IEnumerable<string> Describe();
}
