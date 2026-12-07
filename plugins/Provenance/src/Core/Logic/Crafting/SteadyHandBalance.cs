using System;

namespace Provenance.Core.Logic.Crafting;

/// <summary>
/// The Stellar Steady Hand charges the active mission still has, one for the whole plugin: the Crafter page's runs and
/// preview and the Cosmic loop all read it, and every confirmed use is counted here. A readable duty action slot sets it
/// (refills included); while the slot can't be read, the last reliable count less the uses confirmed since stands, or the
/// mission's allowance less the uses confirmed in this attempt when the slot was never read. An attempt is the character
/// and the mission as watched every frame: a confirmed "no mission" between two attempts at the same mission, another
/// mission or another character starts afresh; moments the mission can't be read don't, unless they last longer than
/// <see cref="Gap"/> (the attempt can't be told from a new one then).
/// </summary>
public sealed class SteadyHandBalance
{
    /// <summary>How long the mission may go unread before what was known of it is forgotten.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromSeconds(30);

    private ulong character;
    private uint mission;
    private DateTime unreadSince;
    private int? observed;
    private int usesSinceObserved;

    /// <summary>The mission of the attempt followed (0: none).</summary>
    public uint Mission => mission;

    /// <summary>Counts up whenever a new attempt starts (another mission, character, or the same mission taken again).</summary>
    public int Attempt { get; private set; }

    /// <summary>Uses confirmed in this attempt.</summary>
    public int Uses { get; private set; }

    /// <summary>The last reliable count less the uses confirmed since; null when the slot wasn't read in this attempt.</summary>
    public int? Known => observed is { } o ? Math.Max(0, o - usesSinceObserved) : null;

    /// <summary>The charges left, for a caller that knows the mission's allowance (<paramref name="granted"/>).</summary>
    public int Left(int granted) => Known ?? Math.Max(0, granted - Uses);

    /// <summary>
    /// Every frame. <paramref name="who"/> is the character (0: not known now), <paramref name="missionNow"/> the mission
    /// under way (0: none, null: can't be read now), <paramref name="live"/> the slot's charges (-1: can't be read).
    /// </summary>
    public void Observe(ulong who, uint? missionNow, int live, DateTime now)
    {
        if (who != 0 && who != character)
        {
            character = who;
            Start(0);
        }
        if (missionNow is not { } m)
        {
            if (mission == 0) return;
            if (unreadSince == default) unreadSince = now;
            else if (now - unreadSince > Gap) Start(0);
            return;
        }
        unreadSince = default;
        if (m != mission) Start(m);
        if (m != 0 && live >= 0)
        {
            observed = live;
            usesSinceObserved = 0;
        }
    }

    /// <summary>A use of the action was confirmed (its effect on its own step).</summary>
    public void Spent()
    {
        if (mission == 0) return;
        Uses++;
        usesSinceObserved++;
    }

    private void Start(uint m)
    {
        Attempt++;
        mission = m;
        unreadSince = default;
        observed = null;
        usesSinceObserved = 0;
        Uses = 0;
    }
}
