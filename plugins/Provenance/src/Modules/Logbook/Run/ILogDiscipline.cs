using System.Collections.Generic;
using Provenance.Core.Data;
using Provenance.Modules.Logbook.Logic;

namespace Provenance.Modules.Logbook.Run;

internal interface ILogDiscipline : ILogWorker
{
    IReadOnlyList<LogEntry> Entries(GameCatalog catalog);
    string? StartBlocker() => null;
    void StartSession(int startingGil) => Reset();
    /// <summary>The player paused the session and starts it again: they may have changed what is in the bags.</summary>
    void Resumed() { }
    bool OwnsOutput(LogOutputAction action, uint itemId);
    /// <summary>A vendor purchase confirmed since the last call; null when there is none.</summary>
    (uint Item, int Amount)? TakePurchase() => null;
    /// <summary>Why a gear repair failed since the last call; null when none did.</summary>
    string? TakeRepairProblem() => null;
    /// <summary>Release character-specific caches or subscriptions, even when the discipline is idle.</summary>
    void Reset() { }
}
