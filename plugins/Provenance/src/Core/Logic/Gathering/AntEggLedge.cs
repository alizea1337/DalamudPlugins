using System;
using System.Numerics;

namespace Provenance.Core.Logic.Gathering;

/// <summary>One Splendid Ant Egg spawns on an isolated rock. The reachable bank is 3.36 yalms across and 2.50 below it.</summary>
internal static class AntEggLedge
{
    private static readonly Vector3 Node = new(263.7f, -15.7f, 659.7f);
    private static readonly Vector3 Bank = new(265f, -18.2f, 662.8f);
    public const float WalkRange = 0.10f;
    public const float HandoffRange = 1.5f;
    private const float BankRadius = 0.5f;

    public static bool IsNode(uint point, Vector3 at) => point == 33003 && Vector3.DistanceSquared(at, Node) < 1f;
    public static Vector3? StandFor(uint point, Vector3 at) => IsNode(point, at) ? Bank : null;

    public static bool CanOpen(uint point, Vector3 node, Vector3 feet, bool grounded, Func<bool?> gameInReach, Func<Vector3, Vector3, bool> clearSight)
        => IsNode(point, node) && grounded
           && Vector2.DistanceSquared(new(feet.X, feet.Z), new(Bank.X, Bank.Z)) <= BankRadius * BankRadius
           && MathF.Abs(feet.Y - Bank.Y) < 0.6f
           && gameInReach() == true && clearSight(feet + Vector3.UnitY, node + Vector3.UnitY);
}
