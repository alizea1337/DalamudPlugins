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
    internal bool Enabled => JumpAcross > 0 || MaxDrop > 0;
    // From can lie close to a tile seam. Include both its run-up and the far side of a landing's footprint.
    internal float Reach => MathF.Max(RunUp, MathF.Max(JumpAcross + RunSpeed * CrouchTime,
        PressBeforeLip + DropSpeed * MathF.Sqrt(2 * MathF.Max(MaxDrop, 0) / Gravity)));

    internal void AddTo(ref Fnv hash)
    {
        hash.Add(JumpUp);
        hash.Add(JumpAcross);
        hash.Add(MaxDrop);
    }
}
