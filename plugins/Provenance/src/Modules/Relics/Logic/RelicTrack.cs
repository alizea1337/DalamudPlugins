using System.Collections.Generic;
using System.Linq;

namespace Provenance.Modules.Relics.Logic;

public enum RelicSeries { Splendorous, Skysteel, Lucis, Resplendent }

internal sealed record RelicUpgrade(uint Quest, uint Npc = 0, IReadOnlyList<uint>? Gates = null, uint ExpectedTrader = 0,
    uint Shop = 0, uint StartGate = 0, bool AnyGatheringTool = false);

/// <summary>Stable sheet keys in upgrade order. The catalogue joins them to the live quests, shops and recipes.</summary>
internal sealed record RelicTrack(RelicSeries Series, int Level, uint Introduction, uint Vendor,
    IReadOnlyList<RelicUpgrade> Steps, uint Epilogue = 0)
{
    public const uint Quinnana = 1045069, Denys = 1032900, Spanner = 1035014;
    private const uint Nimie = 1032899, Emeny = 1035012, Inspection = 69385;
    private static readonly uint[] Opening = [67783, 69208, 69384, Inspection];
    private static readonly uint[] Workshop = [.. Opening, 69428];

    // The player can finish the inspection only after showing Nimie a Dragonsung tool.
    private static RelicUpgrade Augmentation(uint shop) =>
        new(0, Denys, Opening, Shop: shop, StartGate: Inspection, AnyGatheringTool: true);

    public static readonly RelicTrack Splendorous = new(RelicSeries.Splendorous, 90, RelicProgress.Introduction, Quinnana,
        [new(70267), new(70268), new(70304), new(70305), new(70339), new(70340)]);
    public static readonly RelicTrack Skysteel = new(RelicSeries.Skysteel, 80, 69384, Denys,
        [Augmentation(1770066), Augmentation(1770067), new(69429, Nimie, Workshop), new(69430, Nimie, Workshop),
         new(69519, Emeny, [.. Workshop, 69518], Spanner)], 69520);

    public const uint Talan = 1006972, Limbeth = 1027566;
    public static readonly RelicTrack Lucis = new(RelicSeries.Lucis, 50, 66959, Talan,
        [new(0, Talan), new(0, Talan)]);
    public static readonly RelicTrack Resplendent = new(RelicSeries.Resplendent, 80, 69139, Limbeth,
        [new(0, Limbeth, [69139], Shop: 1770333)]);
    public static IReadOnlyList<RelicTrack> All { get; } = [Splendorous, Skysteel, Lucis, Resplendent];
    public static RelicTrack For(RelicSeries series) => All.Single(t => t.Series == series);

    public IReadOnlyList<uint> Upgrades { get; } = Steps.Where(s => s.Quest != 0).Select(s => s.Quest).ToArray();
    public IReadOnlyList<uint> Augmentations { get; } = Steps.Where(s => s.Shop != 0).Select(s => s.Shop).ToArray();

    public RelicStage Stage(uint job, int number, uint previous, uint tool, uint level, IReadOnlyList<RelicComponent> components,
        uint questNpc = 0, IReadOnlyList<uint>? story = null)
    {
        var step = Steps[number - 1];
        return new(number, step.Quest, step.Npc == 0 ? questNpc : step.Npc, previous, tool, level,
            step.Gates ?? story ?? throw new System.InvalidOperationException("Missing relic quest chain."), components)
        {
            Series = Series, Shop = step.Shop, StartGate = step.StartGate,
            RequiredTool = step.AnyGatheringTool && job >= 16 ? 0 : previous,
            Trader = step.ExpectedTrader == 0 ? Vendor : step.ExpectedTrader,
        };
    }
}

[System.Serializable]
public class RelicProgressSettings
{
    public RelicSeries Series { get; set; }
    // Preserve the original Splendorous keys in configuration files.
    public Dictionary<ulong, Dictionary<uint, int>> CompletedStages { get; set; } = new();
    public Dictionary<ulong, uint> LastFinished { get; set; } = new();
    public Dictionary<ulong, Dictionary<uint, int>> SkysteelStages { get; set; } = new();
    public Dictionary<ulong, uint> SkysteelLastFinished { get; set; } = new();

    public Dictionary<ulong, Dictionary<uint, int>> LucisStages { get; set; } = new();
    public Dictionary<ulong, Dictionary<uint, int>> ResplendentStages { get; set; } = new();
    public Dictionary<ulong, uint> LucisLastFinished { get; set; } = new();
    public Dictionary<ulong, uint> ResplendentLastFinished { get; set; } = new();

    internal Dictionary<ulong, Dictionary<uint, int>> Earned(RelicSeries series) => series switch
    {
        RelicSeries.Skysteel => SkysteelStages,
        RelicSeries.Lucis => LucisStages,
        RelicSeries.Resplendent => ResplendentStages,
        _ => CompletedStages,
    };

    internal Dictionary<ulong, uint> Last(RelicSeries series) => series switch
    {
        RelicSeries.Skysteel => SkysteelLastFinished,
        RelicSeries.Lucis => LucisLastFinished,
        RelicSeries.Resplendent => ResplendentLastFinished,
        _ => LastFinished,
    };
}
