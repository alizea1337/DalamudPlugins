using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Provenance.Core;
using Provenance.Core.Data;
using Provenance.Core.Logic.Character;
using Provenance.Core.Logic.Run;
using Provenance.Core.UI;
using Provenance.Core.UI.Pages;
using Provenance.Core.UI.Theme;
using Provenance.Modules.Diadem.Data;
using Provenance.Modules.Diadem.Logic;
using Provenance.Modules.Diadem.Run;

namespace Provenance.Modules.Diadem.UI;

internal sealed class DiademPage(CoreContext core, DiademModule module) : Page(core), ICompactView
{
    private string? startProblem;
    private static readonly string[] Goals = ["Gather", "Shopping list", "Kupo of Fortune"];
    private static readonly string[] Sides = ["Choose in game", "Left stamp", "Right stamp"];
    private List<DropdownItem>? targetOptions, shopOptions, recipeOptions;
    private IReadOnlyList<DiademTarget> shownTargets = [];
    private IReadOnlyList<RestorationWare> shownWares = [];
    private IReadOnlyList<RestorationSupply> shownSupplies = [];
    private DiademSettings Settings => Config.Diadem;
    private DiademRun Run => module.Run;

    public override string Title => "The Diadem";
    public override FontAwesomeIcon Icon => FontAwesomeIcon.Cloud;
    public override (Vector4 Color, bool Pulse)? Live => Run.Active ? (Palette.Accent, true) : null;
    public override (string Text, Vector4 Color)? Status => Run.Status.Length == 0 ? null : (Run.Status, Run.Problem ? Palette.Warn : Palette.TextMuted);
    public override IEnumerable<FooterAction> Actions
    {
        get
        {
            if (Run.Active) yield return new("Stop", Ui.Kind.Danger, FontAwesomeIcon.Stop,
                () => Services.Framework.RunOnFrameworkThread(() => Run.Stop()));
            else yield return new("Start", Ui.Kind.Primary, FontAwesomeIcon.Play, () => Services.Framework.RunOnFrameworkThread(() =>
            {
                startProblem = Run.Start();
                if (startProblem != null) Services.Chat.PrintError("[Provenance] " + startProblem);
            }), Enabled: !Context.Activities.AnyActive && Plans.Catalog != null);
        }
    }

    public override void Draw()
    {
        var width = MathF.Min(ImGui.GetContentRegionAvail().X, 760 * Ui.S);
        Ui.Heading(Title);
        if (!Ui.Collecting)
        {
            OtherPluginsNotice.Draw(Context, width);
            if (!Run.Active && startProblem != null) Ui.Wrapped(startProblem, Palette.Warn, width);
            if (Run.Status.Length != 0)
            {
                Ui.BeginCard(width: width);
                using (Ui.F.Strong.Push()) Ui.Text(Run.Active ? Run.ActivityName : "Last expedition");
                Ui.Wrapped(Run.Status, Run.Problem ? Palette.Warn : Palette.Text);
                Ui.EndCard();
            }
        }
        var goal = (int)Settings.Goal;
        Ui.BeginCard(width: width);
        using (Ui.Setting("Expedition goal", string.Join(", ", Goals)))
        {
            using (Ui.F.Strong.Push()) Ui.Text("Expedition goal");
            if (Ui.Segmented("##diademgoal", Goals, ref goal, MathF.Min(width - 24 * Ui.S, 450 * Ui.S)))
            { Settings.Goal = (DiademGoal)goal; Config.Save(); }
        }
        Ui.EndCard();
        if (Ui.Collecting) { Ui.Found("Gathering target", "Ordinary, clouded and umbral gathering points and fishing holes");
            Ui.Found("Shopping list", "Skybuilders’ scrips and Enie"); Ui.Found("Kupo of Fortune", "Potkin, vouchers and left or right stamp"); return; }
        if (Plans.Catalog is not { } catalog) { Ui.Muted("Reading the expedition data…"); return; }
        if (Settings.Goal == DiademGoal.Fortune) DrawFortune(catalog, width);
        else
        {
            DrawTargets(catalog, width);
            if (Settings.Goal == DiademGoal.Shopping) DrawShopping(catalog, width);
        }
    }

    private void DrawTargets(GameCatalog catalog, float width)
    {
        var shop = Settings.Goal == DiademGoal.Shopping;
        var targets = DiademGatherer.Targets(catalog);
        var selected = targets.FirstOrDefault(t => t.ItemId == Settings.GatherItem);
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text(shop ? "Earn scrips" : "Gathering target");
        if (Ui.DropdownField("##diademtarget", selected?.Name, shop ? "Pick a paying item automatically" : "Choose what to gather", Ui.CardInnerWidth, FontAwesomeIcon.Search))
        {
            shownTargets = targets.OrderBy(t => t.Name).ToArray();
            targetOptions = shownTargets.Select(t => new DropdownItem(t.Name, $"{ClassJobs.Abbreviation(t.Job)} Lv. {t.Level}",
                Tooltip: t.Weather == 0 ? null : "Only available during its umbral weather.")).ToList();
        }
        var pick = Ui.DropdownList("##diademtarget", targetOptions, -1, "No gathering targets available.", Ui.CardInnerWidth);
        if (pick >= 0) { Settings.GatherItem = shownTargets[pick].ItemId; Config.Save(); }
        if (shop)
        {
            Ui.Wrapped("Earn missing scrips by gathering and taking full inspection batches to Flotpassant.", Palette.TextMuted);
            if (selected != null && Ui.LinkButton("Pick the item automatically", Palette.Accent)) { Settings.GatherItem = 0; Config.Save(); }
        }
        else
        {
            var count = Settings.GatherCount;
            ImGui.SetNextItemWidth(130 * Ui.S);
            if (ImGui.InputInt("Items to gather", ref count)) { Settings.GatherCount = Math.Clamp(count, 1, 9999); Config.Save(); }
            var inspect = Settings.InspectAfterGathering;
            if (Ui.Checkbox("Return for inspection", ref inspect, "Take full batches of the selected material to Flotpassant."))
            { Settings.InspectAfterGathering = inspect; Config.Save(); }
        }
        if (selected == null || selected.Job is 16 or 17)
        {
            var auger = Settings.UseAuger;
            if (Ui.Checkbox("Use the Aetheromatic Auger", ref auger, "At level 80, use a charge between nodes when a nearby Diadem creature can drop the selected material."))
            { Settings.UseAuger = auger; Config.Save(); }
        }
        Ui.EndCard();
    }

    private void DrawShopping(GameCatalog catalog, float width)
    {
        var wares = catalog.Part<RestorationShop>().Wares;
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text("Shopping list");
        if (module.Scrips is { } balance) Ui.Muted($"{balance:N0} Skybuilders’ Scrips available");
        if (Settings.PendingPurchase is { } pending)
        {
            Ui.Wrapped($"An exchange for {catalog.ItemName(pending.Item)} is awaiting a receipt. Check the last purchase before buying again.", Palette.Warn);
            if (module.CurrentCharacter != Settings.PurchaseOwner)
                Ui.Muted("Sign in with the character who bought this item to check the receipt.");
            else if (!Run.Active && Ui.LinkButton("I have checked the exchange", Palette.Accent))
                Services.Framework.RunOnFrameworkThread(() =>
                {
                    if (Settings.PendingPurchase != pending || !Services.PlayerState.IsLoaded || Settings.PurchaseOwner != Services.PlayerState.ContentId) return;
                    Run.ReviewPurchase();
                });
        }
        RestorationWish? remove = null;
        ImGui.BeginDisabled(Run.Active || Settings.PendingPurchase != null);
        foreach (var wish in Settings.Shopping)
        {
            var ware = wares.FirstOrDefault(x => x.Offer.ItemId == wish.ItemId);
            Ui.Text(ware?.Name ?? catalog.ItemName(wish.ItemId));
            ImGui.SetNextItemWidth(120 * Ui.S);
            var count = wish.Count;
            if (ImGui.InputInt($"##diademqty{wish.ItemId}", ref count)) { wish.Count = Math.Clamp(count, 1, 999); Config.Save(); }
            ImGui.SameLine();
            if (ware != null) Ui.Muted($"{ware.Offer.Cost:N0} scrips for {ware.Offer.Units}");
            ImGui.SameLine();
            if (Ui.IconButton($"##diademremove{wish.ItemId}", FontAwesomeIcon.Times, "Remove this item")) remove = wish;
        }
        if (remove != null) { Settings.Shopping.Remove(remove); Config.Save(); }
        if (Ui.DropdownField("##diademwares", null, "Add an item from Enie", Ui.CardInnerWidth, FontAwesomeIcon.Plus))
        {
            shownWares = wares;
            shopOptions = wares.Select(w => new DropdownItem(w.Name, $"{w.Offer.Cost:N0} scrips", GameIcon: w.Icon)).ToList();
        }
        var pick = Ui.DropdownList("##diademwares", shopOptions, -1, "Enie’s stock is unavailable.", Ui.CardInnerWidth);
        if (pick >= 0)
        {
            var ware = shownWares[pick];
            var existing = Settings.Shopping.FirstOrDefault(w => w.ItemId == ware.Offer.ItemId);
            if (existing == null) Settings.Shopping.Add(new() { ItemId = ware.Offer.ItemId, Count = 1 });
            else existing.Count = Math.Min(999, existing.Count + 1);
            Config.Save();
        }
        ImGui.EndDisabled();
        Ui.EndCard();
    }

    private void DrawFortune(GameCatalog catalog, float width)
    {
        Ui.BeginCard(width: width);
        using (Ui.F.Strong.Push()) Ui.Text("Kupo of Fortune");
        Ui.Wrapped("Five stamps from eligible crafted deliveries to Potkin earn a card for Lizbeth.", Palette.TextMuted);
        var side = (int)Settings.Stamp;
        if (Ui.Segmented("##kupostamp", Sides, ref side, MathF.Min(width - 24 * Ui.S, 470 * Ui.S)))
        { Settings.Stamp = (FortuneStamp)side; Config.Save(); }
        Ui.Wrapped("The left stamp offers second to fourth prize. A stamp on the right can win first prize or fifth prize.", Palette.TextMuted);
        var rows = catalog.Part<RestorationSupplies>().Rows;
        var picked = rows.FirstOrDefault(r => r.RecipeId == Settings.FortuneRecipe);
        if (Ui.DropdownField("##kuporecipe", picked?.Name, "Use existing vouchers", Ui.CardInnerWidth, FontAwesomeIcon.TicketAlt))
        {
            shownSupplies = rows.OrderBy(r => r.JobId).ThenBy(r => r.Level).ToArray();
            recipeOptions = shownSupplies.Select(r => new DropdownItem(r.Name, $"{ClassJobs.Abbreviation(r.JobId)} Lv. {r.Level}")).ToList();
        }
        var pick = Ui.DropdownList("##kuporecipe", recipeOptions, -1, "No stamp-eligible recipes available.", Ui.CardInnerWidth);
        if (pick >= 0) { Settings.FortuneRecipe = shownSupplies[pick].RecipeId; Config.Save(); }
        if (picked != null && Ui.LinkButton("Use existing vouchers only", Palette.Accent)) { Settings.FortuneRecipe = 0; Config.Save(); }
        Ui.EndCard();
    }

    CompactClaim ICompactView.Claim => new(Run.Active, false, DiademRun.Key, false);
    CompactState ICompactView.State => new(Run.Problem ? Palette.Warn : Palette.Accent, Title, Run.Status, null,
        module.Scrips is { } scrips ? $"{scrips:N0} Skybuilders’ Scrips" : "");
    IReadOnlyList<FooterAction> ICompactView.Actions => Actions.ToArray();
}
