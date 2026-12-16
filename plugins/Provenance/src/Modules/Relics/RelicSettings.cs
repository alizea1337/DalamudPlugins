using System;
using System.Collections.Generic;

namespace Provenance.Modules.Relics;

[Serializable]
public sealed class RelicSettings
{
    public HashSet<uint> Classes { get; set; } = new();
    public bool AllowBuyBack { get; set; }
}
