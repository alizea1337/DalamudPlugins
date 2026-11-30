using System;

namespace Provenance.Core.Logic.Nav.Ground;

/// <summary>Limits for a running character, measured with the movement probe. All distances are in yalms.</summary>
public sealed record JumpSettings
{
    public float JumpUp { get; init; } = 1.5f;
    public float JumpAcross { get; init; } = 4f;
    public float MaxDrop { get; init; } = 6f;
    public const float RunUp = 1.5f;
    internal const float PressBeforeLip = 0.7f;
    internal const float UpSpeed = 10.4f, Gravity = 30f, RunSpeed = 6f, CrouchTime = 0.07f, DropSpeed = 4.5f;
    internal const float MountedRunSpeed = 12f, MountedDropSpeed = 6f, LandingTime = 0.065f;
    // A mount covers 0.84 y in its crouch. Press earlier so it leaves the ground on the same bank.
    public const float MountedKeyLead = (MountedRunSpeed - RunSpeed) * CrouchTime;
    internal const float KeyWindow = 0.3f;
    internal bool Enabled => JumpAcross > 0 || MaxDrop > 0;
    // From can lie close to a tile seam. Include both its run-up and the far side of a landing's footprint.
    internal float Reach(float climb)
    {
        var longestJump = (UpSpeed + MathF.Sqrt(UpSpeed * UpSpeed + 2 * Gravity * climb)) / Gravity;
        var jump = MathF.Max(JumpAcross, MountedRunSpeed * (CrouchTime + longestJump + LandingTime));
        var drop = PressBeforeLip + MountedDropSpeed * (MathF.Sqrt(2 * MathF.Max(MaxDrop, 0) / Gravity) + LandingTime);
        return MathF.Max(RunUp + MountedKeyLead, MathF.Max(jump, drop)) + KeyWindow;
    }

    internal void AddTo(ref Fnv hash)
    {
        hash.Add(JumpUp);
        hash.Add(JumpAcross);
        hash.Add(MaxDrop);
        hash.Add(RunUp);
        hash.Add(PressBeforeLip);
        hash.Add(UpSpeed);
        hash.Add(Gravity);
        hash.Add(RunSpeed);
        hash.Add(DropSpeed);
        hash.Add(MountedRunSpeed);
        hash.Add(MountedDropSpeed);
        hash.Add(CrouchTime);
        hash.Add(LandingTime);
        hash.Add(KeyWindow);
    }
}
