using System;
using System.Collections.Generic;
using System.Linq;
using ECommons;
using ECommons.Automation;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Provenance.Core.Game;
using Provenance.Core.Logic.Catalog;
using Provenance.Core.Logic.Crafting;
using static Provenance.Core.Logic.Text.Loc;

namespace Provenance.Core.Workers;

/// <summary>
/// One batch of the game's Quick Synthesis for the recipe open in the crafting log: clicks the log's Quick Synthesis
/// button, sends the count dialog the batch (no HQ materials, NQ results only), follows the Quick Synthesis window, closes
/// it and counts the result from the bags. <see cref="QuickSynthesisBatch"/> decides; this class only reads the game and
/// clicks. Ticked on the framework thread.
/// <para>
/// Game facts (research 2026-12-20, from the game wiki, ClientStructs, ECommons, and other plugins read for facts only):
/// the count dialog <c>SynthesisSimpleDialog</c> confirms with a callback (count, use HQ materials, NQ results only); the
/// window <c>SynthesisSimple</c> shows made/size in its values 3 and 4, quits with the button of node id 22 and closes with
/// callback -1. These are not checked offline.
/// </para>
/// </summary>
internal sealed unsafe class QuickSynthesizer
{
    private const string Dialog = "SynthesisSimpleDialog";
    private const string Window = "SynthesisSimple";
    /// <summary>The Quick Synthesis window's Quit button (its component node id).</summary>
    private const uint QuitButton = 22;

    private readonly RecipeInfo recipe;
    private readonly QuickSynthesisBatch batch;
    private readonly int hqBefore, bagBefore;
    /// <summary>Each material's NQ and HQ copies when the batch began (in the bags and the crystal pouch).</summary>
    private readonly (uint Id, int Nq, int Hq)[] materials;
    private bool quitClicked;
    private readonly Func<uint, int> usableNq;

    public int Count { get; }
    /// <summary>Items the window says are made (-1 before it shows them).</summary>
    public int Made { get; private set; } = -1;
    /// <summary>HQ copies of the result that came out of this batch (none expected: NQ results only).</summary>
    public int HqMade => Math.Max(0, Stock(recipe.ItemId, true) - hqBefore);
    /// <summary>Materials may already be in: a stop must go through the window's Quit button.</summary>
    public bool Started => batch.Started;

    /// <summary>The count dialog is open or on its way: a stop cancels it first (<see cref="Tick"/>).</summary>
    public bool Opening => batch.Clicked && !Started;

    /// <param name="usableNq">How many NQ copies of a material this craft may use now.</param>
    public QuickSynthesizer(RecipeInfo recipe, int count, Func<uint, int> usableNq)
    {
        this.recipe = recipe;
        this.usableNq = usableNq;
        Count = count;
        hqBefore = Stock(recipe.ItemId, true);
        materials = Array.ConvertAll(recipe.Ingredients.ToArray(), i => (i.ItemId, Stock(i.ItemId, false), Stock(i.ItemId, true)));
        bagBefore = Bag();
        batch = new QuickSynthesisBatch(count, recipe.Yield, bagBefore, DateTime.UtcNow);
    }

    /// <summary>Crafts the bags confirm right now (for a batch let go of mid-way).</summary>
    public int Counted => Bag() is var bag && bag >= 0 && bagBefore >= 0
        ? Math.Clamp((bag - bagBefore) / Math.Max(1, recipe.Yield), 0, Count) : batch.Counted();

    /// <summary>One frame: what the batch says, after doing any click it asked for.</summary>
    public QuickStep Tick(bool stop)
    {
        var note = Interact.Ready("RecipeNote");
        var button = note == null ? null : ((AddonRecipeNote*)note)->QuickSynthesisButton;
        var dialog = Interact.Ready(Dialog);
        var window = Addon(Window);
        var (made, size) = Counter(window);
        if (made >= 0) Made = made;
        var (used, hqUsed) = MaterialsUsed();
        var view = new QuickView(DateTime.UtcNow, note != null && SelectedRecipe() == recipe.RecipeId, Interact.ButtonReady(button),
            dialog != null, window != null && window->IsVisible, made, size, Scene.Busy, Bag(), stop, used, hqUsed,
            MaterialsFit: Started || recipe.Ingredients.All(i => usableNq(i.ItemId) >= i.Amount * Count));
        var step = batch.Next(view);
        switch (step.Action)
        {
            case QuickAction.ClickQuickSynthesis:
                button->ClickAddonButton(note);
                DebugLog.Write("crafter", $"quick synthesis: recipe {recipe.RecipeId}, clicked the button for {Count}");
                break;
            case QuickAction.Confirm:
                // Count, no HQ materials (reserved and held HQ items stay in the bags), NQ results only.
                Callback.Fire(dialog, true, step.Count, false, true);
                DebugLog.Write("crafter", $"quick synthesis: recipe {recipe.RecipeId}, sent {step.Count}, NQ materials, NQ results");
                break;
            case QuickAction.CancelDialog:
                if (dialog != null && !Scene.Busy) new AddonMaster.SynthesisSimpleDialog(dialog).Cancel();
                break;
            case QuickAction.Quit:
                if (ClickQuit(window)) batch.QuitLanded();
                break;
            case QuickAction.Close:
                if (window != null && !Scene.Busy) Callback.Fire(window, true, -1);
                break;
            case QuickAction.NotStarted or QuickAction.Done or QuickAction.Doubt:
                DebugLog.Write("crafter", $"quick synthesis: recipe {recipe.RecipeId}, {step.Action}, {step.Count} of {Count} counted"
                                          + (Made >= 0 ? $", window {Made}" : "") + (step.Why.Length > 0 ? $" ({step.Why})" : ""));
                break;
        }
        return step;
    }

    /// <summary>
    /// The worker lets go mid-batch (the run failed or ended): Quit, so the batch doesn't go on unwatched. True when the
    /// Quick Synthesis window is still up afterwards (the player has to close it).
    /// </summary>
    public bool Abandon()
    {
        var window = Addon(Window);
        var open = window != null && window->IsVisible;
        if (!Started)
        {
            // The count dialog of a batch that hadn't begun: Cancel, so the crafting log isn't left behind it.
            if (batch.Clicked && Interact.Ready(Dialog) is var dialog && dialog != null && !Scene.Busy) new AddonMaster.SynthesisSimpleDialog(dialog).Cancel();
            return false;
        }
        if (open) ClickQuit(window);
        DebugLog.Write("crafter", $"quick synthesis: recipe {recipe.RecipeId} let go mid-batch at {Counted} counted{(quitClicked ? ", Quit clicked" : "")}");
        return open;
    }

    private bool ClickQuit(AtkUnitBase* window)
    {
        if (quitClicked) return true;
        if (window == null || !window->IsVisible || Scene.Busy) return false;
        var quit = window->GetComponentButtonById(QuitButton);
        if (!Interact.ButtonReady(quit)) return false;
        quit->ClickAddonButton(window);
        quitClicked = true;
        DebugLog.Write("crafter", $"quick synthesis: recipe {recipe.RecipeId}, clicked Quit at {Made} made");
        return true;
    }

    /// <summary>The result in the bags and the armoury chest (crafted gear can go there), NQ and HQ; -1 while unreadable.</summary>
    private int Bag() => InventoryManager.Instance() == null ? -1 : Stock(recipe.ItemId, false) + Stock(recipe.ItemId, true);

    private static int Stock(uint id, bool hq)
    {
        var inv = InventoryManager.Instance();
        return inv == null ? 0 : inv->GetInventoryItemCount(id, hq, false, true, 0);
    }

    private (bool Any, bool Hq) MaterialsUsed()
    {
        bool any = false, hq = false;
        foreach (var (id, nq, hqBefore) in materials)
        {
            var hqNow = Stock(id, true);
            if (hqNow < hqBefore) any = hq = true;
            else if (Stock(id, false) < nq) any = true;
        }
        return (any, hq);
    }

    private static (int Made, int Size) Counter(AtkUnitBase* window)
    {
        if (window == null || !window->IsVisible || window->AtkValuesCount < 5 || window->AtkValues == null) return (-1, -1);
        var made = window->AtkValues[3];
        var size = window->AtkValues[4];
        return (made.Type == AtkValueType.Int ? made.Int : -1, size.Type == AtkValueType.Int ? size.Int : -1);
    }

    private static AtkUnitBase* Addon(string name) => GenericHelpers.TryGetAddonByName<AtkUnitBase>(name, out var a) ? a : null;

    private static uint SelectedRecipe()
    {
        var note = RecipeNote.Instance();
        var entry = note == null || note->RecipeList == null ? null : note->RecipeList->SelectedRecipe;
        return entry == null ? 0u : entry->RecipeId;
    }

    /// <summary>What the run says when it lets go of a batch whose window is still up (the player has to close it).</summary>
    public static string LeftRunning => L("Quick Synthesis was left running. Let it end or quit it, then close its window before crafting again.");

    /// <summary>The Quick Synthesis window is up.</summary>
    public static bool WindowOpen => Addon(Window) is var w && w != null && w->IsVisible;

    // ------------------------------------------------------------------ what the decision needs from the game

    /// <summary>
    /// The crafts of a queued recipe to quick synthesise now (<see cref="QuickSynthesis.Batch"/>); 0 for a normal craft.
    /// Read with the recipe's job equipped and its stats settled.
    /// </summary>
    /// <param name="pending">The recipes still queued after this one.</param>
    /// <param name="nqCount">The NQ copies of an item in the bags.</param>
    /// <param name="refused">Recipes whose Quick Synthesis didn't start this run.</param>
    public static int Plan(CraftJob job, int doneThisJob, int[] stats, CraftingSettings settings, IEnumerable<CraftJob> pending,
        Func<uint, int> nqCount, IReadOnlySet<uint> refused)
    {
        if (!settings.QuickSynthesisFarAbove || job.Cosmic) return 0;
        var r = job.Recipe;
        var sheet = Sheet(r.RecipeId);
        // Defensive: the plan marks the parts of an HQ item HQ too, but a queued HQ craft that takes this item rules it out.
        var hqLater = pending.Any(p => (p.Hq || p.RequireHq || p.Quality > 0) && p.Recipe.Ingredients.Any(i => i.ItemId == r.ItemId));
        var facts = new QuickSynthesisFacts
        {
            Enabled = true,
            WantsNoQuality = !job.RequireHq && (job.Quality ?? (job.Hq ? -1 : 0)) == 0,
            Cosmic = job.Cosmic,
            LiveRecipe = job.LiveRecipe,
            Expert = r.Expert,
            EquipmentIngredient = RecipeGear.ItemOf(r) != 0,
            NeededHqLater = hqLater,
            Sheet = sheet,
            JobLevel = GameState.JobLevel(r.Job.ClassJobId()),
            RecipeLevel = r.Level,
            Craftsmanship = stats[0],
            Control = stats[1],
            CraftsLeft = job.Crafts - doneThisJob,
            NqBatches = r.Ingredients.Min(i => nqCount(i.ItemId) / Math.Max(1, i.Amount)),
            GearCondition = (int)GameState.LowestGearCondition(),
            RepairBelow = settings.RepairBelow,
            Refused = refused.Contains(r.RecipeId),
            BuffBatches = BuffBatches(),
        };
        var batch = QuickSynthesis.Batch(facts, out var why);
        DebugLog.Write("crafter", batch > 0 ? $"quick synthesis for recipe {r.RecipeId}: {batch} of {facts.CraftsLeft} left"
            : $"no quick synthesis for recipe {r.RecipeId}: {why}");
        return batch;
    }

    /// <summary>A quick synthesis takes about three seconds; four keeps a batch inside the food or medicine its stats were read with.</summary>
    private const double SecondsPerCraft = 4;

    /// <summary>The Status sheet's Well Fed (food): the stats the batch was decided on may include it.</summary>
    private const uint WellFed = 48;
    /// <summary>The Status sheet's Medicated (crafting medicine): the stats the batch was decided on may include it.</summary>
    private const uint Medicated = 49;

    /// <summary>
    /// Crafts the food or medicine in effect lasts for, whatever the settings say (the player may have eaten something
    /// else); <see cref="int.MaxValue"/> with none.
    /// </summary>
    private static int BuffBatches()
    {
        var batches = int.MaxValue;
        if (Services.Objects.LocalPlayer is not { } me) return batches;
        foreach (var status in me.StatusList)
            if (status.StatusId is WellFed or Medicated && status.RemainingTime > 0)
                batches = Math.Min(batches, (int)(status.RemainingTime / SecondsPerCraft));
        return batches;
    }

    /// <summary>
    /// The game's side of <see cref="QuickSynthesisFacts"/> for a recipe: the Recipe sheet's Quick Synthesis columns, the
    /// recommended Craftsmanship, collectable or not, and whether it was crafted before.
    /// </summary>
    public static QuickSynthesisSheet Sheet(uint recipeId)
    {
        if (Services.Data.GetExcelSheet<Recipe>().GetRowOrDefault(recipeId) is not { } r) return default;
        var item = r.ItemResult.ValueNullable;
        var collectable = item is { } i && (i.IsCollectable || i.AlwaysCollectable);
        var crafted = QuestManager.Instance() != null && QuestManager.MemberFunctionPointers.IsRecipeComplete != null
            && QuestManager.IsRecipeComplete(recipeId);
        return new QuickSynthesisSheet
        {
            CanQuickSynth = r.CanQuickSynth,
            Craftsmanship = r.QuickSynthCraftsmanship,
            Control = r.QuickSynthControl,
            Suggested = r.RecipeLevelTable.ValueNullable?.SuggestedCraftsmanship ?? int.MaxValue,
            Collectable = collectable,
            CraftedBefore = crafted,
        };
    }
}
