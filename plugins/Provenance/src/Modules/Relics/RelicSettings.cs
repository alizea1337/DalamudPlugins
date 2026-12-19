using System;
using System.Collections.Generic;

using Provenance.Modules.Relics.Logic;

namespace Provenance.Modules.Relics;

[Serializable]
public sealed class RelicSettings : RelicProgressSettings
{
    // Tick order decides which class gets the one-time coffer.
    public List<uint> Classes { get; set; } = new();
    // The old preference-only tick, no longer shown; kept so saved settings still load. Lucis buy-back reads AllowLucisBuyBack.
    public bool AllowBuyBack { get; set; }
    public bool AllowLucisBuyBack { get; set; }
    public bool AllowExchange { get; set; }
    public bool MakeMissingItems { get; set; }
    public int MaxGilPerRun { get; set; }
    public int MaxSealsPerRun { get; set; }
    public int MaxScripsPerRun { get; set; }
    public int StagesPerRun { get; set; } = 1;
}
