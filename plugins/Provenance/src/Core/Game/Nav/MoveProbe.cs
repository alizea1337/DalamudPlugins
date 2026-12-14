using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Provenance.Core.Logic.Nav.Move;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// The movement measuring tests (<c>/prov nav move &lt;test&gt;</c>, <c>list</c>, <c>stop</c>): a scripted series of inputs
/// (<see cref="MoveTests"/>) through the navigator's direct drive, every frame written to the debug log (time, feet, rotation,
/// off the ground, the move state) for the movement model. Only on foot, standing, outside a fight, with open floor ahead and
/// to the side; the player's own input stops it at once (the drive notices it), and every test ends by its time limit.
/// </summary>
/// <remarks>Framework thread; the character is read fresh each frame and no pointer is kept. The log holds positions and numbers, no name.</remarks>
internal sealed unsafe class MoveProbe
{
    private const string Area = "move";
    private const float Side = 8f, Behind = 3f;
    private static readonly float WalkableCos = MathF.Cos(56f * MathF.PI / 180f);

    private const double FaceSeconds = 0.8;
    private readonly System.Collections.Generic.Queue<string> queue = new();
    private double nextAt;
    /// <summary>Where a queue started, and in which zone: every queued test walks back here first, so the tests don't drift
    /// across the map (55 tests once carried the character 60 yalms and through a city gate).</summary>
    private Vector3? home;
    private uint homeZone;
    private double homeWalkSince = -1;

    private MoveTestRun? run;
    private float face;
    private MoveTest? test;
    private double started;
    private int frames;

    public bool On => run != null;

    /// <summary>A test running, being prepared, or queued (with the walk back between tests).</summary>
    public bool Active => run != null || pending != null || queue.Count > 0 || homeWalkSince >= 0;

    public void Command(string what)
    {
        if (what is "" or "list")
        {
            Services.Chat.Print("[Provenance] Movement tests: " + string.Join(", ", MoveTests.All.Select(t => t.Name)) + ". /prov nav move <test> runs one facing open floor; /prov nav move stop ends it.");
            foreach (var t in MoveTests.All) DebugLog.Write(Area, $"test {t.Name}: {t.What}");
            return;
        }
        if (what.StartsWith("all", StringComparison.Ordinal))
        {
            // all, or allN: every test N times (5 at most), in rounds.
            var times = what.Length > 3 && int.TryParse(what[3..], out var n) ? Math.Clamp(n, 1, 5) : 1;
            queue.Clear();
            for (var k = 0; k < times; k++)
                foreach (var t in MoveTests.All) queue.Enqueue(t.Name);
            home = Services.Objects.LocalPlayer?.Position;
            homeZone = Services.ClientState.TerritoryType;
            homeWalkSince = -1;
            DebugLog.Write(Area, $"all: {queue.Count} tests queued, each from {(home is { } at ? Show(at) : "here")}");
            Command(queue.Dequeue());
            return;
        }
        if (what == "stop")
        {
            if (run == null && Active) Services.Chat.Print("[Provenance] Movement tests stopped.");
            queue.Clear();
            if (homeWalkSince >= 0) { Navigator.Stop(); homeWalkSince = -1; }
            if (pending != null) { if (walkTo != null) Navigator.Stop(); Abandon("stopped"); }
            Finish("stopped");
            return;
        }
        var chosen = MoveTests.All.FirstOrDefault(t => t.Name == what);
        if (chosen == null)
        {
            Services.Chat.PrintError($"[Provenance] No movement test called {what}. /prov nav move list names them.");
            return;
        }
        if (On) Finish("replaced");
        if (Services.Objects.LocalPlayer is not { } me) return;
        var c = Services.Condition;
        if (c[ConditionFlag.Mounted] || c[ConditionFlag.InFlight] || c[ConditionFlag.Swimming] || c[ConditionFlag.InCombat] || Navigator.Busy)
        {
            Services.Chat.PrintError("[Provenance] Movement tests run on foot, out of a fight, with no trip under way.");
            // The rest of a queue would be refused the same way, one chat line a frame.
            queue.Clear();
            home = null;
            return;
        }
        pending = chosen;
        if (OpenHeading(me.Position, me.Rotation, chosen) is { } heading)
        {
            Start(chosen, heading, me.Position);
            return;
        }
        // Not here: the nearest open patch within reach, looked for a few spots a frame, then walked to.
        candidates.Clear();
        for (var ring = 3f; ring <= SearchRadius; ring += 3f)
        {
            var count = (int)MathF.Ceiling(2 * MathF.PI * ring / 3f);
            for (var i = 0; i < count; i++)
            {
                var a = i * 2 * MathF.PI / count;
                candidates.Add(me.Position + new Vector3(MathF.Sin(a) * ring, 0, MathF.Cos(a) * ring));
            }
        }
        searched = 0;
        searchStart = Now;
        DebugLog.Write(Area, string.Create(CultureInfo.InvariantCulture, $"test {chosen.Name}: no open floor at {Show(me.Position)}, looking within {SearchRadius:0} yalms ({candidates.Count} spots)"));
        Services.Chat.Print($"[Provenance] Looking for open floor nearby for the movement test {chosen.Name}.");
    }

    private const float SearchRadius = 45f;
    private const int SpotsPerFrame = 3;
    private static readonly TimeSpan WalkLimit = TimeSpan.FromSeconds(60);
    private readonly System.Collections.Generic.List<Vector3> candidates = new();
    private int searched;
    private double searchStart;
    private MoveTest? pending;
    private Vector3? walkTo;
    private float walkHeading;

    /// <summary>The first heading from <paramref name="first"/> round the compass with the floor the test needs, or null.</summary>
    private static float? OpenHeading(Vector3 at, float first, MoveTest t)
    {
        var side = t.Steps.Any(st => st.Turn is > 0f and < 180f) ? Side : 1.5f;
        for (var k = 0; k < 24; k++)
        {
            var h = first + k * MathF.PI / 12;
            if (Blocked(at, h, side, t.Room) == null) return h;
        }
        return null;
    }

    private void Start(MoveTest chosen, float heading, Vector3 at)
    {
        pending = null;
        walkTo = null;
        candidates.Clear();
        test = chosen;
        run = new MoveTestRun(chosen, heading);
        face = heading;
        started = Now + FaceSeconds;
        frames = 0;
        var me = Services.Objects.LocalPlayer;
        DebugLog.Write(Area, string.Create(CultureInfo.InvariantCulture,
            $"test {chosen.Name} ({chosen.What}) from {Show(at)} heading {heading:0.000}, {Framework.Instance()->FrameRate:0} fps, sprint {(me?.StatusList.Any(s => s.StatusId == 50) == true ? 1 : 0)}"));
    }

    /// <summary>A frame of looking for open floor, or of walking to it; true while either is under way.</summary>
    private bool Prepare()
    {
        if (pending is not { } t) return false;
        if (Services.Objects.LocalPlayer is not { } me) { Abandon("no character"); return true; }
        if (walkTo is { } spot)
        {
            if (Navigator.Busy)
            {
                if (Now - searchStart > WalkLimit.TotalSeconds) { Navigator.Stop(); Abandon("the walk to open floor took too long"); }
                return true;
            }
            if (Vector3.Distance(me.Position, spot) <= 1.5f && OpenHeading(me.Position, walkHeading, t) is { } h) Start(t, h, me.Position);
            else { walkTo = null; DebugLog.Write(Area, $"walk to {Show(spot)} ended at {Show(me.Position)}; looking on"); }
            return true;
        }
        for (var n = 0; n < SpotsPerFrame && searched < candidates.Count; n++, searched++)
        {
            var c = candidates[searched];
            if (!BGCollisionModule.RaycastMaterialFilter(c + Vector3.UnitY * 8f, -Vector3.UnitY, out var hit, 16f) || !Level(hit.V1, hit.V2, hit.V3, hit.Normal)) continue;
            var floor = hit.Point;
            if (OpenHeading(floor, me.Rotation, t) is not { } heading) continue;
            if (!Navigator.MoveTo(floor, false, mayMount: false)) continue;
            walkTo = floor;
            walkHeading = heading;
            searchStart = Now;
            searched++;
            DebugLog.Write(Area, string.Create(CultureInfo.InvariantCulture, $"open floor at {Show(floor)} heading {heading:0.00}: walking there"));
            return true;
        }
        if (searched >= candidates.Count) Abandon($"no open floor within {SearchRadius:0} yalms");
        return true;
    }

    private void Abandon(string why)
    {
        DebugLog.Write(Area, $"test {pending?.Name} not run: {why}");
        Services.Chat.PrintError($"[Provenance] Movement test {pending?.Name} not run: {why}. Stand on open, level ground and try again.");
        pending = null;
        walkTo = null;
        candidates.Clear();
        queue.Clear();
        home = null;
    }

    private static double Now => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    public void Tick()
    {
        if (run == null && pending == null && queue.Count > 0 && Now >= nextAt)
        {
            if (!BackHome()) Command(queue.Dequeue());
            return;
        }
        if (run != null && home != null && Services.ClientState.TerritoryType != homeZone)
        {
            Finish("the zone changed");
            return;
        }
        if (Prepare()) return;
        if (run == null) return;
        if (Services.Objects.LocalPlayer is not { } me)
        {
            Finish("no character");
            return;
        }
        var character = (GameCharacter*)me.Address;
        var c = Services.Condition;
        var airborne = c[ConditionFlag.Jumping] || c[ConditionFlag.Jumping61] || character->IsJumping();
        var time = Now - started;
        if (time < 0)
        {
            // Turned to the test's heading on the spot first.
            if (!Navigator.Drive(face, false, false)) Finish($"the drive stopped: {Navigator.DriveStopped}");
            else Navigator.Face(face);
            return;
        }
        var order = run.Next(new MoveFrame(time, me.Position, airborne));
        frames++;
        DebugLog.Write(Area, string.Create(CultureInfo.InvariantCulture,
            $"f {time:0.000} {me.Position.X:0.000} {me.Position.Y:0.000} {me.Position.Z:0.000} r {me.Rotation:0.0000} a {(airborne ? 1 : 0)} s {JumpLog.ReadMoveState(me.Address)} in {(order.Move ? (order.Walk ? "w" : "m") : "-")}{(order.Jump ? "j" : "")} h {order.Heading:0.0000} step {run.StepsDone}"));
        if (order.Done)
        {
            Finish("done");
            return;
        }
        if (!Navigator.Drive(order.Heading, order.Walk, order.Move))
        {
            Finish($"the drive stopped: {Navigator.DriveStopped}");
            return;
        }
        // A refused jump never lifts off, so the steps waiting for the lift-off or the landing would hold forward to the
        // test's time limit, far past the floor that was checked: the test ends here.
        if (order.Jump && !Navigator.Jump()) Finish("the game refused the jump");
    }

    /// <summary>A frame of walking back to where the queue started; false once there (within 2 yalms) and the next test may start.</summary>
    private bool BackHome()
    {
        if (home is not { } spot) return false;
        if (Services.ClientState.TerritoryType != homeZone || Services.Objects.LocalPlayer is not { } me)
        {
            DebugLog.Write(Area, $"queue stopped: the character left the zone the tests started in ({queue.Count} tests not run)");
            Services.Chat.PrintError("[Provenance] Movement tests stopped: the character left the zone they started in.");
            queue.Clear();
            home = null;
            homeWalkSince = -1;
            return true;
        }
        if (Vector3.Distance(me.Position, spot) <= 2f)
        {
            if (homeWalkSince < 0) return false;
            // Back from a walk: the game still turns the character towards where it walked, and a test that faced its heading
            // now would see that turn as the player's. A second's pause lets it finish, as the pause between tests does.
            if (Navigator.Busy) Navigator.Stop();
            homeWalkSince = -1;
            nextAt = Now + 1.0;
            return true;
        }
        if (homeWalkSince < 0)
        {
            if (Navigator.Busy || !Navigator.MoveTo(spot, false, mayMount: false))
            {
                DebugLog.Write(Area, $"queue stopped: can't walk back to {Show(spot)} from {Show(me.Position)}");
                queue.Clear();
                home = null;
                return true;
            }
            homeWalkSince = Now;
            return true;
        }
        if (Now - homeWalkSince > WalkLimit.TotalSeconds || !Navigator.Busy)
        {
            if (Navigator.Busy) Navigator.Stop();
            DebugLog.Write(Area, $"queue stopped: the walk back to {Show(spot)} ended at {Show(me.Position)}");
            queue.Clear();
            home = null;
            homeWalkSince = -1;
        }
        return true;
    }

    private void Finish(string why)
    {
        if (run == null) return;
        Navigator.Release();
        DebugLog.Write(Area, $"test {test?.Name} ended ({why}) after {frames} frames");
        Services.Chat.Print($"[Provenance] Movement test {test?.Name} ended ({why}).");
        run = null;
        test = null;
        if (why == "done" && queue.Count > 0) nextAt = Now + 0.6;
        else if (why != "done") queue.Clear();
        if (queue.Count == 0) home = null;
    }

    /// <summary>Why the floor round the character won't do, or null: open and level ahead, to the left (rotation +90°) and a little behind.</summary>
    private static string? Blocked(Vector3 at, float rotation, float side, float ahead)
    {
        Vector3 Dir(float r) => new(MathF.Sin(r), 0, MathF.Cos(r));
        foreach (var (dir, length, name) in new[] { (Dir(rotation), ahead, "ahead"), (Dir(rotation + MathF.PI / 2), side, "to the left"), (Dir(rotation - MathF.PI / 2), 1.5f, "to the right"), (-Dir(rotation), Behind, "behind") })
        {
            foreach (var lift in new[] { 0.5f, 1.5f })
                if (BGCollisionModule.RaycastMaterialFilter(at + Vector3.UnitY * lift, dir, out _, length)) return $"something solid {name}";
            for (var d = 0.5f; d <= length; d += 0.5f)
            {
                var p = at + dir * d;
                if (!BGCollisionModule.RaycastMaterialFilter(p + Vector3.UnitY * 0.6f, -Vector3.UnitY, out var hit, 1.2f) || !Level(hit.V1, hit.V2, hit.V3, hit.Normal))
                    return $"no level floor {name} at {d:0.0} yalms";
            }
        }
        return null;
    }

    /// <summary>The hit face is level enough to stand on: its triangle's normal (a primitive collider has only its own), either way up.</summary>
    private static bool Level(Vector3 a, Vector3 b, Vector3 c, Vector3 colliderNormal)
    {
        var n = Vector3.Cross(b - a, c - a);
        if (n.LengthSquared() < 1e-6f) n = colliderNormal;
        return n.LengthSquared() > 1e-6f && MathF.Abs(Vector3.Normalize(n).Y) >= WalkableCos;
    }

    private static string Show(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"({v.X:0.00}, {v.Y:0.00}, {v.Z:0.00})");
}
