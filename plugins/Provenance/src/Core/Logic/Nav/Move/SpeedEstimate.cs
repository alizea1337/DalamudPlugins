using System;
using System.Collections.Generic;
using System.Linq;

namespace Provenance.Core.Logic.Nav.Move;

/// <summary>How much of a zone's riding speed this character has unlocked (<see cref="RideSteps"/>).</summary>
public enum RideUnlock : byte
{
    /// <summary>No step: the plain mount's speed.</summary>
    None,
    /// <summary>Some steps, not all (the zone's story quest done, its riding map not bought).</summary>
    Partly,
    /// <summary>Every step the zone has.</summary>
    All,
}

/// <summary>
/// A zone's riding-speed steps, as the game's data gives them (checked against the installed game, 2026-12): the zone's speed row
/// (<c>TerritoryType.MountSpeed</c> -> <c>MountSpeed.Quest</c>) names a quest (the story quest in A Realm Reborn, Heavensward and
/// Stormblood zones; ids from 65536) or an unlock link (Shadowbringers on: the riding map's own); the zone's riding map is an item whose
/// action unlocks a link (<see cref="UnlockAction"/>, the link in its first value) with a "mount speed has increased" message (its second
/// value, <see cref="SpeedUp"/> or <see cref="SpeedUpFurther"/>) for the zone's place name (its third). Each step is unlocked when the
/// game says its link is unlocked or its quest complete. Plain logic: the game side reads the sheets and the unlocks.
/// </summary>
public static class RideSteps
{
    /// <summary>The item action that unlocks an unlock link (riding maps, emote books, hairstyles …).</summary>
    public const uint UnlockAction = 2633;

    /// <summary>The log messages of a riding map: "Mount speed … has increased", "… has increased further".</summary>
    public const uint SpeedUp = 1306, SpeedUpFurther = 1307;

    /// <summary>An item action (its action and its second value) that is a riding map's.</summary>
    public static bool IsRidingMap(uint action, uint message) => action == UnlockAction && message is SpeedUp or SpeedUpFurther;

    /// <summary>The zone's steps in order: its speed row's quest or unlock link, then its riding map's unlock link; each once, none zero.</summary>
    public static IReadOnlyList<uint> Links(uint speedRowLink, uint ridingMapLink)
    {
        var links = new List<uint>(2);
        if (speedRowLink != 0) links.Add(speedRowLink);
        if (ridingMapLink != 0 && ridingMapLink != speedRowLink) links.Add(ridingMapLink);
        return links;
    }

    /// <summary>How many of the zone's steps are unlocked, in words; null for a zone with none known.</summary>
    public static RideUnlock? State(IReadOnlyList<uint> links, Func<uint, bool> unlocked)
    {
        if (links.Count == 0) return null;
        var done = links.Count(unlocked);
        return done == 0 ? RideUnlock.None : done == links.Count ? RideUnlock.All : RideUnlock.Partly;
    }
}

/// <summary>
/// The riding and flying speed in a zone this character hasn't been measured in yet, from what the game shows without a session: the
/// zone's speed steps unlocked (<see cref="RideSteps"/>), then the speeds measured for this character in other zones with the same
/// steps unlocked (their median), else the speed of those steps: every step, the assumed speed (12); fewer,
/// <see cref="WithoutRidingMap"/>. Flying has no steps (the riding upgrades don't change it), so its estimate is the median of this
/// character's flying speeds in every measured zone. Where the zone's steps can't be read, the riding speed isn't guessed from other zones:
/// the assumed speed stands. Only before a zone's first ride: a measured zone keeps its measured speed (<see cref="SpeedBook.Apply"/>),
/// and the first ride corrects the estimate.
/// </summary>
public static class SpeedEstimate
{
    /// <summary>
    /// Riding with not every step unlocked (no riding map): about 9 yalms a second in the owner's logs. A starting value: the plain
    /// mount (no step at all) may be slower still, and isn't known; the first ride there corrects it.
    /// </summary>
    public const float WithoutRidingMap = 9f;

    /// <summary>The time model with this character's speeds in <paramref name="zone"/>: measured, else estimated, else the model's own.</summary>
    /// <param name="unlockOf">The steps unlocked in a zone (null: not readable). Read on the framework thread; a failure counts as not readable.</param>
    public static TripTimeModel Times(SpeedBook book, TripTimeModel times, ulong character, uint zone, Func<uint, RideUnlock?> unlockOf)
        => character == 0 ? times : book.Apply(times, character, zone, For(character, zone, book, unlockOf));

    private static ZoneSpeeds For(ulong character, uint zone, SpeedBook book, Func<uint, RideUnlock?> unlockOf)
    {
        var others = book.Zones(character).Where(z => z.Zone != zone).ToList();
        var jog = Median(others.Select(z => z.Speeds.Jog));
        var fly = Median(others.Select(z => z.Speeds.Fly));
        if (Read(unlockOf, zone) is not { } here) return new ZoneSpeeds(null, fly, jog);
        var ride = Median(others.Where(z => z.Speeds.Ride is { } speed && Read(unlockOf, z.Zone) == here && Fits(speed, here)).Select(z => z.Speeds.Ride));
        return new ZoneSpeeds(ride ?? (here == RideUnlock.All ? null : WithoutRidingMap), fly, jog);
    }

    /// <summary>
    /// Every step unlocked rides at least this fast, fewer steps slower (between the assumed 12 and <see cref="WithoutRidingMap"/>; a
    /// starting value). A zone measured on the wrong side of it for the steps it says (read wrongly, or its rides spoiled by a slow way)
    /// doesn't count for another zone.
    /// </summary>
    public const float AllStepsFrom = 10.5f;

    private static bool Fits(float speed, RideUnlock steps) => steps == RideUnlock.All ? speed >= AllStepsFrom : speed < AllStepsFrom;

    private static RideUnlock? Read(Func<uint, RideUnlock?> unlockOf, uint zone)
    {
        try { return unlockOf(zone); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or KeyNotFoundException or NullReferenceException) { return null; }
    }

    private static float? Median(IEnumerable<float?> speeds)
    {
        var all = speeds.OfType<float>().OrderBy(s => s).ToList();
        if (all.Count == 0) return null;
        return all.Count % 2 == 1 ? all[all.Count / 2] : (all[all.Count / 2 - 1] + all[all.Count / 2]) / 2;
    }
}
