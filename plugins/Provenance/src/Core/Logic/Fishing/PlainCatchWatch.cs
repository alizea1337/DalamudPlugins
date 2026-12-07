using System.Collections.Generic;

namespace Provenance.Core.Logic.Fishing;

/// <summary>What the fisher does after a fish caught for aetherial reduction came in as a normal fish.</summary>
public enum PlainCatchStep
{
    None,
    /// <summary>The first one: put the rod away and make sure Collector's Glove is on before casting again.</summary>
    CheckGlove,
    /// <summary>Again with no collectable in between: stop fishing it for this run, fishing on would catch nothing usable.</summary>
    GiveUp,
}

/// <param name="NewPlain">Normal fish of it that came into the bags since the last look.</param>
/// <param name="NewCollectables">Collectables of it that came into the bags since the last look.</param>
public readonly record struct PlainCatchObservation(int NewPlain, int NewCollectables, PlainCatchStep Step);

/// <summary>
/// Fish caught for aetherial reduction only count as collectables: a normal one can't be reduced and never counts towards
/// the order, so a fisher landing normal ones would fish on (and use up bait) for nothing. This watches the bags for such
/// fish coming in as normal fish anyway (Collector's Glove off, the collectable question answered No by something else):
/// the first time the fisher checks the glove, the second time in a row it gives the fish up. Only arrivals count, so the
/// player's own fish, and fish leaving the bags (reduced, thrown away, used as bait), are left out.
/// </summary>
public sealed class PlainCatchWatch
{
    /// <summary>Normal catches in a row (no collectable between them) that give a fish up.</summary>
    public const int GiveUpAfter = 2;

    private sealed class Entry
    {
        public int LastPlain, LastCollectables, InARow, Plain;
        /// <summary>Normal ones seen at the last look, not yet sure: the game may still turn them into collectables.</summary>
        public int Pending;
        public bool GaveUp;
    }

    private readonly Dictionary<uint, Entry> fish = new();

    /// <summary>The fish being watched.</summary>
    public IReadOnlyCollection<uint> Watched => fish.Keys;

    public void Clear() => fish.Clear();

    /// <summary>Starts watching a fish with what the bags hold now; a fish already watched keeps its count.</summary>
    public void Watch(uint itemId, int plain, int collectables)
    {
        if (!fish.ContainsKey(itemId)) fish[itemId] = new Entry { LastPlain = plain, LastCollectables = collectables };
    }

    /// <summary>
    /// Compares the bags with the last look: what came in, and what to do about normal ones. A normal one counts a look
    /// after it came in, unless it went again as a collectable came (turned into one at the game's question).
    /// </summary>
    public PlainCatchObservation Observe(uint itemId, int plain, int collectables)
    {
        if (!fish.TryGetValue(itemId, out var e)) return default;
        var newCollectables = System.Math.Max(0, collectables - e.LastCollectables);
        var turned = System.Math.Min(e.Pending, System.Math.Min(newCollectables, System.Math.Max(0, e.LastPlain - plain)));
        var newPlain = e.Pending - turned;
        e.Pending = System.Math.Max(0, plain - e.LastPlain);
        e.LastPlain = plain;
        e.LastCollectables = collectables;
        // A collectable shows the glove works: a normal one before it was a one-off.
        if (newCollectables > 0) e.InARow = 0;
        if (newPlain == 0) return new(0, newCollectables, PlainCatchStep.None);
        e.Plain += newPlain;
        e.InARow += newPlain;
        if (e.GaveUp) return new(newPlain, newCollectables, PlainCatchStep.None);
        if (e.InARow < GiveUpAfter) return new(newPlain, newCollectables, PlainCatchStep.CheckGlove);
        e.GaveUp = true;
        return new(newPlain, newCollectables, PlainCatchStep.GiveUp);
    }

    /// <summary>The fish came in as normal fish too often: the run doesn't fish it any more.</summary>
    public bool GaveUp(uint itemId) => fish.TryGetValue(itemId, out var e) && e.GaveUp;

    /// <summary>Normal fish of it this run caught (for the by-catch clean-up).</summary>
    public int Plain(uint itemId) => fish.TryGetValue(itemId, out var e) ? e.Plain : 0;
}
