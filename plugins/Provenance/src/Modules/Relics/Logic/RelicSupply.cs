using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

/// <summary>One expedition for the shortfall in this reading. Re-read stock before requesting another.</summary>
internal sealed class RelicSupply(IDiademSupply supply, IActivity owner, DiademRequest request, long now)
{
    private long deadline = now + RelicGuard.ProductionLimit;
    private bool expired;
    internal uint Item => request.ItemId;
    internal bool NeedsTool => !request.Inspected;
    internal DiademOrder Order { get; } = supply.GatherFor(owner, request);

    internal static string? Preflight(IDiademSupply supply, DiademRequest request, string item) =>
        supply.Refusal(request) is { } why ? L($"Bring {request.Count:N0} more × {item} yourself. {why}") : null;

    internal static DiademRequest? Need(RelicStage stage, PlanLine line, IReadOnlySet<uint> inspected)
    {
        if (line.Remaining <= 0) return null;
        if (inspected.Contains(line.ItemId)) return new(line.ItemId, line.Remaining, Inspected: true);
        return stage.Components.Any(c => c.Barter is { Diadem: true } raw && raw.Item == line.ItemId)
            ? new(line.ItemId, line.Remaining) : null;
    }

    internal void Tick(long at, bool waiting)
    {
        if (Order.Result != DiademResult.Working) return;
        if (at >= deadline)
        {
            expired = true;
            Order.Stop(now: true);
        }
        else if (waiting) Order.OwnerWaiting(DateTime.UtcNow);
        else Order.Tick();
    }

    internal void Stop(long at, bool now)
    {
        deadline = Math.Min(deadline, at + 120000);
        Order.Stop(now);
    }

    internal string? PlayerStep(string item)
    {
        if (Order.Result == DiademResult.Done) return null;
        var why = expired ? L("The Diadem trip took too long.") : Order.Status;
        return L($"Check how much {item} is in your bags and bring the rest yourself. {why}");
    }
}
