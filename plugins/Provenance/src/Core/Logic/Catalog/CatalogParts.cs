using System;
using System.Collections.Generic;

namespace Provenance.Core.Logic.Catalog;

/// <summary>Module data built alongside the core indexes, then read by type.</summary>
internal sealed class CatalogParts
{
    private readonly Dictionary<Type, object> parts = new();

    public void Read(Type type, Func<object> read, Action<Exception>? onFailure = null)
    {
        try { parts[type] = read(); }
        catch (Exception error) when (onFailure != null && error is not OutOfMemoryException)
        {
            try { onFailure(error); }
            catch (Exception diagnostic) when (diagnostic is not OutOfMemoryException) { /* Keep the required parts available. */ }
        }
    }

    public T? Find<T>() where T : class => (T?)parts.GetValueOrDefault(typeof(T));

    public object Get(Type type) => parts.TryGetValue(type, out var part) ? part
        : throw new InvalidOperationException($"No {type.Name} was read with the catalogue: its module isn't listed in Plugin.cs.");
}
