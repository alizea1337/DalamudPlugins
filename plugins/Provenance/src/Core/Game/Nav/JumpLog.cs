using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// The jump and drop measuring log (<c>/prov nav jumplog</c>): while it is on, every jump the player makes and every
/// drop off a ledge is followed frame by frame and written to the debug log (position, height, the game's jumping
/// states), and each ends with one line in the chat and the log: how high it rose above the take-off, how far it went
/// across, how far it came down, how long it took, how fast the character was going at take-off, sprinting or not,
/// mounted or not. The numbers the jump links need (stage 4) come from these. Off by default, and off by itself after
/// ten minutes.
/// </summary>
/// <remarks>
/// Read-only, framework thread, nothing kept but plain numbers. The "move state" byte (<c>Character + 0x1F0 + 0xD0</c>:
/// 0 standing, 1 crouching to jump, 3 rising, 4 at the top, 5 falling) is a fact from another plugin, not named by
/// ClientStructs: it is logged next to the game's own conditions so the log shows whether it can be trusted.
/// </remarks>
internal sealed unsafe class JumpLog
{
    private const string Area = "jump";
    private const int MoveStateOffset = 0x1F0 + 0xD0;
    /// <summary>Feet state sampled from this frame's character. An absent character has no known state.</summary>
    internal static byte ReadMoveState(nint character) => character == 0 ? byte.MaxValue : *((byte*)character + MoveStateOffset);
    private const uint SprintStatus = 50;
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);
    /// <summary>Frames kept from before a take-off (the run-up's speed).</summary>
    private const int Before = 20;
    /// <summary>Frames of one jump at most (a long fall ends the record).</summary>
    private const int MaxFrames = 900;
    /// <summary>A fall counts as a drop once it goes down faster than this, in yalms a second.</summary>
    private const float DropSpeed = 3f;
    /// <summary>Frames on the ground in a row that end a jump or a drop.</summary>
    private const int Landed = 3;

    private readonly record struct Frame(double Time, Vector3 At, bool Jumping, bool Jumping61, bool IsJumping, byte MoveState, bool Sprint, bool Mounted, bool Flying, bool Swimming);

    private readonly Stopwatch clock = new();
    private readonly Queue<Frame> recent = new();
    private readonly List<Frame> airborne = new();
    private Frame? previous;
    private int grounded;
    private int events;

    public bool On { get; private set; }

    public void Toggle()
    {
        if (On) Stop("switched off");
        else
        {
            On = true;
            clock.Restart();
            recent.Clear();
            airborne.Clear();
            previous = null;
            events = 0;
            DebugLog.Write(Area, "jump log on");
            Services.Chat.Print("[Provenance] Jump log on: jump (standing, running, sprinting) and walk off ledges; each jump or drop is summed up here and logged in full. /prov nav jumplog again turns it off (it stops by itself after 10 minutes).");
        }
    }

    private void Stop(string why)
    {
        if (!On) return;
        On = false;
        DebugLog.Write(Area, $"jump log off ({why}), {events} jumps or drops");
        Services.Chat.Print($"[Provenance] Jump log off ({why}): {events} jumps or drops logged.");
    }

    public void Tick()
    {
        if (!On) return;
        if (clock.Elapsed > Limit)
        {
            Stop("ten minutes");
            return;
        }
        if (Services.Objects.LocalPlayer is not { } me) return;
        var character = (GameCharacter*)me.Address;
        if (character == null) return;
        var c = Services.Condition;
        var sprint = false;
        foreach (var s in me.StatusList)
            if (s.StatusId == SprintStatus) sprint = true;
        var frame = new Frame(clock.Elapsed.TotalSeconds, me.Position, c[ConditionFlag.Jumping], c[ConditionFlag.Jumping61], character->IsJumping(),
            ReadMoveState(me.Address), sprint, c[ConditionFlag.Mounted], c[ConditionFlag.InFlight], c[ConditionFlag.Swimming]);

        var falling = previous is { } before && frame.Time > before.Time
                      && (before.At.Y - frame.At.Y) / (frame.Time - before.Time) > DropSpeed;
        var inAir = !frame.Flying && !frame.Swimming
                    && (frame.Jumping || frame.Jumping61 || frame.IsJumping || frame.MoveState is 1 or 3 or 4 or 5 || falling);

        if (airborne.Count == 0)
        {
            if (inAir)
            {
                airborne.AddRange(recent);
                airborne.Add(frame);
                grounded = 0;
            }
        }
        else
        {
            airborne.Add(frame);
            grounded = inAir ? 0 : grounded + 1;
            if (grounded >= Landed || airborne.Count >= MaxFrames || frame.Flying) Finish();
        }

        previous = frame;
        recent.Enqueue(frame);
        while (recent.Count > Before) recent.Dequeue();
    }

    /// <summary>Sums up one jump or drop and logs its frames.</summary>
    private void Finish()
    {
        var frames = airborne.ToArray();
        airborne.Clear();
        // The take-off: the last frame on the ground before the first in the air.
        var first = Array.FindIndex(frames, f => f.Jumping || f.Jumping61 || f.IsJumping || f.MoveState is 1 or 3 or 4 or 5);
        var jumped = first >= 0;
        if (!jumped) first = Math.Min(Before, frames.Length - 1);
        var takeOff = frames[Math.Max(0, first - 1)];
        var landing = frames[Math.Max(0, frames.Length - 1 - Landed)];
        var peak = takeOff.At.Y;
        foreach (var f in frames[first..]) peak = MathF.Max(peak, f.At.Y);
        var across = Vector2.Distance(new Vector2(takeOff.At.X, takeOff.At.Z), new Vector2(landing.At.X, landing.At.Z));
        // The run-up's speed over the frames before the take-off (up to a fifth of a second).
        var start = Array.FindIndex(frames, f => f.Time >= takeOff.Time - 0.2);
        var speed = start >= 0 && takeOff.Time > frames[start].Time
            ? Vector2.Distance(new Vector2(frames[start].At.X, frames[start].At.Z), new Vector2(takeOff.At.X, takeOff.At.Z)) / (takeOff.Time - frames[start].Time)
            : 0;
        events++;
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"{(jumped ? "jump" : "drop")} {events}: up {peak - takeOff.At.Y:0.00} y above the take-off, across {across:0.00} y, down to {landing.At.Y - takeOff.At.Y:+0.00;-0.00} y, "
            + $"{landing.Time - takeOff.Time:0.00} s, run-up {speed:0.0} y/s{(takeOff.Sprint ? ", sprinting" : "")}{(takeOff.Mounted ? ", mounted" : "")}, "
            + $"from {Show(takeOff.At)} to {Show(landing.At)}");
        DebugLog.Write(Area, summary);
        foreach (var f in frames)
            DebugLog.Write(Area, string.Create(CultureInfo.InvariantCulture,
                $"  {f.Time - takeOff.Time:+0.000;-0.000} s {Show(f.At)} jumping {B(f.Jumping)}{B(f.Jumping61)} isjumping {B(f.IsJumping)} state {f.MoveState}{(f.Sprint ? " sprint" : "")}{(f.Mounted ? " mounted" : "")}{(f.Flying ? " flying" : "")}"));
        Services.Chat.Print("[Provenance] " + summary);
    }

    private static string B(bool b) => b ? "1" : "0";

    private static string Show(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"({v.X:0.00}, {v.Y:0.00}, {v.Z:0.00})");
}
