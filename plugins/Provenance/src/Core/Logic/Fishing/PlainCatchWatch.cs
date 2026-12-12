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
/// player's own fish, and fish leaving the bags (reduced, thrown away, used as bait), are left out; and only as many as
/// the fisher landed of it meant as a collectable (<see cref="Landed"/>), so a normal one caught as by-catch with the
/// glove off, or one the player bought or fished meanwhile, is no sign of anything.
/// </summary>
public sealed class PlainCatchWatch
{
    /// <summary>Normal catches in a row (no collectable between them) that give a fish up.</summary>
    public const int GiveUpAfter = 2;
    // Low ratings are expected occasionally. Bound consecutive non-paying catches per scrip target.
    public const int ScripLimit = 6;

    /// <summary>Looks a landing may wait for its fish to show in the bags before it no longer vouches for one.</summary>
    public const int LandingLooks = 3;

    private sealed class Entry
    {
        public int LastPlain, LastCollectables, InARow, Plain;
        public int? LastPaying;
        /// <summary>Normal ones seen at the last look, not yet sure: the game may still turn them into collectables.</summary>
        public int Pending;
        // A rated fish may also appear one look before its landing. A paying arrival already reset the streak.
        public int PendingRated;
        public bool PendingPaid;
        /// <summary>Landings meant as collectables whose fish haven't been matched with an arrival yet, and for how many looks.</summary>
        public int Landed, LandedLooks;
        public bool GaveUp;
    }

    private readonly Dictionary<uint, Entry> fish = new();

    /// <summary>The fish being watched.</summary>
    public IReadOnlyCollection<uint> Watched => fish.Keys;

    public void Clear() => fish.Clear();

    /// <summary>Starts watching a fish with what the bags hold now; a fish already watched keeps its count.</summary>
    public void Watch(uint itemId, int plain, int collectables, int? paying = null)
    {
        if (!fish.ContainsKey(itemId)) fish[itemId] = new Entry { LastPlain = plain, LastCollectables = collectables, LastPaying = paying };
    }

    /// <summary>
    /// The fisher landed some of it meant as a collectable: it was the fish being fished, or Collector's Glove was on.
    /// Only that many normal arrivals can count.
    /// </summary>
    public void Landed(uint itemId, int amount)
    {
        if (amount <= 0 || !fish.TryGetValue(itemId, out var e)) return;
        e.Landed += amount;
        e.LandedLooks = 0;
    }

    /// <summary>
    /// Starts afresh from what the bags hold now, keeping the counts: after a pause, what came and went meanwhile (the
    /// player's own fishing or shopping) isn't the fisher's.
    /// </summary>
    public void Rebase(uint itemId, int plain, int collectables, int? paying = null)
    {
        if (!fish.TryGetValue(itemId, out var e)) return;
        e.LastPlain = plain;
        e.LastCollectables = collectables;
        e.LastPaying = paying;
        e.Pending = e.PendingRated = e.Landed = e.LandedLooks = 0;
        e.PendingPaid = false;
    }

    /// <summary>
    /// Compares the bags with the last look: what came in, and what to do about normal ones. A normal one counts a look
    /// after it came in, unless it went again as a collectable came (turned into one at the game's question), and only
    /// as far as a landing vouches for it (the catch has surely been reported by then, whichever came first).
    /// </summary>
    public PlainCatchObservation Observe(uint itemId, int plain, int collectables, int? paying = null)
    {
        if (!fish.TryGetValue(itemId, out var e)) return default;
        var newCollectables = System.Math.Max(0, collectables - e.LastCollectables);
        var turned = System.Math.Min(e.Pending, System.Math.Min(newCollectables, System.Math.Max(0, e.LastPlain - plain)));
        var late = System.Math.Min(e.PendingRated, e.Landed);
        e.Landed -= late;
        var newPlain = System.Math.Min(e.Pending - turned, e.Landed);
        var caughtCollectables = System.Math.Min(e.Landed - newPlain, newCollectables);
        // Each normal one counted, and each collectable that came, used up a landing; one that never shows stops vouching.
        e.Landed = System.Math.Max(0, e.Landed - newPlain - newCollectables);
        if (e.Landed > 0 && ++e.LandedLooks >= LandingLooks) e.Landed = e.LandedLooks = 0;
        e.Pending = System.Math.Max(0, plain - e.LastPlain);
        e.LastPlain = plain;
        e.LastCollectables = collectables;
        e.Plain += newPlain;
        if (paying is { } count && e.LastPaying is { } prior)
        {
            e.LastPaying = count;
            if (count > prior) e.InARow = 0;
            else e.InARow += newPlain + caughtCollectables + (e.PendingPaid ? 0 : late);
            e.PendingRated = newCollectables - caughtCollectables;
            e.PendingPaid = count > prior;
            if (e.GaveUp || e.InARow < ScripLimit) return new(newPlain, newCollectables, PlainCatchStep.None);
            e.GaveUp = true;
            return new(newPlain, newCollectables, PlainCatchStep.GiveUp);
        }
        // A collectable shows the glove works: a normal one before it was a one-off.
        if (newCollectables > 0) e.InARow = 0;
        if (newPlain == 0) return new(0, newCollectables, PlainCatchStep.None);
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
