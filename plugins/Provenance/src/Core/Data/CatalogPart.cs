using System;

namespace Provenance.Core.Data;

/// <summary>Travel to a shop in a destination with its own entry procedure.</summary>
internal interface IExchangeTrip
{
    bool Finished { get; }
    string? Failure { get; }
    string Status { get; }
    void Tick();
    void Cancel();
}

/// <summary>
/// A module's own game data, read along with the catalogue. The core doesn't know what it is: it keeps it with the
/// catalogue it was read for and hands it back by its type (<see cref="GameCatalog.Part{T}"/>), so it is there
/// whenever the catalogue is. <c>Plugin.cs</c> lists the modules' parts for the plan service, which starts reading
/// the catalogue before the modules themselves are made.
/// </summary>
/// <param name="Type">What it is kept and asked for as.</param>
/// <param name="Read">
/// Reads it: on the catalogue's worker thread, once the core's own indexes are built, in the order the parts are
/// listed. A failure stops the build unless the module explicitly registers an optional part.
/// </param>
/// <param name="Later">
/// Called with what <paramref name="Read"/> gave once the catalogue is ready (its log line is out), still on the
/// worker thread: for data that takes long and is read on its own afterwards instead of holding the catalogue up.
/// </param>
internal sealed record CatalogPart(Type Type, Func<GameCatalog, object> Read, Action<object>? Later = null)
{
    public Action<Exception>? OnFailure { get; private init; }

    public static CatalogPart Of<T>(Func<T> read, Action<T>? later = null) where T : class
        => new(typeof(T), _ => read(), later == null ? null : part => later((T)part));

    /// <summary>A failed read leaves just this part unavailable through <see cref="GameCatalog.FindPart{T}"/>.</summary>
    public static CatalogPart Optional<T>(Func<T> read, Action<Exception> onFailure) where T : class
        => new(typeof(T), _ => read()) { OnFailure = onFailure };

    /// <summary>Reads a module's tables with access to the core indexes already built for this catalogue.</summary>
    public static CatalogPart FromCatalog<T>(Func<GameCatalog, T> read) where T : class
        => new(typeof(T), read);
}
