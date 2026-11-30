using System;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using Provenance.Core.Logic.Nav.Move;

namespace Provenance.Core.Game.Nav;

/// <summary>
/// Provenance's own movement input: hooks on the functions where the game reads the local player's movement input for
/// walking (and riding, swimming on the surface) and for flying (and diving), and, only with the setting on, on the one
/// where it reads the camera's input. The game reads the player's input first; when the player gave none and a trip
/// steers, the direction along the trip's heading is put in its place, so the game itself moves the character (its own
/// collision, speed and networking), exactly as if a stick were held. Any input of the player's own is left alone and
/// noted (<see cref="PlayerInput"/>): the trip stops. Created disabled, enabled only while a trip runs, disabled when it
/// ends. A detour never throws into the game: on any error the override switches itself off (<see cref="Fault"/>) and
/// the navigator stops the trip and disables the hooks on its next frame.
/// </summary>
/// <remarks>
/// None of these functions is in FFXIVClientStructs. Signatures and argument lists are facts from the research
/// (`nav-research-vnavmesh.md` §7, `nav-research-priorart.md` §2.2), checked against BossMod's
/// <c>Framework/MovementOverride.cs</c> (BSD-3), which carries the same ones: walk input
/// <c>E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D</c>, fly input <c>E8 ?? ?? ?? ?? 0F B6 0D ?? ?? ?? ?? B8</c> (a 0x18-byte result:
/// Forward, Left, Up = pitch in radians, Turn, ...), the two "is input enabled" checks <c>E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C</c>
/// and <c>E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F</c> (called, not hooked), camera input
/// <c>48 8B C4 53 48 81 EC ?? ?? ?? ?? 44 0F 29 50 ??</c>. The camera object it gets is ClientStructs'
/// <see cref="Camera"/> (<c>DirH</c> 0x140, <c>InputDeltaH</c> 0x150). The input direction is seen from the character's
/// rotation, or with the "Legacy" movement type from the camera (its <c>DirH</c> plus half a turn).
/// </remarks>
internal sealed unsafe class MoveHooks : IDisposable
{
    private const string WalkSignature = "E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D";
    private const string FlySignature = "E8 ?? ?? ?? ?? 0F B6 0D ?? ?? ?? ?? B8";
    private const string InputEnabled1Signature = "E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C";
    private const string InputEnabled2Signature = "E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F";
    private const string CameraSignature = "48 8B C4 53 48 81 EC ?? ?? ?? ?? 44 0F 29 50 ??";
    /// <summary>The camera turns at most this fast (radians a second), easing off as it comes round.</summary>
    private const float CameraTurn = 100f * MathF.PI / 180f;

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
    /// <summary>The override acts (a trip runs and nothing has gone wrong).</summary>
    private volatile bool active;

    /// <summary>Why the hooks can't be used (not found), or null.</summary>
    public string? Failure { get; private set; }

    /// <summary>A detour failed: the override is off; the error's type for the log.</summary>
    public string? Fault { get; private set; }

    /// <summary>The player gave movement input of their own while a trip steered (cleared by <see cref="Enable"/>).</summary>
    public bool PlayerInput { get; private set; }

    /// <summary>Move along <see cref="Heading"/> now (false: a pause, nothing is put in).</summary>
    public bool Move { get; set; }

    /// <summary>The heading to move along (the game's rotation).</summary>
    public float Heading { get; set; }

    /// <summary>The pitch in the air or under water, in radians (positive climbs).</summary>
    public float Pitch { get; set; }

    /// <summary>"Legacy" movement: the input is seen from the camera, not the character.</summary>
    public bool Legacy { get; set; }

    /// <summary>Turn the camera the way the character is going (the setting).</summary>
    public bool TurnCamera { get; set; }

    /// <summary>The camera hook, when it was found; the setting is offered only then.</summary>
    public bool CanTurnCamera => camera != null;

    public bool Ready => walk != null && fly != null && !disposed;

    /// <summary>Finds the functions and creates the hooks, disabled (once). False with <see cref="Failure"/> when the movement ones are missing.</summary>
    public bool Ensure()
    {
        if (disposed) return false;
        if (tried) return Ready;
        tried = true;
        try
        {
            if (Scan(InputEnabled1Signature, "the first input check") is var e1 and not 0
                && Scan(InputEnabled2Signature, "the second input check") is var e2 and not 0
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
            Failure = "Provenance's navigation can't move the character: the game's movement input wasn't found (the game may have been updated; wait for a plugin update).";
            walk?.Dispose();
            fly?.Dispose();
            walk = null;
            fly = null;
        }
        return Ready;
    }

    private static nint Scan(string signature, string what)
    {
        if (Services.SigScanner.TryScanText(signature, out var found) && found != 0) return found;
        Services.Log.Error($"Provenance's movement: no address for {what} (signature {signature})");
        return 0;
    }

    /// <summary>A trip starts moving the character: the hooks act from the next frame.</summary>
    public void Enable()
    {
        if (!Ready) return;
        PlayerInput = false;
        Move = false;
        walk!.Enable();
        fly!.Enable();
        if (TurnCamera) camera?.Enable();
        else camera?.Disable();
        active = true;
    }

    /// <summary>The trip ended: nothing is put in any more, the hooks are off.</summary>
    public void Disable()
    {
        active = false;
        Move = false;
        if (disposed) return;
        walk?.Disable();
        fly?.Disable();
        camera?.Disable();
    }

    /// <summary>The camera setting changed while a trip runs.</summary>
    public void CameraSetting(bool on)
    {
        TurnCamera = on;
        if (!active || camera == null) return;
        if (on) camera.Enable();
        else camera.Disable();
    }

    private void WalkDetour(void* self, float* sumLeft, float* sumForward, float* sumTurnLeft, byte* haveBackwardOrStrafe, byte* a6, byte additive)
    {
        walk!.Original(self, sumLeft, sumForward, sumTurnLeft, haveBackwardOrStrafe, a6, additive);
        if (!active) return;
        try
        {
            // The game reads input in more than one pass; only the plain one is ours to fill.
            if (additive != 0) return;
            if (*sumLeft != 0 || *sumForward != 0)
            {
                PlayerInput = true;
                return;
            }
            if (!Move || inputEnabled1(self) == 0 || inputEnabled2(self) == 0) return;
            if (Reference() is not { } reference) return;
            var (left, forward) = Logic.Nav.Move.Heading.Input(Heading, reference);
            *sumLeft = left;
            *sumForward = forward;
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
                PlayerInput = true;
                return;
            }
            if (!Move || Reference() is not { } reference) return;
            var (left, forward) = Logic.Nav.Move.Heading.Input(Heading, reference);
            result->Forward = forward;
            result->Left = left;
            result->Up = Pitch;
        }
        catch (Exception e)
        {
            Broke(e);
        }
    }

    private void CameraDetour(Camera* self, int inputMode, float speedH, float speedV)
    {
        camera!.Original(self, inputMode, speedH, speedV);
        if (!active || !TurnCamera || !Move) return;
        try
        {
            // Only while the player isn't turning the camera, and not in first person.
            if (inputMode != 0 || self == null || self->ControlMode == CameraControlMode.FirstPerson) return;
            var framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
            var dt = framework == null ? 1 / 60f : Math.Clamp(framework->FrameDeltaTime, 0f, 0.1f);
            // The camera sits behind the character: it looks along DirH plus half a turn.
            var off = Logic.Nav.Move.Heading.Wrap(Heading + MathF.PI - self->DirH);
            var most = MathF.Min(CameraTurn, MathF.Abs(off) * 2f) * dt;
            self->InputDeltaH = Math.Clamp(off, -most, most);
        }
        catch (Exception e)
        {
            Broke(e);
        }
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
        Move = false;
        if (Fault != null) return;
        Fault = e.GetType().Name;
        try { Services.Log.Error(e, "Provenance's movement override failed; it is off until the next trip"); }
        catch { /* never into the game */ }
    }

    /// <summary>A new trip after a fault: the override may act again.</summary>
    public void ClearFault() => Fault = null;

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
