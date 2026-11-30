using System;
using System.Collections.Generic;

namespace Provenance.Modules.GrandCompany.Logic;

/// <summary>After a worker abandons a batch, give each outstanding item one trip of its own.</summary>
internal sealed class CompanySourceRetries
{
    private readonly HashSet<uint> separate = [];

    public List<T> Select<T>(List<T> candidates, Func<T, uint> itemId)
    {
        foreach (var candidate in candidates)
            if (separate.Contains(itemId(candidate))) return [candidate];
        return candidates;
    }

    public bool BlockAfterFailure(uint itemId, int batchSize)
    {
        if (batchSize <= 1) return true;
        separate.Add(itemId);
        return false;
    }
}
