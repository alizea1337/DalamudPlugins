using System;

namespace Provenance.Modules.Sightseeing;

/// <summary>The player's choices for trips started on the Sightseeing page.</summary>
[Serializable]
public sealed class SightseeingSettings
{
    /// <summary>At the vista, step into the spot, wait for the time and weather, and use the emote once (plus one retry).</summary>
    public bool FinishVistas { get; set; } = true;

    /// <summary>With <see cref="FinishVistas"/> on, climb the jump puzzles Provenance has a recorded route for.</summary>
    public bool ClimbJumpPuzzles { get; set; } = true;
}
