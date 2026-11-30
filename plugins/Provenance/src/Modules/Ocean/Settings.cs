using System;

namespace Provenance.Modules.Ocean;

/// <summary>The player's choices for a voyage started on the Ocean Fishing page.</summary>
[Serializable]
public sealed class OceanSettings
{
    public bool RubyRoute { get; set; }
    public bool FocusVoyageMissions { get; set; }
}
