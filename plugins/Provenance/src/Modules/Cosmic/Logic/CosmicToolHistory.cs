using System;
using System.Collections.Generic;

namespace Provenance.Modules.Cosmic.Logic;

public sealed record ConfirmedTool(ToolProgress? Tool, DateTime ConfirmedUtc);

public sealed class CosmicToolHistory
{
    public Dictionary<ulong, Dictionary<uint, ConfirmedTool>> Characters { get; set; } = new();

    public ConfirmedTool? For(ulong owner, uint job) => Characters.GetValueOrDefault(owner)?.GetValueOrDefault(job);

    // Every confirmed reading updates its time. Only changed values need saving immediately.
    public bool Remember(ulong owner, uint job, ToolProgress? tool, DateTime time)
    {
        if (owner == 0 || job is < 8 or > 18 || tool != null && tool.ClassJob != job) return false;
        var jobs = Characters.GetValueOrDefault(owner);
        var previous = jobs?.GetValueOrDefault(job);
        var old = previous?.Tool;
        var unchanged = previous != null && (old == null && tool == null ||
            old != null && tool != null && old.Held == tool.Held && old.Unlocked == tool.Unlocked &&
            old.Current.AsSpan().SequenceEqual(tool.Current));
        var snapshot = unchanged ? old : tool == null ? null : tool with { Current = (int[])tool.Current.Clone() };
        var updated = jobs == null ? new Dictionary<uint, ConfirmedTool>() : new(jobs);
        updated[job] = new(snapshot, time);
        Characters = new(Characters) { [owner] = updated };
        return !unchanged;
    }
}
