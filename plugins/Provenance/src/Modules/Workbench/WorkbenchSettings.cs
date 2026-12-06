using System;

namespace Provenance.Modules.Workbench;

/// <summary>The player's choices on the Crafter page.</summary>
[Serializable]
public sealed class WorkbenchSettings
{
    /// <summary>The recipe last seen open in the game's crafting log (0: none yet), kept so the page still shows it after a restart.</summary>
    public uint Recipe { get; set; }

    /// <summary>How many crafts to make.</summary>
    public int Crafts { get; set; } = 1;

    /// <summary>Craft as many as the bags allow instead of <see cref="Crafts"/>.</summary>
    public bool AsManyAsPossible { get; set; }

    /// <summary>Aim for high quality: a quality rotation for the recipe and the parts crafted for it. Off: the fastest rotation.</summary>
    public bool AimForHq { get; set; } = true;

    /// <summary>Eat and take medicine (the crafting ones picked on the Character page) for every craft on the page, Cosmic ones too.</summary>
    public bool UseConsumables { get; set; } = true;
}
