using System;
using System.Collections.Generic;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Fishing;
using Provenance.Core.Logic.Planning;
using Provenance.Core.Logic.Run;

namespace Provenance.Core.Workers;

/// <summary>One expedition's supply and crafting work, with its own order and the expedition's gil budget.</summary>
internal interface IRecipeProduction
{
    void StartSession();
    /// <summary>What the bags held when the expedition began: its batches never plan with it while inventory counting is off.</summary>
    StartingBags? StartingBags => null;
    void Begin(RecipeInfo recipe, int minimumQuality = 0, bool strictPlace = false);

    /// <summary>
    /// One synthesis of each recipe in one run (a batch of crafting-log entries): shared materials are gathered once.
    /// Recipes whose materials or crafts can't be had are left out (<see cref="LeftOut"/>), the rest go; it fails only
    /// when none can go. With <paramref name="handBackForWindows"/> the run ends without a problem once only closed timed
    /// nodes are left and the next one opens well beyond the lead (<see cref="WindowHandBack"/>).
    /// </summary>
    void Begin(IReadOnlyList<RecipeInfo> recipes, bool handBackForWindows, bool strictPlace, SpaceCraft? space = null)
    {
        if (recipes.Count != 1 || handBackForWindows || strictPlace || space != null) throw new NotSupportedException("This production crafts one recipe at a time.");
        Begin(recipes[0]);
    }

    /// <summary>Changes with every step of earning scrips (a collectable, a turn-in, a purchase, a book read).</summary>
    int ScripSteps => 0;

    /// <summary>Recipes of the last batch that were left out (recipe id → why): before the start, or skipped by the crafter.</summary>
    IReadOnlyDictionary<uint, string> LeftOut => EmptyLeftOut;

    /// <summary>
    /// The recipes of the last batch its failure belongs to (a vendor that turned the run away: the recipes that need what
    /// it sells); empty when the failure is the whole run's.
    /// </summary>
    IReadOnlyCollection<uint> FailedFor => [];
    /// <summary>The materials the batch couldn't get, when its failure is theirs.</summary>
    IReadOnlyCollection<uint> FailedItems => [];
    /// <summary>Those of <see cref="FailedItems"/> worth another try later: their node was found used up, or was given up for a few minutes.</summary>
    IReadOnlyCollection<uint> TryAgain => [];
    /// <summary>The recipes the game confirmed a craft of in the last batch, parts included.</summary>
    IReadOnlyCollection<uint> Made => [];
    /// <summary>Skipped recipes missing an ingredient a confirmed craft used earlier in this batch.</summary>
    IReadOnlyCollection<uint> ShortAfterCraft => [];

    /// <summary>Set when the last batch ended to wait elsewhere for a timed node.</summary>
    WindowHandBack? WindowHandBack => null;

    /// <summary>The recipe being crafted right now, or 0.</summary>
    uint CraftingRecipeId => 0;

    /// <summary>Gil this expedition's runs may still spend under the Security limit; null without a limit.</summary>
    long? GilLeft => null;

    private static readonly IReadOnlyDictionary<uint, string> EmptyLeftOut = new Dictionary<uint, string>();

    /// <summary>What the run and its workers are doing, line by line, for the bug report.</summary>
    IEnumerable<string> Describe() => [];

    void Tick();
    bool PausedAfterHunt { get; }
    void ResumeHuntCheck();
    void InterruptHuntCheck();
    void RequestStop(bool resumeAfterHunt = false, bool closeCraftingLog = false);
    void Cancel();
    bool OwnsSynthesis(uint itemId);
    /// <summary>This production clicked the item at its own node just now.</summary>
    bool OwnsGather(uint itemId) => false;
    /// <summary>This production is fishing with the gear it took out itself.</summary>
    bool OwnsCatch(FishingGear kind) => false;
    /// <summary>A vendor purchase of this item is waiting for the game's confirmation (never one for scrips).</summary>
    bool OwnsPurchase(uint itemId) => false;
    /// <summary>A vendor purchase the game confirmed since the last call; null when there is none.</summary>
    (uint Item, int Amount)? TakePurchase() => null;
    bool Finished { get; }
    bool FishingNow { get; }
    string Status { get; }
    string? Failure { get; }
    bool NeedsReview { get; }
}
