using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Relics.Logic;

/// <summary>One expedition for the shortfall in this reading. Re-read stock before requesting another.</summary>
internal sealed class RelicSupply(IDiademSupply supply, IActivity owner, DiademRequest request, long now,
    IReadOnlyList<DiademRequest>? materials = null)
{
    private readonly long deadline = now + RelicGuard.ProductionLimit;
    private readonly DiademRequest[] atDeparture = materials?.ToArray() ?? [request];
    private long? loadBy;
    private bool expired;
    internal uint Item => request.ItemId;
    internal DiademOrder Order { get; } = supply.GatherFor(owner, request);
    internal IReadOnlyList<DiademRequest> Plan => Order.Result == DiademResult.Working ? atDeparture : [];
    internal string Status => expired ? L("The Diadem trip took too long.") : Order.Status;

    internal enum Traveller { Ready, Waiting, Changed, TimedOut, Fallen }

    /// <summary>The character as the game shows it in one frame. Alive is null while there is no character object.</summary>
    internal readonly record struct Frame(bool LoggedIn, bool LoggingOut, bool? Alive, bool ChangingArea, uint Territory, uint Job, bool BagsReady);

    internal Traveller CheckCharacter(long at, ulong expected, ulong current, Frame seen) => CheckCharacter(at, expected, current,
        connected: seen.LoggedIn && !seen.LoggingOut,
        loading: seen.Alive == null || seen.ChangingArea || seen.Territory == 0 || seen.Job == 0 || !seen.BagsReady,
        alive: seen.Alive != false);

    // Both the frame observer and the active trip see the temporary zero while the player is loading.
    internal Traveller CheckCharacter(long at, ulong expected, ulong current, bool connected, bool loading, bool alive = true)
    {
        if (!connected || expected == 0 || current != 0 && current != expected) return Traveller.Changed;
        if (!alive && current == expected) return Traveller.Fallen;
        if (at >= loadBy) return Traveller.TimedOut;
        if (current == 0 || loading)
        {
            loadBy ??= at + (long)DiademOrder.LoadLimit.TotalMilliseconds;
            return Traveller.Waiting;
        }
        loadBy = null;
        return Traveller.Ready;
    }

    internal static string? Preflight(IDiademSupply supply, DiademRequest request, string item) =>
        supply.Refusal(request) is { } why ? L($"Bring {request.Count:N0} more × {item} yourself. {why}") : null;

    internal static string Describe(DiademRequest request, Func<uint, string> itemName) => request.Inspected
        ? L($"The Diadem · {request.Count:N0} more × {itemName(request.ItemId)} after inspection.")
        : L($"The Diadem · {request.Count:N0} more × {itemName(request.ItemId)}.");

    internal static DiademRequest? Need(RelicStage stage, PlanLine line, IReadOnlySet<uint> inspected)
    {
        if (line.Remaining <= 0) return null;
        if (inspected.Contains(line.ItemId)) return new(line.ItemId, line.Remaining, Inspected: true);
        return stage.Components.Any(c => c.Barter is { Diadem: true } raw && raw.Item == line.ItemId)
            ? new(line.ItemId, line.Remaining, MainHand: stage.RequiredTool) : null;
    }

    internal void Tick(long at, bool waiting)
    {
        if (Order.Result != DiademResult.Working) return;
        if (at >= deadline)
        {
            expired = true;
            Stop(problem: true);
        }
        else if (waiting) Order.OwnerWaiting(DateTime.UtcNow);
        else Order.Tick();
    }

    internal void Stop(bool problem) => Order.Stop(now: true, problem: problem);

    internal string? PlayerStep(string item) => Order.Result == DiademResult.Done ? null
        : L($"Check how much {item} is in your bags and bring the rest yourself.");
}
