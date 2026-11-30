using System.Collections.Generic;
using Provenance.Core.Data;
using Provenance.Modules.Logbook.Logic;

namespace Provenance.Modules.Logbook.Run;

internal interface ILogDiscipline : ILogWorker
{
    IReadOnlyList<LogEntry> Entries(GameCatalog catalog);
    string? StartBlocker() => null;
    void StartSession(int startingGil) => Reset();
    bool OwnsOutput(LogOutputAction action, uint itemId);
    /// <summary>Release character-specific caches or subscriptions, even when the discipline is idle.</summary>
    void Reset() { }
}
