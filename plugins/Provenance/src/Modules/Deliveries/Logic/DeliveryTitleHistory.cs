using System;
using System.Collections.Generic;

namespace Provenance.Modules.Deliveries.Logic;

public sealed record DeliveryTitleRecord(int? Count, bool? Complete);

public sealed class DeliveryTitleHistory
{
    public Dictionary<ulong, Dictionary<uint, DeliveryTitleRecord>> Characters { get; set; } = new();

    public DeliveryTitleRecord? For(ulong owner, uint client) => Characters.GetValueOrDefault(owner)?.GetValueOrDefault(client);

    public bool Remember(ulong owner, uint client, int? count, bool? complete)
    {
        if (owner == 0 || client == 0 || count == null && complete == null) return false;
        var clients = Characters.GetValueOrDefault(owner);
        var old = clients?.GetValueOrDefault(client);
        if (old?.Count is { } known) count = Math.Max(known, count ?? known);
        var next = new DeliveryTitleRecord(count, old?.Complete == true ? true : complete ?? old?.Complete);
        if (next == old) return false;
        var updated = clients == null ? new Dictionary<uint, DeliveryTitleRecord>() : new(clients);
        updated[client] = next;
        Characters = new(Characters) { [owner] = updated };
        return true;
    }
}
