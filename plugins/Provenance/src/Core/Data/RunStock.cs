using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Planning;

namespace Provenance.Core.Data;

/// <summary>
/// Everything owned at one moment as far as can be seen, whatever the stock settings (<see cref="Stock.Everywhere"/>):
/// all, high quality, the retainers' part (where quality isn't known), and whether the saddlebag was counted.
/// </summary>
internal sealed record RunStock(IReadOnlyDictionary<uint, int> All, IReadOnlyDictionary<uint, int> Hq,
    IReadOnlyDictionary<uint, int> Retainers, bool Saddlebag)
{
    public bool? PremiumSaddlebag { get; init; }
    public RunStock WithSaddlebag(SaddlebagAddition added) => this with
    {
        All = added.Include(All, high: false),
        Hq = added.Include(Hq, high: true),
        Saddlebag = true, PremiumSaddlebag = added.IncludesPremium,
    };

    public Dictionary<uint, int> Exchanged { get; init; } = new();
    /// <summary>Each remembered retainer's items when this was taken.</summary>
    public IReadOnlyDictionary<ulong, IReadOnlyDictionary<uint, int>> ByRetainer { get; init; } =
        new Dictionary<ulong, IReadOnlyDictionary<uint, int>>();
    /// <summary>The retainers known when the run began: items put in them still count. Null: not known.</summary>
    public IReadOnlyCollection<ulong>? KnownRetainers { get; init; }
    /// <summary>The most each retainer not known when the run began was seen holding since (shared with the run's checkpoint).</summary>
    public Dictionary<ulong, Dictionary<uint, int>> SeenNewRetainers { get; init; } = new();

    /// <summary>A retainer's inventory as just read (<see cref="RetainerCache.Captured"/>): one not known at the start keeps the most it held.</summary>
    public void Observe(ulong retainer, IReadOnlyDictionary<uint, int> items)
    {
        if (KnownRetainers != null && !KnownRetainers.Contains(retainer)) StockGains.Observe(SeenNewRetainers, retainer, items);
    }

    /// <summary>
    /// Gear in the Armoury Chest and worn then (<see cref="Stock.Gear"/>): new gear goes there, so a gain counts it, while the counts
    /// above leave it out. Null: not known (a run resumed from an older checkpoint), and then it isn't counted.
    /// </summary>
    public IReadOnlyDictionary<(uint Item, bool Hq), int>? Gear { get; init; }

    /// <summary>How many more of an item are in the Armoury Chest or worn than when the run began.</summary>
    public int GearGained(RunStock now, uint item, bool hq)
        => Gear == null || now.Gear == null ? 0 : System.Math.Max(0, now.Gear.GetValueOrDefault((item, hq)) - Gear.GetValueOrDefault((item, hq)));

    /// <summary>A saved order's starting stock knows only what was on the order: everything else starts from <paramref name="now"/>.</summary>
    public RunStock OthersFrom(RunStock now) => this with
    {
        All = StockGains.OthersFromNow(All, now.All, All.ContainsKey),
        Hq = StockGains.OthersFromNow(Hq, now.Hq, All.ContainsKey),
        Retainers = StockGains.OthersFromNow(Retainers, now.Retainers, All.ContainsKey),
        Gear = Gear == null || now.Gear == null ? Gear : StockGains.OthersFromNow(Gear, now.Gear, g => All.ContainsKey(g.Item)),
    };

    public StockGains Gains(RunStock? now)
    {
        if (now is { Gear: { } gearNow } && Gear is { } gear)
            return (this with { All = StockGains.WithGear(All, gear, false), Hq = StockGains.WithGear(Hq, gear, true), Gear = null })
                .Gains(now with { All = StockGains.WithGear(now.All, gearNow, false), Hq = StockGains.WithGear(now.Hq, gearNow, true), Gear = null });
        if (KnownRetainers == null || now == null) return new(All, Hq, now?.All, now?.Hq, Retainers, now?.Retainers, Exchanged);
        foreach (var (retainer, items) in now.ByRetainer) Observe(retainer, items);
        return new(All, Hq, now.All, now.Hq, Retainers, now.Retainers, Exchanged, StockGains.FirstSeen(now.ByRetainer, KnownRetainers),
            StockGains.SeenTotals(SeenNewRetainers, now.ByRetainer, KnownRetainers));
    }
}
