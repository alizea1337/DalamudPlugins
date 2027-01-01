using System;
using System.Linq;
using Provenance.Core.Logic.Planning;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Logic;

/// <summary>
/// The start checks of an order run that go by the order and its plan alone: which of them speaks first, and what
/// it says. The checks that look at the game (logged in, the bags, other plugins, what the character can reach)
/// are the run's own, before and after these.
/// </summary>
public static class StartRules
{
    private static string MissingItems => L("Get the missing items first; they are listed at the top of the plan.");

    // A vendor's list can predate the first sight of the saddlebag. A material may even
    // have fallen out of the plan altogether when an intermediate craft was found.
    internal static string? RecheckPurchase(PlanLine? line, int outstanding)
        => line is { Supply: Supply.Vendor } && line.Remaining >= outstanding ? null
            : L("Your saddlebag changed the shopping list. Restart the order to use the new quantities.");

    internal static int FromRetainers(PlanLine line, int onHand, int armoury)
        => Math.Max(0, Math.Min(line.Needed, line.FromStock) - onHand - armoury);

    /// <summary>After a replan a purchase can lose its source of scrips while other parts of the order remain runnable.</summary>
    public static string? MissingPurchase(Plan plan)
        => plan.Missing.Any(l => l.Supply is Supply.Exchange or Supply.Learn && l.Remaining > 0 && !l.WillBuy)
            ? MissingItems : null;

    /// <summary>
    /// Why the order as it is planned can't be run, or null. The first that applies: game data still being read, an
    /// empty order, items the player has to get, something the character can't do yet, collectables for scrips that
    /// need items the player has to get.
    /// </summary>
    /// <param name="scripTasks">How many kinds of collectables the run would earn scrips with (0: none are needed).</param>
    public static string? OrderBlocker(bool gameDataRead, bool orderEmpty, bool planCanStart, bool characterReady, bool scripPlanCanStart, int scripTasks,
        bool allDone = false)
    {
        if (!gameDataRead) return L("Still reading game data.");
        if (orderEmpty) return L("Add items to the order first.");
        if (allDone) return L("Everything on this order is done. Choose Make again on Plan for what you want more of.");
        if (!planCanStart) return MissingItems;
        if (!characterReady) return L("Your character can't do everything in this order yet; the plan lists what's in the way.");
        if (!scripPlanCanStart && scripTasks > 0) return L("The collectables for scrips need items you have to get yourself; they are listed in the plan.");
        return null;
    }

    /// <summary>
    /// "Nothing to gather, buy or craft for this order." when the plan leaves a run nothing to do: nothing to gather
    /// or fish, no recipe to craft, no book or tome, nothing from a vendor, no monster drop. Null otherwise.
    /// </summary>
    /// <param name="gather">The plan has something to gather or fish that the bags don't hold yet.</param>
    /// <param name="craft">The plan has a recipe to craft.</param>
    public static string? NothingToDo(Plan plan, bool gather, bool craft)
        => !gather && !craft && plan.Learn.Count == 0 && plan.Count(Supply.Vendor) == 0 && plan.Count(Supply.Drop) == 0
            && !plan.Lines.Any(l => l.TimedProgress > 0)
            ? L("Nothing to gather, buy or craft for this order.")
            : null;
}
