using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;
using Provenance.Core.Data;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Inventory;
using Provenance.Core.Logic.Run;
using Provenance.Modules.Orders.Logic;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Modules.Orders.Run;

internal sealed partial class RunEngine
{
    private OrderSpace orderSpace = new();
    // The bag scan and batch sizing are not done every frame while the bags sit just above the stop.
    private DateTime nextSpaceCheck;
    private int checkedFree = -1;

    /// <summary>
    /// A batch of log entries is planned to fill the bags close to the free-slot limit (<see cref="Core.Logic.Planning.RecipeStock.StacksOf"/>):
    /// materia taken out on the way must not use the slots of what is still to come. At most one for each material and recipe left.
    /// </summary>
    private int SlotsStillToFill()
        => plans.LogStock == null ? 0 : Crafter.RecipesLeft + (Stage == RunStage.Gather ? Targets.Count(t => Left(t) > 0) : 0);

    // Leave the hard stop, hosted activities and scrip turn-ins in charge of their own limits.
    // A land node must finish first. A fisher needs an explicit request to land the catch and stop.
    private bool TryMakeRoom(int free, bool busy)
    {
        if (!orderSpace.Active)
        {
            if (hosted || scripPhase || !InventorySpace.NearLimit(free, MinFreeSlots) || !craftQueueBuilt || !CraftingLeft()
                || tripSpot != null || switchingTo != null || LandWorkInProgress || Fish.UpkeepBusy
                || worker == Worker.Land && busy || GameState.AreaLoads.Loading || InDuty) return false;
            // A slot taken since the last look (a by-catch, a new stack) is looked at at once.
            if (orderSpace.GaveUp || DateTime.UtcNow < nextSpaceCheck && free == checkedFree) return false;
            nextSpaceCheck = DateTime.UtcNow.AddSeconds(2);
            checkedFree = free;

            var hq = new Dictionary<uint, int>();
            // The bags as they are (reserved copies still fill slots); the reserved ones aren't the order's to use.
            if (Stock.InBags(hq) is not { } bags) return false;
            var holds = core.Reservations.Current;
            // Each quality's reserved copies, as many as the bags hold of that quality.
            int HeldNq(uint id) => Math.Min(holds.Held(id, false), Math.Max(0, bags.GetValueOrDefault(id) - hq.GetValueOrDefault(id)));
            int HeldHq(uint id) => Math.Min(holds.Held(id, true), hq.GetValueOrDefault(id));
            var outstanding = Targets.Select(t => (Target: t, Left: Left(t))).Where(x => x.Left > 0).ToList();
            var gatheringMore = outstanding.Select(x => x.Target.ItemId).ToHashSet();
            var space = Stock.Space(free, MinFreeSlots);
            MaterialStack Stack(uint id) => new(bags.GetValueOrDefault(id), hq.GetValueOrDefault(id), space.InputLimit(id),
                Crafter.ReservedHq(id), gatheringMore.Contains(id), HeldNq(id), HeldHq(id));
            if (!outstanding.Any(x => InventorySpace.NeedsSlot(x.Target, x.Left, Stack(x.Target.ItemId)))) return false;
            var progress = GatherTargets.Progress(Targets, Left);
            if (!orderSpace.TryStart(Crafter.RemainingBatches(), free, MinFreeSlots, progress.Got, Stack)) return false;
        }

        var decision = Decide();
        if (decision.Mode != GatherMode.CraftForSpace)
        {
            if (reelInSince != null) CancelSwitch();
            orderSpace.End(interrupted: true);
            return false;
        }
        if (!FisherIn())
        {
            Headline = L("Finishing this catch");
            Detail = Fish.Status;
            return true;
        }
        if (!busy && !LandWorkInProgress && !Fish.UpkeepBusy && !Scene.Busy && !GameState.AreaLoads.Loading && !InDuty
            && TickBetweenWindows(decision, work: false))
        {
            NextWindow = null;
            return true;
        }
        orderSpace.End(interrupted: true);
        return false;
    }

    private static bool MayComeHq(uint id) => Services.Data.GetExcelSheet<Item>().GetRowOrDefault(id) is { CanBeHq: true };

    // Called again just before each synthesis. The previous output might have used a new HQ stack.
    private bool MayCraftForSpace(RecipeInfo recipe)
    {
        if (!orderSpace.Active) return true;
        if (!orderSpace.Allows(recipe)) return false;
        var space = Stock.Space(Stock.FreeSlots(), MinFreeSlots);
        if (recipe.Ingredients.Any(i => space.InputLimit(i.ItemId) <= 0)) return false;
        var id = recipe.ItemId;
        var hq = GameState.BagCount(id, true);
        var output = new MaterialStack(GameState.BagCount(id, false) + hq, hq, Stock.StackLimit(id));
        return InventorySpace.OutputFits(recipe, output, space.Free, space.Reserve);
    }
}
