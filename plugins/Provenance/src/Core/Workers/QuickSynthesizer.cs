using System;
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

    public int Count { get; }
    /// <summary>Items the window says are made (-1 before it shows them).</summary>
    public int Made { get; private set; } = -1;
    /// <summary>HQ copies of the result that came out of this batch (none expected: NQ results only).</summary>
    public int HqMade => Math.Max(0, Stock(recipe.ItemId, true) - hqBefore);
    /// <summary>Materials may already be in: a stop must go through the window's Quit button.</summary>
    public bool Started => batch.Started;

    public QuickSynthesizer(RecipeInfo recipe, int count)
    {
        this.recipe = recipe;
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
            dialog != null, window != null && window->IsVisible, made, size, Scene.Busy, Bag(), stop, used, hqUsed);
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
            if (Interact.Ready(Dialog) is var dialog && dialog != null && !Scene.Busy) new AddonMaster.SynthesisSimpleDialog(dialog).Cancel();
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

    // ------------------------------------------------------------------ what the decision needs from the game

    /// <summary>
    /// The game's side of <see cref="QuickSynthesisFacts"/> for a recipe: the Recipe sheet's Quick Synthesis columns, the
    /// recommended Craftsmanship, collectable or not, and whether it was crafted before.
    /// </summary>
    public static (bool CanQuickSynth, int Craftsmanship, int Control, int Suggested, bool Collectable, bool CraftedBefore) Sheet(uint recipeId)
    {
        if (Services.Data.GetExcelSheet<Recipe>().GetRowOrDefault(recipeId) is not { } r) return default;
        var item = r.ItemResult.ValueNullable;
        var collectable = item is { } i && (i.IsCollectable || i.AlwaysCollectable);
        var crafted = QuestManager.Instance() != null && QuestManager.MemberFunctionPointers.IsRecipeComplete != null
            && QuestManager.IsRecipeComplete(recipeId);
        return (r.CanQuickSynth, r.QuickSynthCraftsmanship, r.QuickSynthControl,
            r.RecipeLevelTable.ValueNullable?.SuggestedCraftsmanship ?? int.MaxValue, collectable, crafted);
    }
}
