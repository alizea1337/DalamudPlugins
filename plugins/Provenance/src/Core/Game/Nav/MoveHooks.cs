using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using Provenance.Core.Logic.Diagnostics;
using Provenance.Core.Logic.Nav.Move;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// Provenance's own movement input: hooks on the functions where the game reads the local player's movement input for
/// walking (and riding, swimming on the surface) and for flying (and diving), and, only with the setting on, on the one
/// where it reads the camera's input. The game reads the input first; when there was none and a trip steers, the
/// direction along the trip's heading is put in its place, so the game itself moves the character (its own collision,
/// speed and networking), exactly as if a stick were held. Input that was there already is left alone and noted
/// (<see cref="Input"/>: the player's when a movement key, the stick or auto-run is held, else another plugin's); the
/// trip stops. Created disabled, enabled only while a trip moves, disabled when it ends.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is put in unless the navigator steered on this frame or the one before (<see cref="Steer"/> stamps the
/// game's frame counter): should the navigator stop being ticked, the override goes quiet by itself. A detour never
/// throws into the game: on any error the override switches itself off (<see cref="Fault"/>) and the navigator ends the
/// trip and disables the hooks on its next frame.
/// </para>
/// <para>
/// None of these functions is in FFXIVClientStructs; their signatures and argument lists are facts from the research
/// (our navigation research notes, `.scratch/own-navigation/research/`, and `nav-research-priorart.md` §2.2). Walk and fly input and the two "is input enabled"
/// checks were checked against BossMod's <c>Framework/MovementOverride.cs</c> (BSD-3, credited in NOTICE.md), which
/// carries the same ones: walk input <c>E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D</c>, fly input
/// <c>E8 ?? ?? ?? ?? 0F B6 0D ?? ?? ?? ?? B8</c> (a 0x18-byte result: Forward, Left, Up = pitch in radians, Turn, ...),
/// the checks <c>E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C</c> and <c>E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F</c> (called, not
/// hooked). The camera input function <c>48 8B C4 53 48 81 EC ?? ?? ?? ?? 44 0F 29 50 ??</c> with
/// <c>(camera, input mode, speed H, speed V)</c> is a fact from the research only; the object it gets is ClientStructs'
/// <see cref="Camera"/> (<c>DirH</c> 0x140, <c>InputDeltaH</c> 0x150). Every detour here is Provenance's own code. The
/// input direction is seen from the character's rotation, or with the "Legacy" movement type from the camera (its
/// <c>DirH</c> plus half a turn).
/// </para>
/// </remarks>
internal sealed unsafe class MoveHooks : IDisposable
{
    private const string WalkSignature = "E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D";
    private const string FlySignature = "E8 ?? ?? ?? ?? 0F B6 0D ?? ?? ?? ?? B8";
    private const string InputEnabled1Signature = "E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C";
    private const string InputEnabled2Signature = "E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F";
    private const string CameraSignature = "48 8B C4 53 48 81 EC ?? ?? ?? ?? 44 0F 29 50 ??";
    /// <summary>Every pattern the movement looks for (for the self-check, which looks for them one a frame first).</summary>
    public static readonly string[] Patterns = { WalkSignature, FlySignature, InputEnabled1Signature, InputEnabled2Signature, CameraSignature };

    /// <summary>The camera turns at most this fast (radians a second), easing off as it comes round.</summary>
    private const float CameraTurn = 100f * MathF.PI / 180f;
    /// <summary>A stick pushed further than this (of about 100) is the player's.</summary>
    private const int StickDeadZone = 15;

    /// <summary>The movement inputs that are the player's when held: keys, buttons, both mouse buttons.</summary>
    private static readonly InputId[] MoveInputs =
    {
        InputId.MOVE_FORE, InputId.MOVE_BACK, InputId.MOVE_LEFT, InputId.MOVE_RIGHT, InputId.MOVE_STRIFE_L, InputId.MOVE_STRIFE_R,
        InputId.MOVE_AND_STEER, InputId.JUMP, InputId.MOVE_DESCENT, InputId.MOVE_ANGLE_RISING, InputId.MOVE_ANGLE_DESCENT,
    };

    [StructLayout(LayoutKind.Explicit, Size = 0x18)]
    private struct FlyInput
    {
        [FieldOffset(0x0)] public float Forward;
        [FieldOffset(0x4)] public float Left;
        [FieldOffset(0x8)] public float Up;
    }

    private delegate void WalkDelegate(void* self, float* sumLeft, float* sumForward, float* sumTurnLeft, byte* haveBackwardOrStrafe, byte* a6, byte additive);
    private delegate void FlyDelegate(void* self, FlyInput* result);
    private delegate void CameraDelegate(Camera* self, int inputMode, float speedH, float speedV);

    private Hook<WalkDelegate>? walk;
    private Hook<FlyDelegate>? fly;
    private Hook<CameraDelegate>? camera;
    private delegate* unmanaged<void*, byte> inputEnabled1;
    private delegate* unmanaged<void*, byte> inputEnabled2;
    private bool tried;
    private bool disposed;
    /// <summary>The override acts: enabled for a trip, and nothing has gone wrong.</summary>
    private volatile bool active;
    /// <summary>The game's frame on which the navigator last steered.</summary>
    private uint steeredFrame;
    /// <summary>The movement hooks are enabled (the override may still be quiet).</summary>
    private bool enabled;
    private bool cameraOn;
    private bool move;
    private float heading;
    private float pitch;
    private float push = 1f;

    /// <summary>Why the hooks can't be used (not found), or null.</summary>
    public string? Failure { get; private set; }

    /// <summary>A detour failed: the override is off; the error's type for the log.</summary>
    public string? Fault { get; private set; }

    /// <summary>Movement input that was there before ours, since <see cref="Enable"/>: whose it looked like.</summary>
    public InputSeen Input { get; private set; }

    /// <summary>
    /// The game read turning input of its own since <see cref="Enable"/> (A and D turn the character with the "Standard" movement
    /// type, and our input never turns): only a direct drive treats it as the player taking over, a trip's own turns are left alone.
    /// </summary>
    public bool Turned { get; private set; }

    /// <summary>The game's frame on which our input was last put in.</summary>
    public uint InjectedFrame { get; private set; }

    /// <summary>The hooks are enabled for a trip and acting.</summary>
    public bool Active => active;

    /// <summary>"Legacy" movement: the input is seen from the camera, not the character.</summary>
    public bool Legacy { get; set; }

    /// <summary>The camera hook was found: the camera setting can act.</summary>
    public bool HasCamera => camera != null;

    public bool Ready => walk != null && fly != null && !disposed;

    /// <summary>The game's frame counter.</summary>
    public static uint Frame
    {
        get
        {
            var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
            return framework == null ? 0 : framework->FrameCounter;
        }
    }

    /// <summary>Finds the functions and creates the hooks, disabled (once). False with <see cref="Failure"/> when the movement ones are missing.</summary>
    public bool Ensure()
    {
        if (disposed) return false;
        if (tried) return Ready;
        tried = true;
        try
        {
            if (Scan(InputEnabled1Signature, "first input check") is var e1 and not 0
                && Scan(InputEnabled2Signature, "second input check") is var e2 and not 0
                && Scan(WalkSignature, "walking input") is var w and not 0
                && Scan(FlySignature, "flying input") is var f and not 0)
            {
                inputEnabled1 = (delegate* unmanaged<void*, byte>)e1;
                inputEnabled2 = (delegate* unmanaged<void*, byte>)e2;
                walk = Services.GameInterop.HookFromAddress<WalkDelegate>(w, WalkDetour);
                fly = Services.GameInterop.HookFromAddress<FlyDelegate>(f, FlyDetour);
            }
            // The camera is optional: without it the setting does nothing.
            if (Scan(CameraSignature, "camera input") is var c and not 0)
                camera = Services.GameInterop.HookFromAddress<CameraDelegate>(c, CameraDetour);
        }
        catch (Exception e)
        {
            Services.Log.Error(e, "Setting up Provenance's movement hooks failed");
        }
        if (!Ready)
        {
            Failure = L($"Provenance can't move the character: the game's {missing ?? L("movement input")} (the game may have been updated). Wait for a Provenance update.");
            walk?.Dispose();
            fly?.Dispose();
            walk = null;
            fly = null;
        }
        return Ready;
    }

    /// <summary>
    /// For <c>/prov selfcheck</c>, only reading: each pattern matches exactly once and leads into the game's code; the
    /// hooks are reported as made, failed, or (not made yet) checked once they are: the navigator makes them on its first frame
    /// after Provenance loads. It never makes a hook. Framework
    /// thread (the hooks' state and Dalamud's scanner are only touched there).
    /// </summary>
    public IEnumerable<CheckItem> SelfCheck()
    {
        const string feature = "Own navigation";
        const string moves = "own navigation can't move the character until a Provenance update fixes it (runs that move don't start, trips stop with that reason)";
        const string turns = "the setting that turns the camera does nothing";
        yield return GameChecks.Signature(feature, "walking input", WalkSignature, moves);
        yield return GameChecks.Signature(feature, "flying input", FlySignature, moves);
        yield return GameChecks.Signature(feature, "first input check", InputEnabled1Signature, moves);
        yield return GameChecks.Signature(feature, "second input check", InputEnabled2Signature, moves);
        yield return GameChecks.Signature(feature, "camera input", CameraSignature, turns);
        if (!tried)
        {
            yield return new CheckItem(feature, CheckKind.Hook, "walking, flying and camera input", CheckState.WhenSeen, "made on the first frame after Provenance loads");
            yield break;
        }
        yield return Ready
            ? CheckItem.Ok(feature, CheckKind.Hook, "walking and flying input (made)")
            : CheckItem.Broken(feature, CheckKind.Hook, "walking and flying input", Failure ?? "the walking and flying hooks couldn't be made", moves);
        yield return HasCamera
            ? CheckItem.Ok(feature, CheckKind.Hook, "camera input (made)")
            : CheckItem.Broken(feature, CheckKind.Hook, "camera input", "the camera hook couldn't be made", turns);
    }

    /// <summary>The first pattern that couldn't be used, in words, for <see cref="Failure"/>.</summary>
    private string? missing;

    /// <summary>The address of a pattern that matches exactly once; 0 (and the reason noted) otherwise: never the first of several.</summary>
    private nint Scan(string signature, string what)
    {
        var found = Signatures.Unique(signature, out var why);
        if (found != 0) return found;
        missing ??= $"{what} {why}";
        Services.Log.Error($"Provenance's movement: {what} {why} (signature {signature})");
        return 0;
    }

    /// <summary>A trip starts moving the character: the hooks act from the next frame (a fault before is forgotten).</summary>
    public void Enable(bool turnCamera)
    {
        if (!Ready) return;
        Fault = null;
        Input = InputSeen.None;
        Turned = false;
        move = false;
        walk!.Enable();
        fly!.Enable();
        enabled = true;
        Camera(turnCamera);
        active = true;
    }

    /// <summary>Nothing is put in any more, the hooks are off.</summary>
    public void Disable()
    {
        active = false;
        move = false;
        if (disposed || !enabled) return;
        enabled = false;
        cameraOn = false;
        walk?.Disable();
        fly?.Disable();
        camera?.Disable();
    }

    /// <summary>The camera setting, while the hooks are on.</summary>
    public void Camera(bool turn)
    {
        if (camera == null || disposed || !enabled || turn == cameraOn) return;
        cameraOn = turn;
        if (turn) camera.Enable();
        else camera.Disable();
    }

    /// <summary>What to put in this frame (and the next, at most): stamped with the game's frame.</summary>
    /// <param name="pushNow">
    /// How far the input is pushed (0 to 1), as a stick tilted that far gives it: below 1 only for a creep round on the spot
    /// (<see cref="Trip.CreepInput"/>), as the game turns a character only while it gets movement input.
    /// </param>
    public void Steer(bool moveNow, float headingNow, float pitchNow, float pushNow = 1f)
    {
        steeredFrame = Frame;
        move = moveNow;
        heading = headingNow;
        pitch = pitchNow;
        push = Math.Clamp(pushNow, 0f, 1f);
    }

    /// <summary>Whether to put our input in now: steered on this frame or the one before, else the override goes quiet.</summary>
    private bool Steering()
    {
        if (!move) return false;
        if (Frame - steeredFrame <= 1) return true;
        active = false;
        move = false;
        return false;
    }

    private void WalkDetour(void* self, float* sumLeft, float* sumForward, float* sumTurnLeft, byte* haveBackwardOrStrafe, byte* a6, byte additive)
    {
        walk!.Original(self, sumLeft, sumForward, sumTurnLeft, haveBackwardOrStrafe, a6, additive);
        if (!active) return;
        try
        {
            // The game reads input in more than one pass; only the plain one is ours to fill.
            if (additive != 0) return;
            if (*sumTurnLeft != 0) Turned = true;
            if (*sumLeft != 0 || *sumForward != 0)
            {
                Noticed();
                return;
            }
            if (!Steering() || inputEnabled1(self) == 0 || inputEnabled2(self) == 0) return;
            if (Reference() is not { } reference) return;
            var (left, forward) = Logic.Nav.Move.Heading.Input(heading, reference);
            *sumLeft = left * push;
            *sumForward = forward * push;
            InjectedFrame = Frame;
        }
        catch (Exception e)
        {
            Broke(e);
        }
    }

    private void FlyDetour(void* self, FlyInput* result)
    {
        fly!.Original(self, result);
        if (!active) return;
        try
        {
            if (result->Forward != 0 || result->Left != 0 || result->Up != 0)
            {
                Noticed();
                return;
            }
            if (!Steering() || Reference() is not { } reference) return;
            var (left, forward) = Logic.Nav.Move.Heading.Input(heading, reference);
            result->Forward = forward * push;
            result->Left = left * push;
            result->Up = pitch;
            InjectedFrame = Frame;
        }
        catch (Exception e)
        {
            Broke(e);
        }
    }

    private void CameraDetour(Camera* self, int inputMode, float speedH, float speedV)
    {
        camera!.Original(self, inputMode, speedH, speedV);
        if (!active || !move) return;
        try
        {
            // Only while the player isn't turning the camera, and not in first person.
            if (inputMode != 0 || self == null || self->ControlMode == CameraControlMode.FirstPerson || Frame - steeredFrame > 1) return;
            var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
            var dt = framework == null ? 1 / 60f : Math.Clamp(framework->FrameDeltaTime, 0f, 0.1f);
            // The camera sits behind the character: it looks along DirH plus half a turn.
            var off = Logic.Nav.Move.Heading.Wrap(heading + MathF.PI - self->DirH);
            var most = MathF.Min(CameraTurn, MathF.Abs(off) * 2f) * dt;
            self->InputDeltaH = Math.Clamp(off, -most, most);
        }
        catch (Exception e)
        {
            Broke(e);
        }
    }

    /// <summary>Input that was there before ours: the player's when they hold a movement key, the stick or auto-run, else something else's.</summary>
    private void Noticed()
    {
        if (Input == InputSeen.Player) return;
        Input = PlayerHolds() ? InputSeen.Player : InputSeen.Other;
    }

    private static bool PlayerHolds()
    {
        if (InputManager.IsAutoRunning()) return true;
        var ui = UIModule.Instance();
        var input = ui == null ? null : ui->GetUIInputData();
        if (input == null) return false;
        foreach (var id in MoveInputs)
            if (input->IsInputIdDown(id)) return true;
        var pad = input->GamepadInputs;
        return Math.Abs(pad.LeftStickX) > StickDeadZone || Math.Abs(pad.LeftStickY) > StickDeadZone;
    }

    /// <summary>The inputs that turn or lift the character without moving it: the turn keys, Jump, both mouse buttons held to run.</summary>
    private static readonly InputId[] TurnInputs = { InputId.MOVE_LEFT, InputId.MOVE_RIGHT, InputId.JUMP, InputId.MOVE_AND_STEER };

    /// <summary>
    /// The player turns or jumps right now, which the movement hooks never see as movement: a turn key, Jump, the right mouse
    /// button (dragging it turns the character with the camera), or auto-run (FFXIVClientStructs' <c>UIInputData</c> and
    /// <c>InputManager</c>). For a direct drive, whose caller turns and jumps the character itself. Framework thread.
    /// </summary>
    public static bool PlayerTurnsOrJumps()
    {
        if (InputManager.IsAutoRunning()) return true;
        var ui = UIModule.Instance();
        var input = ui == null ? null : ui->GetUIInputData();
        if (input == null) return false;
        foreach (var id in TurnInputs)
            if (input->IsInputIdDown(id)) return true;
        return (input->CursorInputs.MouseButtonHeldFlags & MouseButtonFlags.RBUTTON) != 0;
    }

    /// <summary>The heading the game's input is seen from: the camera's with "Legacy" movement, else the character's.</summary>
    private float? Reference()
    {
        if (Legacy)
        {
            var manager = CameraManager.Instance();
            var cam = manager == null ? null : manager->GetActiveCamera();
            return cam == null ? null : cam->DirH + MathF.PI;
        }
        var me = Control.GetLocalPlayer();
        return me == null ? null : me->Rotation;
    }

    private void Broke(Exception e)
    {
        active = false;
        move = false;
        if (Fault != null) return;
        Fault = e.GetType().Name;
        try { Services.Log.Error(e, "Provenance's movement override failed; it is off until the next trip"); }
        catch { /* never into the game */ }
    }

    public void Dispose()
    {
        disposed = true;
        active = false;
        walk?.Dispose();
        fly?.Dispose();
        camera?.Dispose();
        walk = null;
        fly = null;
        camera = null;
    }
}
