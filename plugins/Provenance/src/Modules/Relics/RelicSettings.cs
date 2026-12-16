using System;
using System.Collections.Generic;

namespace Provenance.Modules.Relics;

[Serializable]
public sealed class RelicSettings
{
    // Tick order decides which class gets the one-time coffer.
    public List<uint> Classes { get; set; } = new();
    public bool AllowBuyBack { get; set; }
    public bool AllowExchange { get; set; }
    public bool MakeMissingItems { get; set; }
    public int MaxGilPerRun { get; set; }
    public int MaxScripsPerRun { get; set; }
    public int StagesPerRun { get; set; } = 1;
    public Dictionary<ulong, Dictionary<uint, int>> CompletedStages { get; set; } = new();
    public Dictionary<ulong, uint> LastFinished { get; set; } = new();
}
