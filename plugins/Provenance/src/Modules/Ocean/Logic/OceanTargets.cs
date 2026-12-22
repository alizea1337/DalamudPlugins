using System;
using System.Collections.Generic;
using System.Linq;
using Provenance.Core.Logic.Fishing;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Ocean.Logic;

/// <param name="Score">Points and missions with the community table: the targets worth a multi-hook and how to tell their bites
/// apart on the bait; null without the table (the older tug-and-window rule applies then) and for guide targets.</param>
public sealed record OceanPreset(OceanStop Stop, uint Bait, OceanFish? Target, FishInfo? Fish,
    Tug ScoreTug, bool Collection, OceanMission? Mission = null, OceanFish? Skipped = null, string? SkipReason = null,
    OceanScorePlan? Score = null);

/// <summary>Selects a bait and catch for the water the ship is fishing in now.</summary>
public static class OceanTargets
{
    private static readonly uint[] VoyageBait = [29714, 29715, 29716];

    public static IReadOnlyCollection<uint> TackleFor(OceanCatalog catalog, OceanRoute route, IReadOnlySet<uint>? missing,
        Func<uint, bool> available, Func<FishInfo, bool> canFish)
    {
        var needed = new HashSet<uint>(VoyageBait.Where(available));
        if (missing == null) return needed;
        foreach (var stop in route.Stops)
        foreach (var spot in new[] { stop.NormalSpotId, stop.SpectralSpotId })
        foreach (var entry in catalog.FishAt(spot).Where(f => missing.Contains(f.GuideId)))
        {
            var chain = new HashSet<uint>();
            bool Usable(uint bait)
            {
                if (!available(bait)) return false;
                chain.Add(bait);
                return true;
            }
            if (Inspect(catalog, entry, spot, stop.TimeOfDay, null, Usable, canFish).Blocker == null) needed.UnionWith(chain);
        }
        return needed;
    }

    /// <summary>Fewer than this many of a bait don't last a voyage, and nothing sells it at sea.</summary>
    private const int EnoughBait = 20;

    /// <summary>
    /// How many of a voyage bait to buy on top of the <paramref name="held"/> ones before boarding: none while enough are left (a
    /// shopping trip can cost the sailing, so it isn't sent for a few pieces), otherwise up to twenty and the spare ones.
    /// </summary>
    public static int BaitToBuy(int held, int spare)
        => held >= EnoughBait ? 0 : Math.Clamp(EnoughBait + spare, EnoughBait, 99) - held;

    /// <summary>
    /// A shopping trip that failed doesn't cost the sailing when it was only for a top-up: at least one of every bait it was sent
    /// for is in the bags (<paramref name="held"/>, counted after the failure).
    /// </summary>
    public static bool SailsWithoutTopUp(IEnumerable<int> held) => held.All(count => count > 0);

    private sealed record Choice(OceanFish Entry, uint Bait, string? Blocker)
    {
        public int Points => (Entry.Angling?.Voyage?.Points ?? 0) * DoubleHook;

        /// <summary>The lower Double Hook yield: the community table's when it has the fish (Jade Mantis Shrimp: 4, not 2).</summary>
        public int DoubleHook => Entry.Facts?.DoubleHook.Low ?? Entry.Angling?.Voyage?.DoubleHook ?? 1;
    }

    public static OceanPreset? ForStop(OceanCatalog catalog, uint routeId, int stopIndex, bool spectral, bool collection,
        Func<uint, bool?> recorded, uint weatherId = 0, Func<uint, bool>? hasBait = null, uint requestedItemId = 0,
        IReadOnlyCollection<uint>? activeMissions = null, Func<FishInfo, bool>? canFish = null)
    {
        if (catalog.Route(routeId) is not { } route || (uint)stopIndex >= route.Stops.Count) return null;
        var stop = route.Stops[stopIndex];
        var spot = stop.Hole(spectral);
        var choices = catalog.FishAt(spot).Select(f => Inspect(catalog, f, spot, stop.TimeOfDay, weatherId, hasBait, canFish)).ToList();
        var wanted = collection ? choices.Where(c => (requestedItemId == 0 || c.Entry.ItemId == requestedItemId)
                                                  && recorded(c.Entry.GuideId) == false).ToList() : [];
        var chosen = wanted.Where(c => c.Blocker == null).OrderByDescending(c => c.Entry.Stars)
            .ThenByDescending(c => c.Points).ThenBy(c => c.Entry.ItemId).FirstOrDefault();
        bool guideTarget = chosen != null;
        OceanMission? mission = null;
        OceanScorePlan? plan = null;
        if (chosen == null)
        {
            var missions = activeMissions?.Distinct().Select(id => catalog.Missions.GetValueOrDefault(id)).OfType<OceanMission>().ToArray() ?? [];
            var eligible = choices.Where(c => c.Blocker == null && c.Entry.Angling is { Mooched: false, NeedsIntuition: false }
                                          && c.Entry.ItemId != 51687).ToList();
            var score = eligible
                .Select(c => (Choice: c, Matches: missions.Where(m => Counts(m.Id, c.Entry)).ToArray()))
                .OrderByDescending(c => c.Matches.Length)
                .ThenByDescending(c => c.Matches.Length > 0 ? c.Choice.DoubleHook : 0)
                .ThenByDescending(c => !spectral && TriggersCurrent(c.Choice.Entry.ItemId))
                .ThenByDescending(c => c.Choice.Points).ThenBy(c => c.Choice.Entry.ItemId).FirstOrDefault();
            chosen = score.Choice;
            mission = score.Matches?.FirstOrDefault();
            // With the community table: tell bites apart on the bait in use (F1) and rank the current's targets (F2).
            // A fish at the hole without a row could bite unseen: then the older rule applies to the whole hole.
            var atHole = catalog.FishAt(spot).ToList();
            var hole = atHole.Select(f => f.Facts).OfType<OceanFishFacts>().ToList();
            if (chosen != null && hole.Count > 0 && hole.Count == atHole.Count)
            {
                if (mission != null) plan = OceanScore.MissionPlan(chosen.Entry.Facts, chosen.Bait, hole, stop.TimeOfDay);
                else if (spectral && OceanScore.Rank(eligible.Where(c => c.Entry.Facts != null).Select(c => (c.Entry.Facts!, c.Bait)),
                             hole, stop.TimeOfDay) is { } ranked)
                {
                    plan = ranked;
                    chosen = eligible.First(c => c.Entry.ItemId == ranked.Targets[0].ItemId);
                }
                // Nothing here can be told apart: catch everything, no multi-hooks.
                else if (spectral) plan = new OceanScorePlan(OceanScoreMode.CatchAll, chosen.Bait, [], OceanBites.Pool(hole, stop.TimeOfDay, chosen.Bait));
            }
        }
        if (chosen == null) return null;
        var skipped = wanted.FirstOrDefault(c => c.Blocker != null);
        var angling = chosen.Entry.Angling!;
        var scoreTug = plan != null ? plan.Targets.Count > 0 ? plan.Targets[0].Tug : Tug.Unknown
            : !guideTarget && chosen.DoubleHook > 1 ? angling.Tug : Tug.Unknown;
        return new OceanPreset(stop, chosen.Bait, chosen.Entry, angling, scoreTug,
            guideTarget, mission, skipped?.Entry, skipped?.Blocker, plan);
    }

    /// <summary>Missing species this sailing can reach, counted once even across two waters. Weather and currents are known on board.</summary>
    public static int MissingOn(OceanCatalog catalog, OceanRoute route, IReadOnlySet<uint> missingGuideIds,
        Func<uint, bool>? hasBait = null, Func<FishInfo, bool>? canFish = null)
    {
        var reachable = new HashSet<uint>();
        foreach (var stop in route.Stops)
        foreach (var spot in new[] { stop.NormalSpotId, stop.SpectralSpotId })
        foreach (var entry in catalog.FishAt(spot))
            if (missingGuideIds.Contains(entry.GuideId) && !reachable.Contains(entry.GuideId)
                && Inspect(catalog, entry, spot, stop.TimeOfDay, null, hasBait, canFish).Blocker == null)
                reachable.Add(entry.GuideId);
        return reachable.Count;
    }

    private static Choice Inspect(OceanCatalog catalog, OceanFish entry, uint spot, VoyageTime time, uint? weather,
        Func<uint, bool>? hasBait, Func<FishInfo, bool>? canFish, HashSet<uint>? chain = null)
    {
        if (entry.Angling is not { Voyage: { } catchData } fish)
            return new(entry, 0, L("Catching details are unknown."));
        if (canFish?.Invoke(fish) == false) return new(entry, 0, L("It needs a Fisher action you haven't learnt."));
        if ((catchData.Times & time) == 0) return new(entry, 0, L("It bites at another time of day."));
        if (weather.HasValue && fish.Weather.Count > 0 && !fish.Weather.Contains(weather.Value))
            return new(entry, 0, L("It needs different weather."));

        uint bait = fish.Bait;
        // The Fish Guide includes this minion in both Thavnair holes. Landed on all three by players:
        // https://na.finalfantasyxiv.com/lodestone/playguide/db/item/ee3e233af8d/?order=2
        if (entry.ItemId == 51687 && bait == 0)
            bait = VoyageBait.FirstOrDefault(b => hasBait?.Invoke(b) != false);
        if (bait == 0 || hasBait?.Invoke(bait) == false) return new(entry, bait, L("Its bait is unavailable."));
        if (fish.Mooched || fish.NeedsIntuition)
        {
            chain ??= [];
            if (!chain.Add(entry.ItemId)) return new(entry, bait, L("Its catch requirements are incomplete."));
            foreach (var id in fish.Mooch.Concat(fish.Predators.Where(p => p.Count > 0).Select(p => p.ItemId)).Distinct())
            {
                if (catalog.ByItem(id) is not { } link || !link.SpotIds.Contains(spot))
                    return new(entry, bait, L("A fish it needs is unavailable here."));
                if (Inspect(catalog, link, spot, time, weather, hasBait, canFish, chain).Blocker != null)
                    return new(entry, bait, L($"It needs {link.Name}, which cannot be caught here with the current bait and conditions."));
            }
            chain.Remove(entry.ItemId);
        }
        return new(entry, bait, null);
    }

    // The thirteen normal-water fish that can start a current, identified by item so client language is immaterial.
    private static bool TriggersCurrent(uint item) => item is 29784 or 29785 or 29786 or 29787 or 32063 or 32083 or 32103
        or 40529 or 40549 or 40569 or 40589 or 51217 or 51237;

    // IKDPlayerMissionCondition supplies the objective and count. IKDFishParam lists which species bonuses
    // (IKDContentBonus rows) each catch earns. Row IDs keep this independent of the client's language.
    private static bool Counts(uint mission, OceanFish fish) => mission switch
    {
        1 => fish.BonusIds.Contains(15u) || fish.BonusIds.Contains(21u),  // jellyfish or crabs
        7 => fish.BonusIds.Contains(14u),                              // sharks
        13 => fish.BonusIds.Contains(21u),                             // crabs
        19 => fish.BonusIds.Contains(20u),                             // fugu
        25 => fish.BonusIds.Contains(42u) || fish.BonusIds.Contains(41u), // shrimp or squid
        30 => fish.BonusIds.Contains(42u) || fish.BonusIds.Contains(40u), // shrimp or shellfish
        35 => fish.BonusIds.Contains(56u) || fish.BonusIds.Contains(55u), // mantis shrimp or prehistoric wavekin
        2 or 8 or 14 or 20 or 26 or 31 or 36 => fish.Stars >= 3,
        3 or 9 or 15 or 21 => fish.Stars >= 4,
        4 or 10 or 16 or 22 or 27 or 32 or 37 => fish.Angling?.Tug == Tug.Weak,
        5 or 11 or 17 or 23 or 28 or 33 or 38 => fish.Angling?.Tug == Tug.Strong,
        6 or 12 or 18 or 24 or 29 or 34 or 39 => fish.Angling?.Tug == Tug.Legendary,
        _ => false,
    };
}
